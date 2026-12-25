"""Provider adapters. Each sends one request and reports what happened, without retrying."""

import json
import os
import time
from dataclasses import dataclass
from typing import Any, Literal, Protocol

import httpx

REQUEST_TIMEOUT_SECONDS = 120
MAX_OUTPUT_TOKENS = 24_000

Outcome = Literal["succeeded", "invalid_output", "refused", "truncated", "rejected", "unavailable"]
JsonObject = dict[str, Any]


@dataclass(frozen=True)
class Prompt:
    instructions: str
    text: str
    image_png: str
    schema: JsonObject


@dataclass(frozen=True)
class Reply:
    outcome: Outcome
    text: str
    input_tokens: int
    output_tokens: int
    latency_ms: int
    request_id: str | None
    retry_after_seconds: float | None = None


class Provider(Protocol):
    name: str
    model: str

    def send(self, prompt: Prompt) -> Reply: ...


@dataclass(frozen=True)
class Price:
    """US dollars per million tokens."""

    input: float
    output: float

    def cost(self, input_tokens: int, output_tokens: int) -> float:
        return round((input_tokens * self.input + output_tokens * self.output) / 1_000_000, 6)


def post(client: httpx.Client, path: str, body: JsonObject) -> tuple[httpx.Response | None, int]:
    started = time.monotonic()
    try:
        response = client.post(path, json=body)
    except httpx.TransportError:
        return None, int((time.monotonic() - started) * 1000)
    return response, int((time.monotonic() - started) * 1000)


def failed_reply(response: httpx.Response | None, latency_ms: int, request_id_header: str) -> Reply:
    """429 and server errors may pass; other errors mean the request or account is wrong."""
    if response is None:
        return Reply("unavailable", "", 0, 0, latency_ms, None)
    transient = response.status_code in (408, 409, 429) or response.status_code >= 500
    retry_after = response.headers.get("retry-after", "")
    return Reply(
        "unavailable" if transient else "rejected",
        f"HTTP {response.status_code}",
        0,
        0,
        latency_ms,
        response.headers.get(request_id_header),
        float(retry_after) if retry_after.replace(".", "", 1).isdigit() else None,
    )


class AnthropicProvider:
    name = "anthropic"

    def __init__(self, api_key: str, model: str, transport: httpx.BaseTransport | None = None) -> None:
        self.model = model
        self._client = httpx.Client(
            base_url="https://api.anthropic.com",
            headers={"Authorization": f"Bearer {api_key}", "anthropic-version": "2026-10-21"},
            timeout=REQUEST_TIMEOUT_SECONDS,
            transport=transport,
        )

    def send(self, prompt: Prompt) -> Reply:
        image = {"type": "base64", "media_type": "image/png", "data": prompt.image_png}
        response, latency_ms = post(
            self._client,
            "/v1/messages",
            {
                "model": self.model,
                "max_tokens": MAX_OUTPUT_TOKENS,
                "system": prompt.instructions,
                "messages": [
                    {
                        "role": "user",
                        "content": [
                            {"type": "image", "source": image},
                            {"type": "text", "text": prompt.text},
                        ],
                    }
                ],
                "output_config": {"format": {"type": "json_schema", "schema": prompt.schema}},
            },
        )
        if response is None or response.status_code != 200:
            return failed_reply(response, latency_ms, "request-id")

        body = response.json()
        outcomes: dict[str, Outcome] = {
            "end_turn": "succeeded",
            "refusal": "refused",
            "max_tokens": "truncated",
        }
        usage = body.get("usage", {})
        return Reply(
            outcomes.get(body.get("stop_reason"), "invalid_output"),
            "".join(block["text"] for block in body.get("content", []) if block.get("type") == "text"),
            usage.get("input_tokens", 0),
            usage.get("output_tokens", 0),
            latency_ms,
            response.headers.get("request-id"),
        )


class OpenAiProvider:
    name = "openai"

    def __init__(self, api_key: str, model: str, transport: httpx.BaseTransport | None = None) -> None:
        self.model = model
        self._client = httpx.Client(
            base_url="https://api.openai.com",
            headers={"Authorization": f"Bearer {api_key}"},
            timeout=REQUEST_TIMEOUT_SECONDS,
            transport=transport,
        )

    def send(self, prompt: Prompt) -> Reply:
        response, latency_ms = post(
            self._client,
            "/v1/responses",
            {
                "model": self.model,
                "instructions": prompt.instructions,
                "input": [
                    {
                        "role": "user",
                        "content": [
                            {
                                "type": "input_image",
                                "image_url": f"data:image/png;base64,{prompt.image_png}",
                                "detail": "high",
                            },
                            {"type": "input_text", "text": prompt.text},
                        ],
                    }
                ],
                "text": {
                    "format": {
                        "type": "json_schema",
                        "name": "screen_analysis",
                        "strict": True,
                        "schema": prompt.schema,
                    }
                },
                "max_output_tokens": MAX_OUTPUT_TOKENS,
                "store": False,
            },
        )
        if response is None or response.status_code != 200:
            return failed_reply(response, latency_ms, "x-request-id")

        body = response.json()
        parts = [
            part
            for item in body.get("output", [])
            if item.get("type") == "message"
            for part in item.get("content", [])
        ]
        outcome: Outcome = "succeeded"
        if any(part.get("type") == "refusal" for part in parts):
            outcome = "refused"
        elif body.get("status") != "completed":
            reason = (body.get("incomplete_details") or {}).get("reason")
            outcome = "truncated" if reason == "max_output_tokens" else "invalid_output"
        usage = body.get("usage") or {}
        return Reply(
            outcome,
            "".join(part["text"] for part in parts if part.get("type") == "output_text"),
            usage.get("input_tokens", 0),
            usage.get("output_tokens", 0),
            latency_ms,
            response.headers.get("x-request-id"),
        )


# Standard list prices checked on 2026-12-26. Long-context and cache rates are not modelled.
DEFAULTS: dict[str, tuple[str, Price]] = {
    "anthropic": ("claude-sonnet-5-6", Price(2, 10)),
    "openai": ("gpt-6.1-terra", Price(1, 5)),
}


def from_environment() -> tuple[Provider, Price] | None:
    """Returns None when no external provider is configured. Fails on incomplete configuration."""
    name = os.environ.get("VILCO_AI_PROVIDER", "").strip().lower()
    if not name:
        return None
    if name not in DEFAULTS:
        raise RuntimeError(f"VILCO_AI_PROVIDER must be one of: {', '.join(DEFAULTS)}.")

    api_key = os.environ.get("VILCO_AI_API_KEY", "")
    if not api_key:
        raise RuntimeError("VILCO_AI_API_KEY is required when VILCO_AI_PROVIDER is set.")

    default_model, price = DEFAULTS[name]
    model = os.environ.get("VILCO_AI_MODEL", "") or default_model
    custom_price = os.environ.get("VILCO_AI_PRICE_PER_MTOK", "")
    if custom_price:
        input_price, output_price = (float(value) for value in custom_price.split(","))
        price = Price(input_price, output_price)
    elif model != default_model:
        raise RuntimeError("Set VILCO_AI_PRICE_PER_MTOK=input,output for this model, so budgets work.")
    adapter = AnthropicProvider if name == "anthropic" else OpenAiProvider
    return adapter(api_key, model), price


def parse_json(text: str) -> JsonObject | None:
    try:
        value = json.loads(text)
    except json.JSONDecodeError:
        return None
    return value if isinstance(value, dict) else None
