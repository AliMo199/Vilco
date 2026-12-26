"""Exercises both provider adapters against recorded-shape responses. No request leaves the machine."""

import base64
import io
import json
from collections.abc import Iterator
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread
from typing import Any

import httpx
import pytest
from fastapi.testclient import TestClient
from PIL import Image

from vilco_services.ai import app as ai_app
from vilco_services.ai.analysis import ScreenAnalyst
from vilco_services.ai.connection import list_models, try_connection
from vilco_services.ai.network import is_allowed
from vilco_services.ai.providers import AnthropicProvider, CompatibleProvider, OpenAiProvider, Price, Prompt
from vilco_services.contracts import (
    AiConnection,
    Bounds,
    RegionObservation,
    ScreenAnalysisResponse,
    ScreenObservations,
)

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


def chat_reply(content: str, finish_reason: str = "stop") -> httpx.Response:
    return httpx.Response(
        200,
        json={
            "choices": [
                {"message": {"role": "assistant", "content": content}, "finish_reason": finish_reason}
            ],
            "usage": {"prompt_tokens": 900, "completion_tokens": 100},
        },
    )


def compatible(
    *replies: httpx.Response,
) -> tuple[ScreenAnalysisResponse, list[dict[str, Any]], list[httpx.Request]]:
    queue = list(replies)
    requests: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return queue.pop(0)

    buffer = io.BytesIO()
    Image.new("RGB", (200, 100), "white").save(buffer, "PNG")
    provider = CompatibleProvider(
        "http://localhost:11434/v1/", None, "local-model", httpx.MockTransport(handle)
    )
    result = ScreenAnalyst(provider, Price(0, 0)).analyze(
        base64.b64encode(buffer.getvalue()).decode(), OBSERVATIONS
    )
    return result, [json.loads(request.content) for request in requests], requests


def test_compatible_server_needs_no_key_and_may_wrap_its_answer() -> None:
    answer = f"<think>A {{ button }}</think>\n```json\n{json.dumps(screen(element()))}\n```"
    result, bodies, requests = compatible(chat_reply(answer))
    assert requests[0].url == "http://localhost:11434/v1/chat/completions"
    assert "authorization" not in requests[0].headers
    assert bodies[0]["messages"][1]["content"][1]["image_url"]["url"].startswith("data:image/png;base64,")
    assert '"evidenceIds"' in bodies[0]["messages"][0]["content"]
    assert result.analysis is not None
    execution = result.executions[0]
    assert (execution.provider, execution.model, execution.estimated_cost_usd) == (
        "compatible",
        "local-model",
        0,
    )
    assert (execution.input_tokens, execution.output_tokens) == (900, 100)


def test_compatible_server_without_schema_support_gets_a_simpler_request() -> None:
    result, bodies, _ = compatible(httpx.Response(400), chat_reply(json.dumps(screen(element()))))
    assert result.analysis is not None
    assert ["response_format" in body for body in bodies] == [True, False]


@pytest.mark.parametrize(
    ("reply", "code"),
    [
        (chat_reply("{", "length"), "ai_truncated"),
        (httpx.Response(200, text="<html>"), "ai_invalid_output"),
        (httpx.Response(200, json={"choices": "none"}), "ai_invalid_output"),
        (httpx.Response(200, json=[1]), "ai_invalid_output"),
        (httpx.Response(500), "ai_unavailable"),
        (httpx.Response(200, content=b"x" * 5_000_000), "ai_unavailable"),
    ],
    ids=["cut-off", "html", "wrong-shape", "list", "error", "endless"],
)
def test_compatible_server_can_answer_anything(reply: httpx.Response, code: str) -> None:
    result, bodies, _ = compatible(reply)
    assert (result.analysis, result.failure_code) == (None, code)
    assert len(bodies) == 1


@pytest.mark.parametrize(
    ("address", "private", "public"),
    [
        ("127.0.0.1", True, False),
        ("::1", True, False),
        ("192.168.1.20", True, False),
        ("10.0.0.5", True, False),
        ("fd00::1", True, False),
        ("::ffff:10.0.0.5", True, False),
        ("169.254.169.254", False, False),
        ("::ffff:169.254.169.254", False, False),
        ("fe80::1%eth0", False, False),
        ("64:ff9b::a9fe:a9fe", False, False),
        ("2002:a9fe:a9fe::", False, False),
        ("0.0.0.0", False, False),  # noqa: S104
        ("224.0.0.1", False, False),
        ("1.1.1.1", True, True),
        ("2606:4700:4700::1111", True, True),
    ],
)
def test_only_allowed_addresses_are_reached(address: str, private: bool, public: bool) -> None:
    assert is_allowed(address, allow_private=True, encrypted=True) is private
    assert is_allowed(address, allow_private=False, encrypted=True) is public


