"""Exercises both provider adapters against recorded-shape responses. No request leaves the machine."""

import base64
import io
import json
from collections.abc import Callable
from typing import Any

import httpx
import pytest
from fastapi.testclient import TestClient
from PIL import Image

from vilco_services.ai import app as ai_app
from vilco_services.ai.analysis import ScreenAnalyst
from vilco_services.ai.providers import AnthropicProvider, OpenAiProvider, Price, from_environment
from vilco_services.contracts import Bounds, RegionObservation, ScreenAnalysisResponse, ScreenObservations

REGION = Bounds(x=0.1, y=0.2, width=0.3, height=0.05)
OBSERVATIONS = ScreenObservations(
    width=800,
    height=600,
    texts=[],
    regions=[
        RegionObservation(
            id="r1", bounds=REGION, fill="#1f4fd8", border=None, radius_pixels=8, is_picture=False
        )
    ],
    colors=[],
)


def element(**changes: Any) -> dict[str, Any]:
    return {
        "key": "save",
        "type": "button",
        "name": "Save",
        "text": "Save",
        "bounds": {"x": 0.11, "y": 0.21, "width": 0.28, "height": 0.04},
        "parentKey": None,
        "evidenceIds": ["r1"],
        "confidence": "high",
        **changes,
    }


def screen(*elements: dict[str, Any]) -> dict[str, Any]:
    return {"name": "Editor", "purpose": "Edits a note.", "elements": list(elements), "warnings": []}


def anthropic_reply(content: str, stop_reason: str = "end_turn") -> httpx.Response:
    return httpx.Response(
        200,
        headers={"request-id": "req_1"},
        json={
            "content": [{"type": "thinking", "thinking": ""}, {"type": "text", "text": content}],
            "stop_reason": stop_reason,
            "usage": {"input_tokens": 1000, "output_tokens": 200},
        },
    )


def openai_reply(
    part: dict[str, Any], status: str = "completed", reason: str | None = None
) -> httpx.Response:
    return httpx.Response(
        200,
        headers={"x-request-id": "req_2"},
        json={
            "status": status,
            "incomplete_details": {"reason": reason} if reason else None,
            "output": [{"type": "reasoning"}, {"type": "message", "content": [part]}],
            "usage": {"input_tokens": 1000, "output_tokens": 200},
        },
    )


