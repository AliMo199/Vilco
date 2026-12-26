"""Runs the real OCR and shape detection on screens drawn with known geometry."""

import base64
import io
import os
from collections import Counter

import pytest
from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from vilco_services.contracts import CrossScreenInput, ScreenObservations
from vilco_services.design import app as design_app
from vilco_services.design.cross_screen import compare
from vilco_services.design.imaging import UndecodableImageError, decode, normalize
from vilco_services.design.observe import TextReader, observe
from vilco_services.design.structure import analyze_locally

ACCENT = "#1f4fd8"


def font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    return ImageFont.load_default(size)


def draw_sign_in() -> Image.Image:
    image = Image.new("RGB", (1280, 800), "#f6f8fb")
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle((400, 120, 880, 640), 12, fill="white", outline="#d8dee9")
    draw.text((440, 160), "Sign in", fill="#14213d", font=font(34))
    draw.text((440, 230), "Email address", fill="#14213d", font=font(18))
    draw.rounded_rectangle((440, 260, 840, 304), 6, fill="white", outline="#8a94a6")
    draw.text((440, 330), "Password", fill="#14213d", font=font(18))
    draw.rounded_rectangle((440, 360, 840, 404), 6, fill="white", outline="#8a94a6")
    draw.rounded_rectangle((440, 440, 840, 488), 8, fill=ACCENT)
    draw.text((594, 451), "Continue", fill="white", font=font(20))
    draw.text((440, 520), "Create account", fill=ACCENT, font=font(18))
    return image


def draw_register() -> Image.Image:
    image = Image.new("RGB", (1280, 800), "#f6f8fb")
    draw = ImageDraw.Draw(image)
    draw.text((440, 160), "Create account", fill="#14213d", font=font(34))
    draw.text((440, 230), "Email address", fill="#14213d", font=font(18))
    return image


def to_bytes(image: Image.Image, format_name: str = "PNG", **options: object) -> bytes:
    buffer = io.BytesIO()
    image.save(buffer, format_name, **options)
    return buffer.getvalue()


@pytest.fixture(scope="module")
def reader() -> TextReader:
    return TextReader()


@pytest.fixture(scope="module")
def sign_in(reader: TextReader) -> ScreenObservations:
    return observe(draw_sign_in(), reader)


def test_other_formats_are_never_opened() -> None:
    """scripts/audit-python.mjs accepts a problem in Pillow because of this."""
    for format_name in ("TIFF", "GIF", "BMP"):
        with pytest.raises(UndecodableImageError):
            decode(to_bytes(Image.new("RGB", (20, 20)), format_name))


def test_telemetry_of_the_text_reader_is_off() -> None:
    assert os.environ["ORT_DISABLE_TELEMETRY"] == "1"


def test_reads_every_label_including_white_text_on_a_button(sign_in: ScreenObservations) -> None:
    texts = {text.text for text in sign_in.texts}
    assert {"Sign in", "Email address", "Password", "Continue", "Create account"} <= texts
    label = next(text for text in sign_in.texts if text.text == "Continue")
    assert label.color == "#ffffff"


def test_measures_the_button_within_three_pixels(sign_in: ScreenObservations) -> None:
    button = next(region for region in sign_in.regions if region.fill == ACCENT)
    left, top = button.bounds.x * 1280, button.bounds.y * 800
    right, bottom = left + button.bounds.width * 1280, top + button.bounds.height * 800
    assert [left, top, right, bottom] == pytest.approx([440, 440, 840, 488], abs=3)
    assert button.radius_pixels == pytest.approx(8, abs=4)


def test_local_analysis_finds_the_form_parts(sign_in: ScreenObservations) -> None:
    analysis = analyze_locally(sign_in)
    kinds = {element.text: element.type for element in analysis.elements if element.text}
    assert analysis.name == "Sign in"
    assert (kinds["Continue"], kinds["Create account"], kinds["Sign in"]) == ("button", "link", "heading")
    assert {element.name for element in analysis.elements if element.type == "input"} == {
        "Email address",
        "Password",
    }
    keys = {element.key for element in analysis.elements}
    assert all(element.parent_key is None or element.parent_key in keys for element in analysis.elements)
    assert all(element.confidence != "high" for element in analysis.elements)


