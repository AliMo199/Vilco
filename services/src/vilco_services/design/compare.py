"""Compares a generated page with its design. The result describes looks, never correctness."""

import base64
import binascii
import math
from dataclasses import dataclass
from difflib import SequenceMatcher
from typing import Any

import cv2
import numpy as np
from numpy.typing import NDArray
from PIL import Image

from ..contracts import Comparison, ComparisonRequest, Difference, ExpectedElement, Measurement
from .imaging import UndecodableImageError, decode, encode
from .observe import (
    Box,
    Pixels,
    TextReader,
    as_pixels,
    color_distance,
    crop,
    dominant_color,
    find_boxes,
    ink_color,
)

SHAPES = {"card", "form", "modal", "button", "input", "select", "image", "header", "sidebar"}
MAX_DIFFERENCES = 60
TEXT_SIMILARITY = 0.82
POSITION_TOLERANCE = 16
LARGE_OFFSET = 48


@dataclass(frozen=True)
class Match:
    element: ExpectedElement
    expected: Box
    found: Box


def read_picture(encoded: str) -> Image.Image:
    try:
        return decode(base64.b64decode(encoded, validate=True))
    except binascii.Error as error:
        raise UndecodableImageError("The picture is not valid.") from error


def fit_height(pixels: Pixels, height: int) -> Pixels:
    """Extends a shorter picture with its own background."""
    missing = height - pixels.shape[0]
    if missing <= 0:
        return pixels[:height]
    color = [float(channel) for channel in dominant_color(pixels[-20:])]
    return as_pixels(cv2.copyMakeBorder(pixels, 0, missing, 0, 0, cv2.BORDER_CONSTANT, value=color))


def similarity_map(first: Pixels, second: Pixels) -> NDArray[Any]:
    """Structural similarity for each pixel. Slight blur keeps font smoothing from dominating."""
    a = cv2.GaussianBlur(cv2.cvtColor(first, cv2.COLOR_RGB2GRAY), (0, 0), 1.5).astype(np.float64)
    b = cv2.GaussianBlur(cv2.cvtColor(second, cv2.COLOR_RGB2GRAY), (0, 0), 1.5).astype(np.float64)

    def mean(values: NDArray[Any]) -> NDArray[Any]:
        return np.asarray(cv2.GaussianBlur(values, (11, 11), 1.5))

    mean_a, mean_b = mean(a), mean(b)
    variance_a = mean(a * a) - mean_a**2
    variance_b = mean(b * b) - mean_b**2
    covariance = mean(a * b) - mean_a * mean_b
    c1, c2 = 6.5025, 58.5225
    return np.asarray(
        ((2 * mean_a * mean_b + c1) * (2 * covariance + c2))
        / ((mean_a**2 + mean_b**2 + c1) * (variance_a + variance_b + c2))
    )


def content_mask(*pictures: Pixels) -> NDArray[Any]:
    mask = np.zeros(pictures[0].shape[:2], np.uint8)
    for pixels in pictures:
        distance = np.abs(pixels.astype(np.int16) - dominant_color(pixels).astype(np.int16)).max(axis=2)
        mask |= (distance > 12).astype(np.uint8)
    return np.asarray(cv2.dilate(mask, np.ones((9, 9), np.uint8))) > 0


def normalize_text(text: str) -> str:
    return "".join(character for character in text.casefold() if character.isalnum())


def match_texts(
    expected: list[tuple[ExpectedElement, Box]], found: list[tuple[Box, str, float]]
) -> list[Match]:
    """Pairs each expected text with the most similar text on the page, preferring the nearest."""
    remaining = [(box, normalize_text(text)) for box, text, _ in found]
    matches = []
    for element, box in expected:
        wanted = normalize_text(element.text or "")
        candidates = []
        for index, (candidate, text) in enumerate(remaining):
            ratio = 1.0 if text == wanted else SequenceMatcher(None, wanted, text).ratio()
            if ratio >= TEXT_SIMILARITY:
                distance = abs(candidate.top - box.top) + abs(candidate.left - box.left)
                candidates.append((-round(ratio, 1), distance, index))
        if candidates:
            index = min(candidates)[2]
            matches.append(Match(element, box, remaining[index][0]))
            remaining.pop(index)
    return matches


def match_shapes(expected: list[tuple[ExpectedElement, Box]], found: list[Box]) -> list[Match]:
    """Pairs shapes of similar size that are close to each other."""
    pairs = []
    for position, (_, box) in enumerate(expected):
        for index, candidate in enumerate(found):
            width_ratio = min(box.width, candidate.width) / max(box.width, candidate.width)
            height_ratio = min(box.height, candidate.height) / max(box.height, candidate.height)
            distance = abs(candidate.top - box.top) + abs(candidate.left - box.left)
            if width_ratio > 0.6 and height_ratio > 0.6 and distance < 240:
                pairs.append((distance + 200 * (2 - width_ratio - height_ratio), position, index))
    matches, used_expected, used_found = [], set(), set()
    for _, position, index in sorted(pairs):
        if position not in used_expected and index not in used_found:
            used_expected.add(position)
            used_found.add(index)
            matches.append(Match(expected[position][0], expected[position][1], found[index]))
    return matches


