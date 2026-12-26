"""Provider adapters. Each sends one request and reports what happened, without retrying."""

import json
import re
import time
from dataclasses import dataclass
from typing import Any, Literal, Protocol

import httpx

from .network import GuardedTransport

REQUEST_TIMEOUT_SECONDS = 120
# A model on a normal computer can need minutes for one answer.
LOCAL_TIMEOUT_SECONDS = 360
LOCAL_MAX_OUTPUT_TOKENS = 8_000
MAX_ANSWER_BYTES = 4 * 1024 * 1024
MAX_OUTPUT_TOKENS = 24_000

Outcome = Literal["succeeded", "invalid_output", "refused", "truncated", "rejected", "unavailable"]
JsonObject = dict[str, Any]


@dataclass(frozen=True)
class Prompt:
    instructions: str
    text: str
    schema: JsonObject
    image_png: str | None = None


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
    # How often to try again when the provider is busy. For a slow local model, that would take minutes.
    max_retries: int

    def send(self, prompt: Prompt) -> Reply: ...

    def list_models(self) -> list[str]: ...


@dataclass(frozen=True)
class Price:
    """US dollars per million tokens."""

    input: float
    output: float

    def cost(self, input_tokens: int, output_tokens: int) -> float:
        return round((input_tokens * self.input + output_tokens * self.output) / 1_000_000, 6)


def exchange(
    client: httpx.Client, method: str, path: str, body: JsonObject | None = None
) -> tuple[httpx.Response | None, int]:
    """Stops reading long answers, because the address can belong to anyone."""
    started = time.monotonic()
    response: httpx.Response | None = None
    try:
        with client.stream(method, path, json=body) as stream:
            content = bytearray()
            for part in stream.iter_bytes():
                content.extend(part)
                if len(content) > MAX_ANSWER_BYTES:
                    raise httpx.ReadError("The answer is too long.")
            headers = {
                name: value
                for name, value in stream.headers.items()
                if name.lower() not in ("content-encoding", "content-length", "transfer-encoding")
            }
            response = httpx.Response(stream.status_code, headers=headers, content=bytes(content))
    except (httpx.TransportError, httpx.DecodingError):
        response = None
    return response, int((time.monotonic() - started) * 1000)


def read_object(response: httpx.Response) -> JsonObject:
    """Empty when the answer has another shape, which then counts as unusable."""
    try:
        value = response.json()
    except ValueError:
        return {}
    return value if isinstance(value, dict) else {}


class ProviderError(Exception):
    """A connection that cannot work. The code is safe to show."""

    def __init__(self, code: str) -> None:
        super().__init__(code)
        self.code = code


def read_models(client: httpx.Client, path: str) -> list[str]:
    response, _ = exchange(client, "GET", path)
    if response is None:
        raise ProviderError("unreachable")
    if response.status_code in (401, 403):
        raise ProviderError("key_rejected")
    if response.status_code != 200:
        raise ProviderError("not_an_ai_service")
    entries = read_object(response).get("data")
    names = (
        [entry.get("id") for entry in entries if isinstance(entry, dict)] if isinstance(entries, list) else []
    )
    return sorted({name for name in names if isinstance(name, str) and 0 < len(name) <= 100})[:500]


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
    max_retries = 2

    def __init__(self, api_key: str, model: str, transport: httpx.BaseTransport | None = None) -> None:
        self.model = model
        self._client = httpx.Client(
            base_url="https://api.anthropic.com",
            headers={"Authorization": f"Bearer {api_key}", "anthropic-version": "2026-10-21"},
            timeout=REQUEST_TIMEOUT_SECONDS,
            transport=transport or GuardedTransport(),
            trust_env=False,
        )

    def list_models(self) -> list[str]:
        return read_models(self._client, "/v1/models")

    def send(self, prompt: Prompt) -> Reply:
        content: list[JsonObject] = [{"type": "text", "text": prompt.text}]
        if prompt.image_png is not None:
            source = {"type": "base64", "media_type": "image/png", "data": prompt.image_png}
            content.insert(0, {"type": "image", "source": source})
        response, latency_ms = exchange(
            self._client,
            "POST",
            "/v1/messages",
            {
                "model": self.model,
                "max_tokens": MAX_OUTPUT_TOKENS,
                "system": prompt.instructions,
                "messages": [{"role": "user", "content": content}],
                "output_config": {"format": {"type": "json_schema", "schema": prompt.schema}},
            },
        )
        if response is None or response.status_code != 200:
            return failed_reply(response, latency_ms, "request-id")

        body = read_object(response)
        outcomes: dict[str, Outcome] = {
            "end_turn": "succeeded",
            "refusal": "refused",
            "max_tokens": "truncated",
        }
        usage = body.get("usage", {})
        return Reply(
            outcomes.get(str(body.get("stop_reason")), "invalid_output"),
            "".join(block["text"] for block in body.get("content", []) if block.get("type") == "text"),
            usage.get("input_tokens", 0),
            usage.get("output_tokens", 0),
            latency_ms,
            response.headers.get("request-id"),
        )