def test_high_density_screenshots_give_the_same_parts(
    reader: TextReader, sign_in: ScreenObservations
) -> None:
    large = draw_sign_in().resize((3200, 2000), Image.Resampling.LANCZOS)
    parts = Counter(element.type for element in analyze_locally(observe(large, reader)).elements)
    assert parts == Counter(element.type for element in analyze_locally(sign_in).elements)


def test_dark_tinted_text_is_not_a_link(sign_in: ScreenObservations) -> None:
    kinds = {element.text: element.type for element in analyze_locally(sign_in).elements if element.text}
    assert (kinds["Email address"], kinds["Password"]) == ("text", "text")


def test_cross_screen_finds_tokens_shared_parts_and_navigation(
    reader: TextReader, sign_in: ScreenObservations
) -> None:
    register = observe(draw_register(), reader)
    result = compare(
        [
            CrossScreenInput(screen_id="a", observations=sign_in, analysis=analyze_locally(sign_in)),
            CrossScreenInput(screen_id="b", observations=register, analysis=analyze_locally(register)),
        ]
    )
    colors = {token.name: token.value for token in result.tokens if token.category == "color"}
    assert colors["background"] == "#f6f8fb"
    assert colors["accent"] == ACCENT
    assert any(
        pattern.text == "email address" and pattern.screen_ids == ["a", "b"]
        for pattern in result.shared_patterns
    )
    assert [(link.from_screen_id, link.to_screen_id) for link in result.navigation] == [("a", "b")]


def test_plain_bar_is_a_shape_and_not_text(reader: TextReader) -> None:
    image = Image.new("RGB", (400, 300), "white")
    ImageDraw.Draw(image).rectangle((100, 100, 299, 149), fill=ACCENT)
    observations = observe(image, reader)
    assert observations.texts == []
    assert [region.fill for region in observations.regions] == [ACCENT]


def test_blank_screen_is_handled(reader: TextReader) -> None:
    observations = observe(Image.new("RGB", (300, 200), "white"), reader)
    assert observations.texts == []
    assert analyze_locally(observations).name == "Untitled screen"


def test_normalizing_removes_metadata_and_trailing_data() -> None:
    exif = Image.Exif()
    exif[0x0112] = 6
    exif[0x010E] = "SECRET LOCATION"
    content = to_bytes(Image.new("RGB", (60, 40), "red"), "JPEG", exif=exif) + b"<script>alert(1)</script>"
    result = normalize(content)
    clean = base64.b64decode(result.normalized_png)
    assert (result.width, result.height) == (40, 60)
    assert b"SECRET" not in clean
    assert b"script" not in clean


@pytest.mark.parametrize(
    "content",
    [
        b"",
        b"<svg xmlns='http://www.w3.org/2000/svg'/>",
        to_bytes(Image.new("RGB", (50, 50)), "GIF"),
        to_bytes(draw_register())[:900],
        to_bytes(Image.new("1", (13_000, 10))),
        to_bytes(Image.new("1", (9_000, 9_000))),
    ],
    ids=["empty", "svg", "gif", "truncated", "too-wide", "too-many-pixels"],
)
def test_rejects_unsafe_images(content: bytes) -> None:
    with pytest.raises(UndecodableImageError):
        decode(content)


def test_http_api_needs_the_service_key(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")
    client = TestClient(design_app.create())
    content = to_bytes(draw_register())
    headers = {"X-Vilco-Service-Key": "test-key"}
    assert client.get("/health").status_code == 200
    assert client.post("/v1/observe", content=content).status_code == 401
    assert (
        client.post("/v1/normalize", content=content, headers={"X-Vilco-Service-Key": "no"}).status_code
        == 401
    )
    assert client.post("/v1/normalize", content=b"nonsense", headers=headers).status_code == 422
    observed = client.post("/v1/observe", content=content, headers=headers).json()
    assert observed["observations"]["schemaVersion"] == "1.0"
    assert observed["localAnalysis"]["name"] == "Create account"