def analyze(
    provider_type: type[AnthropicProvider] | type[OpenAiProvider],
    *replies: httpx.Response | Exception,
) -> tuple[ScreenAnalysisResponse, list[httpx.Request], list[float]]:
    queue = list(replies)
    requests: list[httpx.Request] = []
    delays: list[float] = []

    def handle(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        reply = queue.pop(0)
        if isinstance(reply, Exception):
            raise reply
        return reply

    buffer = io.BytesIO()
    Image.new("RGB", (4000, 1000), "white").save(buffer, "PNG")
    provider = provider_type("secret-key", "test-model", httpx.MockTransport(handle))
    analyst = ScreenAnalyst(provider, Price(2, 10), delays.append)
    result = analyst.analyze(base64.b64encode(buffer.getvalue()).decode(), OBSERVATIONS)
    assert not queue
    return result, requests, delays


def test_anthropic_request_and_measured_geometry() -> None:
    result, requests, _ = analyze(AnthropicProvider, anthropic_reply(json.dumps(screen(element()))))
    body = json.loads(requests[0].content)
    assert requests[0].url == "https://api.anthropic.com/v1/messages"
    assert requests[0].headers["authorization"] == "Bearer secret-key"
    assert body["output_config"]["format"]["type"] == "json_schema"
    sent = Image.open(io.BytesIO(base64.b64decode(body["messages"][0]["content"][0]["source"]["data"])))
    assert max(sent.size) == 2800
    assert result.analysis is not None
    assert result.analysis.elements[0].bounds == REGION
    assert result.analysis.elements[0].evidence_status == "observed"
    execution = result.executions[0]
    assert (execution.request_id, execution.estimated_cost_usd) == ("req_1", 0.004)


def test_openai_request_disables_storage() -> None:
    reply = openai_reply({"type": "output_text", "text": json.dumps(screen(element(evidenceIds=[])))})
    result, requests, _ = analyze(OpenAiProvider, reply)
    body = json.loads(requests[0].content)
    assert requests[0].url == "https://api.openai.com/v1/responses"
    assert body["store"] is False
    assert body["text"]["format"]["strict"] is True
    assert body["text"]["format"]["name"] == "screen_analysis"
    assert result.analysis is not None
    assert result.analysis.elements[0].evidence_status == "inferred"


@pytest.mark.parametrize(
    "bad",
    [
        "not json",
        json.dumps({**screen(), "extra": 1}),
        json.dumps(screen(element(), element())),
        json.dumps(screen(element(type="spaceship"))),
        json.dumps(screen(element(parentKey="missing"))),
        json.dumps(screen(element(key="a", parentKey="b"), element(key="b", parentKey="a"))),
        json.dumps(screen(element(evidenceIds=["r99"]))),
        json.dumps(screen(element(bounds={"x": 100, "y": 20, "width": 300, "height": 40}))),
    ],
    ids=["text", "extra-field", "duplicate-key", "type", "parent", "loop", "evidence", "pixel-bounds"],
)
def test_invalid_output_gets_exactly_one_correction(bad: str) -> None:
    fixed, requests, _ = analyze(
        AnthropicProvider, anthropic_reply(bad), anthropic_reply(json.dumps(screen(element())))
    )
    assert fixed.analysis is not None
    assert [execution.outcome for execution in fixed.executions] == ["invalid_output", "succeeded"]
    assert (
        "earlier answer was rejected" in json.loads(requests[1].content)["messages"][0]["content"][1]["text"]
    )

    failed, _, _ = analyze(AnthropicProvider, anthropic_reply(bad), anthropic_reply(bad))
    assert (failed.analysis, failed.failure_code, failed.retryable) == (None, "ai_invalid_output", False)
    assert sum(execution.estimated_cost_usd for execution in failed.executions) == pytest.approx(0.008)


def test_transient_errors_are_retried_with_the_requested_delay() -> None:
    result, _, delays = analyze(
        AnthropicProvider,
        httpx.Response(429, headers={"retry-after": "7"}),
        httpx.ConnectError("down"),
        anthropic_reply(json.dumps(screen())),
    )
    assert result.analysis is not None
    assert delays[0] == 7
    assert len(delays) == 2


@pytest.mark.parametrize(
    ("provider_type", "replies", "code", "retryable"),
    [
        (AnthropicProvider, [httpx.Response(500)] * 3, "ai_unavailable", True),
        (AnthropicProvider, [httpx.Response(401, json={"error": "secret-key"})], "ai_rejected", False),
        (AnthropicProvider, [anthropic_reply("", "refusal")], "ai_refused", False),
        (AnthropicProvider, [anthropic_reply("{", "max_tokens")], "ai_truncated", False),
        (OpenAiProvider, [openai_reply({"type": "refusal", "refusal": "No."})], "ai_refused", False),
        (
            OpenAiProvider,
            [openai_reply({"type": "output_text", "text": "{"}, "incomplete", "max_output_tokens")],
            "ai_truncated",
            False,
        ),
    ],
)
def test_failures_are_classified(
    provider_type: type[AnthropicProvider], replies: list[httpx.Response], code: str, retryable: bool
) -> None:
    result, _, _ = analyze(provider_type, *replies)
    assert (result.analysis, result.failure_code, result.retryable) == (None, code, retryable)
    assert len(result.executions) == len(replies)
    assert "secret-key" not in result.model_dump_json()


@pytest.fixture
def configure(monkeypatch: pytest.MonkeyPatch) -> Callable[..., None]:
    for name in ("PROVIDER", "API_KEY", "MODEL", "PRICE_PER_MTOK"):
        monkeypatch.delenv(f"VILCO_AI_{name}", raising=False)
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")

    def apply(**values: str) -> None:
        for name, value in values.items():
            monkeypatch.setenv(f"VILCO_AI_{name}", value)

    return apply


def test_configuration_must_be_complete(configure: Callable[..., None]) -> None:
    assert from_environment() is None
    configure(PROVIDER="anthropic")
    with pytest.raises(RuntimeError, match="API_KEY"):
        from_environment()
    configure(API_KEY="k", MODEL="another-model")
    with pytest.raises(RuntimeError, match="PRICE"):
        from_environment()
    configure(PRICE_PER_MTOK="3,15")
    configured = from_environment()
    assert configured is not None
    assert (configured[0].model, configured[1]) == ("another-model", Price(3, 15))
    configure(PROVIDER="unknown")
    with pytest.raises(RuntimeError, match="must be one of"):
        from_environment()


def test_service_without_a_provider_says_so(configure: Callable[..., None]) -> None:
    configure()
    client = TestClient(ai_app.create())
    headers = {"X-Vilco-Service-Key": "test-key"}
    assert client.get("/v1/provider").status_code == 401
    assert client.get("/v1/provider", headers=headers).json() == {"external": None}
    assert client.post("/v1/screen-analysis", headers=headers, json={}).status_code == 409