def test_public_addresses_need_encryption() -> None:
    assert is_allowed("1.1.1.1", allow_private=True, encrypted=False) is False
    assert is_allowed("127.0.0.1", allow_private=True, encrypted=False) is True


class ChatServer(BaseHTTPRequestHandler):
    """A real server on this computer, so that the real transport is tested too."""

    word = "harbor"

    def answer(self, body: Any, status: int = 200) -> None:
        content = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Length", str(len(content)))
        self.end_headers()
        self.wfile.write(content)

    def do_GET(self) -> None:
        self.answer({"data": [{"id": "b"}, {"id": "a"}, {"id": 7}, "x"]})

    def do_POST(self) -> None:
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if body["model"] == "missing":
            self.answer({"error": "no such model"}, 404)
            return
        self.answer(
            {"choices": [{"message": {"content": json.dumps({"word": self.word})}, "finish_reason": "stop"}]}
        )

    def log_message(self, *_: Any) -> None:
        pass


@pytest.fixture
def chat_server() -> Iterator[str]:
    server = ThreadingHTTPServer(("127.0.0.1", 0), ChatServer)
    Thread(target=server.serve_forever, daemon=True).start()
    yield f"http://127.0.0.1:{server.server_port}/v1"
    server.shutdown()


def test_local_server_is_reached_only_when_the_operator_allows_it(
    chat_server: str, monkeypatch: pytest.MonkeyPatch
) -> None:
    connection = AiConnection(kind="compatible", base_url=chat_server, model="a")
    monkeypatch.delenv("VILCO_AI_ALLOW_PRIVATE", raising=False)
    assert list_models(connection).failure_code == "address_not_allowed"
    assert try_connection(connection).failure_code == "address_not_allowed"
    # Also without the friendly check before, because a name can point somewhere else a moment later.
    provider = CompatibleProvider(chat_server, None, "a")
    assert provider.send(prompt()).outcome == "unavailable"

    monkeypatch.setenv("VILCO_AI_ALLOW_PRIVATE", "true")
    assert list_models(connection).models == ["a", "b"]
    assert try_connection(connection).failure_code is None
    monkeypatch.setattr(ChatServer, "word", "sunset")
    assert try_connection(connection).failure_code == "cannot_see"
    missing = connection.model_copy(update={"model": "missing"})
    assert try_connection(missing).failure_code == "model_missing"


def prompt() -> Prompt:
    return Prompt("instructions", "text", {"type": "object"})


@pytest.mark.parametrize(
    ("connection", "code"),
    [
        (AiConnection(kind="openai", model="m"), "key_missing"),
        (AiConnection(kind="compatible", base_url="ftp://localhost/v1"), "invalid_address"),
        (AiConnection(kind="compatible", base_url="http://user:pass@localhost/v1"), "invalid_address"),
        (AiConnection(kind="compatible", base_url="http://localhost:99999/v1"), "invalid_address"),
        (AiConnection(kind="compatible", base_url="https://169.254.169.254/v1"), "address_not_allowed"),
        (AiConnection(kind="compatible", base_url="https://name.invalid/v1"), "unreachable"),
    ],
)
def test_unusable_connections_are_explained(
    connection: AiConnection, code: str, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv("VILCO_AI_ALLOW_PRIVATE", "true")
    assert try_connection(connection).failure_code == code


def test_keys_are_never_shown() -> None:
    assert "secret" not in repr(AiConnection(kind="openai", api_key="secret", model="m"))


def test_service_needs_its_key_and_hides_invalid_requests(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")
    client = TestClient(ai_app.create())
    headers = {"X-Vilco-Service-Key": "test-key"}
    body = {"kind": "openai", "apiKey": "secret-key", "model": "m", "unknown": 1}
    for path in ("/v1/models", "/v1/connection-test", "/v1/screen-analysis"):
        assert client.post(path, json=body).status_code == 401
        rejected = client.post(path, headers=headers, json=body)
        assert rejected.status_code == 422
        assert "secret-key" not in rejected.text