def describe(match: Match, design: Pixels, page: Pixels, is_text: bool) -> list[Difference]:
    element, expected, found = match.element, match.expected, match.found
    differences = []

    def add(kind: str, severity: str, message: str) -> None:
        differences.append(
            Difference.model_validate(
                {
                    "kind": kind,
                    "severity": severity,
                    "elementId": element.id,
                    "elementName": element.name,
                    "message": message,
                }
            )
        )

    right, down = found.left - expected.left, found.top - expected.top
    if max(abs(right), abs(down)) > POSITION_TOLERANCE:
        parts = []
        if abs(down) > POSITION_TOLERANCE:
            parts.append(f"{abs(down)} px too {'low' if down > 0 else 'high'}")
        if abs(right) > POSITION_TOLERANCE:
            parts.append(f"{abs(right)} px too far {'right' if right > 0 else 'left'}")
        add("position", "medium" if max(abs(right), abs(down)) > LARGE_OFFSET else "low", " and ".join(parts))

    # The text reader measures widths well and heights coarsely, while another font changes mostly the width.
    ratio = math.sqrt((found.width / expected.width) * (found.height / expected.height))
    if is_text and not 0.8 < ratio < 1.25:
        add("typography", "low", f"Text is about {abs(ratio - 1):.0%} {'larger' if ratio > 1 else 'smaller'}")
    if not is_text:
        wider, taller = found.width - expected.width, found.height - expected.height
        if abs(wider) > max(16, 0.12 * expected.width) or abs(taller) > max(12, 0.15 * expected.height):
            add(
                "size",
                "low",
                f"{found.width} by {found.height} px instead of {expected.width} by {expected.height} px",
            )

    read_color = ink_color if is_text else dominant_color
    distance = color_distance(read_color(crop(design, expected)), read_color(crop(page, found)))
    if distance > (70 if is_text else 28):
        add("color", "low", "Text color differs" if is_text else "Fill color differs")
    return differences


def compare_page(request: ComparisonRequest, reader: TextReader) -> Comparison:
    source, capture = read_picture(request.design_png), read_picture(request.page_png)
    scale = request.page_width / source.width
    design_height = max(1, round(source.height * scale))
    design: Pixels = np.asarray(source.resize((request.page_width, design_height), Image.Resampling.LANCZOS))
    page: Pixels = np.asarray(capture)
    if page.shape[1] != request.page_width:
        page = np.asarray(
            capture.resize((request.page_width, round(capture.height * request.page_width / capture.width)))
        )
    height = max(design.shape[0], page.shape[0])
    design, page = fit_height(design, height), fit_height(page, height)

    texts: list[tuple[ExpectedElement, Box]] = []
    shapes: list[tuple[ExpectedElement, Box]] = []
    for element in request.elements:
        bounds = element.bounds
        box = Box(
            round(bounds.x * request.page_width),
            round(bounds.y * design_height),
            round((bounds.x + bounds.width) * request.page_width),
            round((bounds.y + bounds.height) * design_height),
        )
        if box.width < 4 or box.height < 4:
            continue
        # Placeholders stand in for pictures, so their content is not expected to match.
        if element.type in SHAPES:
            shapes.append((element, box))
        elif element.text and len(normalize_text(element.text)) > 1:
            texts.append((element, box))

    found_texts = reader.read(page)
    text_matches = match_texts(texts, found_texts)
    shape_matches = match_shapes(shapes, [box for box, _ in find_boxes(page)])
    matched = {match.element.id for match in [*text_matches, *shape_matches]}
    differences = [
        Difference(
            kind="missing",
            severity="high",
            element_id=element.id,
            element_name=element.name,
            message="Not found on the generated page",
        )
        for element, _ in [*texts, *shapes]
        if element.id not in matched
    ]
    for match in text_matches:
        differences += describe(match, design, page, True)
    for match in shape_matches:
        differences += describe(match, design, page, False)
    order = {"high": 0, "medium": 1, "low": 2}
    differences.sort(key=lambda item: order[item.severity])

    mask = content_mask(design, page)
    structure = similarity_map(design, page)
    changed = np.abs(design.astype(np.int16) - page.astype(np.int16)).max(axis=2) > 32
    overlay = (page.astype(np.float64) * 0.35 + 255 * 0.65).astype(np.uint8)
    overlay[changed] = (214, 40, 40)
    return Comparison(
        similarity=round(float(np.clip(structure[mask].mean() if mask.any() else 1.0, 0, 1)), 4),
        changed_pixels=round(float(changed.mean()), 4),
        expected_count=len(texts) + len(shapes),
        found_count=len(matched),
        differences=differences[:MAX_DIFFERENCES],
        measurements=[
            Measurement(
                element_id=match.element.id,
                offset_x=match.found.left - match.expected.left,
                offset_y=match.found.top - match.expected.top,
                height_ratio=round(match.found.height / match.expected.height, 3),
            )
            for match in [*text_matches, *shape_matches]
        ],
        difference_png=encode(Image.fromarray(overlay), "PNG", compress_level=6),
    )