class OpenAiProvider:
    name = "openai"
    max_retries = 2

    def __init__(self, api_key: str, model: str, transport: httpx.BaseTransport | None = None) -> None:
        self.model = model
        self._client = httpx.Client(
            base_url="https://api.openai.com",
            headers={"Authorization": f"Bearer {api_key}"},
            timeout=REQUEST_TIMEOUT_SECONDS,
            transport=transport or GuardedTransport(),
            trust_env=False,
        )

    def list_models(self) -> list[str]:
        return read_models(self._client, "/v1/models")

    def send(self, prompt: Prompt) -> Reply:
        content: list[JsonObject] = [{"type": "input_text", "text": prompt.text}]
        if prompt.image_png is not None:
            url = f"data:image/png;base64,{prompt.image_png}"
            content.insert(0, {"type": "input_image", "image_url": url, "detail": "high"})
        response, latency_ms = exchange(
            self._client,
            "POST",
            "/v1/responses",
            {
                "model": self.model,
                "instructions": prompt.instructions,
                "input": [{"role": "user", "content": content}],
                "text": {
                    "format": {
                        "type": "json_schema",
                        "name": "answer",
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

        body = read_object(response)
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


class CompatibleProvider:
    """
    Any server with the chat interface of OpenAI: Ollama, LM Studio, llama.cpp, vLLM, OpenRouter and others.
    Not all of them can force a JSON schema, so the schema is also part of the text.
    """

    name = "compatible"
    max_retries = 0

    def __init__(
        self,
        base_url: str,
        api_key: str | None,
        model: str,
        transport: httpx.BaseTransport | None = None,
    ) -> None:
        self.model = model
        self._client = httpx.Client(
            base_url=base_url.rstrip("/"),
            headers={"Authorization": f"Bearer {api_key}"} if api_key else {},
            timeout=httpx.Timeout(LOCAL_TIMEOUT_SECONDS, connect=10),
            transport=transport or GuardedTransport(encrypted=base_url.lower().startswith("https:")),
            trust_env=False,
        )

    def list_models(self) -> list[str]:
        return read_models(self._client, "/models")

    def send(self, prompt: Prompt) -> Reply:
        content: str | list[JsonObject] = prompt.text
        if prompt.image_png is not None:
            url = f"data:image/png;base64,{prompt.image_png}"
            content = [
                {"type": "text", "text": prompt.text},
                {"type": "image_url", "image_url": {"url": url}},
            ]
        schema = json.dumps(prompt.schema, separators=(",", ":"))
        rule = "Answer with one JSON object and nothing else. Its schema:"
        body: JsonObject = {
            "model": self.model,
            "messages": [
                {
                    "role": "system",
                    "content": f"{prompt.instructions}\n\n{rule}\n{schema}",
                },
                {"role": "user", "content": content},
            ],
            "max_tokens": LOCAL_MAX_OUTPUT_TOKENS,
            "temperature": 0,
            "stream": False,
            "response_format": {
                "type": "json_schema",
                "json_schema": {"name": "answer", "strict": True, "schema": prompt.schema},
            },
        }
        response, latency_ms = exchange(self._client, "POST", "/chat/completions", body)
        if response is not None and response.status_code in (400, 422):
            # Usually a server that does not know json_schema.
            del body["response_format"]
            response, more = exchange(self._client, "POST", "/chat/completions", body)
            latency_ms += more
        if response is None or response.status_code != 200:
            return failed_reply(response, latency_ms, "x-request-id")

        answer = read_object(response)
        choices = answer.get("choices")
        choice = choices[0] if isinstance(choices, list) and choices and isinstance(choices[0], dict) else {}
        message = choice.get("message")
        text = message.get("content") if isinstance(message, dict) else None
        outcomes: dict[str, Outcome] = {"length": "truncated", "content_filter": "refused"}
        usage = answer.get("usage")
        counts = usage if isinstance(usage, dict) else {}
        return Reply(
            outcomes.get(
                str(choice.get("finish_reason")), "succeeded" if isinstance(text, str) else "invalid_output"
            ),
            text if isinstance(text, str) else "",
            read_count(counts.get("prompt_tokens")),
            read_count(counts.get("completion_tokens")),
            latency_ms,
            None,
        )


def read_count(value: object) -> int:
    return value if isinstance(value, int) and 0 <= value < 100_000_000 else 0


# Standard list prices checked on 2026-12-26. Long-context and cache rates are not modelled.
KNOWN_PRICES: dict[str, dict[str, Price]] = {
    "anthropic": {"claude-sonnet-5-6": Price(2, 10)},
    "openai": {"gpt-6.1-terra": Price(1, 5)},
}


def parse_json(text: str) -> JsonObject | None:
    """Smaller models like to wrap the object in thoughts or a code block."""
    text = re.sub(r"<think>.*?</think>", "", text, flags=re.DOTALL).strip()
    for candidate in (text, text[text.find("{") : text.rfind("}") + 1]):
        try:
            value = json.loads(candidate)
        except json.JSONDecodeError:
            continue
        if isinstance(value, dict):
            return value
    return None
