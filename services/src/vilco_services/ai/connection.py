"""Opens the connection that an organization chose, and finds out whether it can do what Vilco needs."""

import base64
import io
from urllib.parse import SplitResult, urlsplit

import httpcore
from PIL import Image, ImageDraw, ImageFont

from ..contracts import AiConnection, ConnectionTest, ModelList
from .network import AddressNotAllowedError, allows_private_addresses, resolve
from .providers import (
    AnthropicProvider,
    CompatibleProvider,
    OpenAiProvider,
    Prompt,
    Provider,
    ProviderError,
    parse_json,
)

TEST_WORD = "Harbor"
TEST_SCHEMA = {
    "type": "object",
    "properties": {"word": {"type": "string"}},
    "required": ["word"],
    "additionalProperties": False,
}
FAILURES = {
    "unavailable": "unreachable",
    "refused": "unusable_answer",
    "truncated": "unusable_answer",
    "invalid_output": "unusable_answer",
}


def open_connection(connection: AiConnection) -> Provider:
    if connection.kind == "compatible":
        url = urlsplit(connection.base_url or "")
        if (
            url.scheme not in ("http", "https")
            or not url.hostname
            or url.username
            or url.query
            or url.fragment
        ):
            raise ProviderError("invalid_address")
        check_address(url)
        return CompatibleProvider(connection.base_url or "", connection.api_key, connection.model)
    if not connection.api_key:
        raise ProviderError("key_missing")
    adapter = AnthropicProvider if connection.kind == "anthropic" else OpenAiProvider
    return adapter(connection.api_key, connection.model)


def check_address(url: SplitResult) -> None:
    """Only for a better message. The transport checks again when it connects."""
    try:
        port = url.port or (443 if url.scheme == "https" else 80)
        resolve(url.hostname or "", port, allows_private_addresses(), url.scheme == "https")
    except ValueError as error:
        raise ProviderError("invalid_address") from error
    except AddressNotAllowedError as error:
        raise ProviderError("address_not_allowed") from error
    except httpcore.ConnectError as error:
        raise ProviderError("unreachable") from error


def list_models(connection: AiConnection) -> ModelList:
    try:
        return ModelList(models=open_connection(connection).list_models(), failure_code=None)
    except ProviderError as error:
        return ModelList(models=[], failure_code=error.code)


def draw_test_picture() -> str:
    picture = Image.new("RGB", (640, 320), "white")
    drawing = ImageDraw.Draw(picture)
    drawing.rounded_rectangle((120, 100, 520, 220), 16, fill="#1f4fd8")
    drawing.text((205, 125), TEST_WORD, fill="white", font=ImageFont.load_default(64))
    buffer = io.BytesIO()
    picture.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode("ascii")


def try_connection(connection: AiConnection) -> ConnectionTest:
    """Sends a picture with one word. Many models answer without seeing, which is easy to miss."""
    try:
        provider = open_connection(connection)
    except ProviderError as error:
        return ConnectionTest(failure_code=error.code, latency_ms=0)
    reply = provider.send(
        Prompt(
            "You read text in pictures.",
            "Which word is on the blue button in the picture?",
            TEST_SCHEMA,
            draw_test_picture(),
        )
    )
    code: str | None
    if reply.outcome == "rejected":
        status = reply.text.removeprefix("HTTP ")
        code = {"401": "key_rejected", "403": "key_rejected", "404": "model_missing"}.get(status, "rejected")
    elif reply.outcome != "succeeded":
        code = FAILURES[reply.outcome]
    else:
        answer = parse_json(reply.text)
        if answer is None:
            code = "unusable_answer"
        else:
            code = None if TEST_WORD.lower() in str(answer.get("word", "")).lower() else "cannot_see"
    return ConnectionTest(failure_code=code, latency_ms=reply.latency_ms)
