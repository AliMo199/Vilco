"""Compares drawn pages whose differences are known."""

import base64
import io
from collections.abc import Callable
from typing import Any

import pytest
from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from vilco_services.contracts import Comparison, ComparisonRequest
from vilco_services.design import app as design_app
from vilco_services.design.compare import compare_page
from vilco_services.design.observe import TextReader

WIDTH, HEIGHT = 1000, 700


@pytest.fixture(scope="module")
def reader() -> TextReader:
    return TextReader()


def draw(
    title_top: int = 80,
    title_size: int = 32,
    title_color: str = "#14213d",
    button_width: int = 360,
    button_color: str = "#1f4fd8",
    has_link: bool = True,
    scale: int = 1,
) -> Image.Image:
    image = Image.new("RGB", (WIDTH * scale, HEIGHT * scale), "#f6f8fb")
    canvas = ImageDraw.Draw(image)

    def text(left: int, top: int, value: str, size: int, color: str) -> None:
        canvas.text((left * scale, top * scale), value, fill=color, font=ImageFont.load_default(size * scale))

    text(300, title_top, "Create your account", title_size, title_color)
    canvas.rounded_rectangle(
        (300 * scale, 300 * scale, (300 + button_width) * scale, 350 * scale), 8 * scale, fill=button_color
    )
    text(420, 312, "Continue", 20, "white")
    if has_link:
        text(300, 420, "Already registered", 18, "#14213d")
    return image


def encode(image: Image.Image) -> str:
    buffer = io.BytesIO()
    image.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode()


def element(key: str, kind: str, box: tuple[int, int, int, int], text: str | None = None) -> dict[str, Any]:
    left, top, right, bottom = box
    return {
        "id": key,
        "type": kind,
        "name": key,
        "text": text,
        "bounds": {
            "x": left / WIDTH,
            "y": top / HEIGHT,
            "width": (right - left) / WIDTH,
            "height": (bottom - top) / HEIGHT,
        },
    }


# Boxes of texts as the text reader measures them, because that is where the boxes in a Blueprint come from.
ELEMENTS = [
    element("title", "heading", (294, 81, 596, 122), "Create your account"),
    element("button", "button", (300, 300, 660, 350), "Continue"),
    element("link", "link", (296, 419, 454, 445), "Already registered"),
]


def request(design: Image.Image, page: Image.Image) -> dict[str, Any]:
    return {
        "designPng": encode(design),
        "pagePng": encode(page),
        "pageWidth": WIDTH,
        "elements": ELEMENTS,
    }


@pytest.fixture(scope="module")
def compare(reader: TextReader) -> Callable[..., Comparison]:
    def run(design: Image.Image | None = None, **changes: Any) -> Comparison:
        return compare_page(
            ComparisonRequest.model_validate(request(design or draw(), draw(**changes))), reader
        )

    return run


def test_identical_pages_have_no_differences(compare: Callable[..., Comparison]) -> None:
    result = compare()
    assert result.similarity > 0.999
    assert (result.changed_pixels, result.differences) == (0, [])
    assert (result.found_count, result.expected_count) == (3, 3)
    assert all(abs(item.offset_x) <= 2 and abs(item.offset_y) <= 2 for item in result.measurements)


def test_high_density_designs_are_scaled_to_the_page(compare: Callable[..., Comparison]) -> None:
    result = compare(design=draw(scale=2))
    assert result.similarity > 0.9
    assert result.found_count == 3
    assert not [item for item in result.differences if item.severity != "low"]


@pytest.mark.parametrize(
    ("changes", "expected"),
    [
        ({"title_top": 140}, ("position", "title", "medium")),
        ({"has_link": False}, ("missing", "link", "high")),
        ({"title_size": 46}, ("typography", "title", "low")),
        ({"button_width": 260}, ("size", "button", "low")),
        ({"button_color": "#0f8a4a"}, ("color", "button", "low")),
        ({"title_color": "#c62828"}, ("color", "title", "low")),
    ],
)
def test_each_change_is_named(
    compare: Callable[..., Comparison], changes: dict[str, Any], expected: tuple[str, str, str]
) -> None:
    result = compare(**changes)
    assert expected in [(item.kind, item.element_id, item.severity) for item in result.differences]
    assert {item.element_id for item in result.differences} == {expected[1]}
    assert result.similarity < compare().similarity


def test_offsets_say_how_far_an_element_must_move(compare: Callable[..., Comparison]) -> None:
    before = {item.element_id: item.offset_y for item in compare().measurements}
    after = {item.element_id: item.offset_y for item in compare(title_top=140).measurements}
    assert after["title"] - before["title"] == pytest.approx(60, abs=2)
    assert after["button"] == before["button"]


def test_empty_page_reports_everything_as_missing(reader: TextReader) -> None:
    blank = Image.new("RGB", (WIDTH, HEIGHT), "white")
    result = compare_page(ComparisonRequest.model_validate(request(draw(), blank)), reader)
    assert result.found_count == 0
    assert {item.kind for item in result.differences} == {"missing"}
    assert result.similarity < 0.5


def test_service_needs_the_key_and_valid_pictures(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")
    client = TestClient(design_app.create())
    headers = {"X-Vilco-Service-Key": "test-key"}
    body = request(draw(), draw())
    assert client.post("/v1/compare", json=body).status_code == 401
    answer = client.post("/v1/compare", headers=headers, json=body)
    assert answer.status_code == 200
    picture = Image.open(io.BytesIO(base64.b64decode(answer.json()["differencePng"])))
    assert picture.size == (WIDTH, HEIGHT)
    for broken in ("not base64!", base64.b64encode(b"not a picture").decode()):
        assert (
            client.post("/v1/compare", headers=headers, json={**body, "pagePng": broken}).status_code == 422
        )
