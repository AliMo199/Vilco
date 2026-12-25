"""Measures text, shapes and colors. Everything here is evidence, not interpretation."""

import math
import threading
from dataclasses import dataclass
from typing import Any

import cv2
import numpy as np
from numpy.typing import NDArray
from PIL import Image
from rapidocr import RapidOCR

from ..contracts import Bounds, ColorShare, RegionObservation, ScreenObservations, TextObservation

Pixels = NDArray[np.uint8]

MIN_TEXT_SCORE = 0.6
MAX_REGIONS = 400
MAX_TEXTS = 600
MIN_SIDE = 10

# Read from bars and dividers. No label consists of only one of these.
LINE_LIKE = frozenset("_-|=~\u2013\u2014\u4e00")


def as_pixels(array: NDArray[Any]) -> Pixels:
    """OpenCV keeps the 8-bit type, but its type hints do not say so."""
    return array.astype(np.uint8, copy=False)


@dataclass(frozen=True)
class Box:
    left: int
    top: int
    right: int
    bottom: int

    @property
    def width(self) -> int:
        return self.right - self.left

    @property
    def height(self) -> int:
        return self.bottom - self.top

    @property
    def area(self) -> int:
        return self.width * self.height

    def overlap(self, other: "Box") -> int:
        width = min(self.right, other.right) - max(self.left, other.left)
        height = min(self.bottom, other.bottom) - max(self.top, other.top)
        return max(0, width) * max(0, height)

    def similarity(self, other: "Box") -> float:
        shared = self.overlap(other)
        return shared / (self.area + other.area - shared)


class TextReader:
    """Wraps the OCR engine, which is not documented as safe for concurrent use."""

    def __init__(self) -> None:
        self._engine = RapidOCR(params={"Global.log_level": "error"})
        self._lock = threading.Lock()

    def read(self, pixels: Pixels, scale: float = 1.0) -> list[tuple[Box, str, float]]:
        source = pixels
        if scale != 1.0:
            source = as_pixels(cv2.resize(pixels, None, fx=scale, fy=scale, interpolation=cv2.INTER_CUBIC))
        with self._lock:
            result: Any = self._engine(cv2.cvtColor(source, cv2.COLOR_RGB2BGR))
        if result.boxes is None or result.txts is None:
            return []

        found = []
        for corners, text, score in zip(result.boxes, result.txts, result.scores, strict=True):
            points = np.asarray(corners) / scale
            left, top = np.floor(points.min(axis=0)).astype(int)
            right, bottom = np.ceil(points.max(axis=0)).astype(int)
            box = Box(
                max(0, int(left)),
                max(0, int(top)),
                min(pixels.shape[1], int(right)),
                min(pixels.shape[0], int(bottom)),
            )
            cleaned = " ".join(str(text).split())
            if (
                cleaned
                and cleaned not in LINE_LIKE
                and score >= MIN_TEXT_SCORE
                and box.width > 0
                and box.height > 0
            ):
                found.append((box, cleaned[:500], float(score)))
        return found


def to_hex(color: NDArray[Any]) -> str:
    red, green, blue = (round(float(channel)) for channel in color[:3])
    return f"#{red:02x}{green:02x}{blue:02x}"


def dominant_color(pixels: Pixels) -> NDArray[Any]:
    """Median of the most common coarse color, which ignores text and anti-aliasing."""
    flat = pixels.reshape(-1, 3)
    if len(flat) > 20_000:
        flat = flat[:: len(flat) // 20_000 + 1]
    codes = (flat >> 4).astype(np.int32) @ np.array([256, 16, 1])
    values, counts = np.unique(codes, return_counts=True)
    return np.asarray(np.median(flat[codes == values[counts.argmax()]], axis=0))


def color_distance(first: NDArray[Any], second: NDArray[Any]) -> float:
    return float(np.abs(first.astype(float) - second.astype(float)).max())


def ink_color(pixels: Pixels) -> NDArray[Any]:
    """The text color: the pixels furthest from the background."""
    background = dominant_color(pixels)
    flat = pixels.reshape(-1, 3)
    distance = np.abs(flat.astype(float) - background).max(axis=1)
    return np.asarray(np.median(flat[distance >= distance.max() * 0.95], axis=0))


def is_picture(pixels: Pixels) -> bool:
    """Photos and illustrations spread over many colors; interface surfaces do not."""
    small = as_pixels(cv2.resize(pixels, (48, 48), interpolation=cv2.INTER_AREA))
    codes = (small.reshape(-1, 3) >> 4).astype(np.int32) @ np.array([256, 16, 1])
    _, counts = np.unique(codes, return_counts=True)
    return bool(counts.max() / counts.sum() < 0.35 and len(counts) > 40)


def find_boxes(pixels: Pixels) -> list[tuple[Box, int]]:
    """Finds rectangles, with estimated corner radius, from edges in every color channel."""
    edges = np.zeros(pixels.shape[:2], np.uint8)
    for channel in cv2.split(pixels):
        edges |= as_pixels(cv2.Canny(channel, 8, 24))
    edges = as_pixels(cv2.morphologyEx(edges, cv2.MORPH_CLOSE, np.ones((3, 3), np.uint8)))
    contours, _ = cv2.findContours(edges, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)

    candidates = []
    for contour in contours:
        left, top, width, height = cv2.boundingRect(contour)
        if width < MIN_SIDE or height < MIN_SIDE:
            continue
        area = cv2.contourArea(cv2.convexHull(contour))
        if area < 0.78 * width * height:
            continue
        missing = max(0.0, width * height - area - (width + height))
        radius = min(int(math.sqrt(missing / (4 - math.pi))), min(width, height) // 2)
        candidates.append((Box(left, top, left + width, top + height), radius))

    # Each outline gives an inner and an outer contour. Keep the larger one.
    candidates.sort(key=lambda candidate: candidate[0].area, reverse=True)
    kept: list[tuple[Box, int]] = []
    for box, radius in candidates[: MAX_REGIONS * 6]:
        if all(box.similarity(other) < 0.8 for other, _ in kept):
            kept.append((box, radius))
        if len(kept) == MAX_REGIONS:
            break
    return kept


def find_colors(pixels: Pixels) -> list[ColorShare]:
    small = as_pixels(cv2.resize(pixels, (200, 200), interpolation=cv2.INTER_NEAREST)).reshape(-1, 3)
    codes = (small >> 3).astype(np.int32) @ np.array([1024, 32, 1])
    values, counts = np.unique(codes, return_counts=True)
    merged: list[tuple[NDArray[Any], int]] = []
    for index in counts.argsort()[::-1][:60]:
        color = np.median(small[codes == values[index]], axis=0)
        for position, (existing, count) in enumerate(merged):
            if color_distance(color, existing) < 14:
                merged[position] = (existing, count + int(counts[index]))
                break
        else:
            merged.append((color, int(counts[index])))
    merged.sort(key=lambda entry: entry[1], reverse=True)
    return [
        ColorShare(color=to_hex(color), share=round(count / len(small), 4))
        for color, count in merged[:12]
        if count / len(small) >= 0.002
    ]


def crop(pixels: Pixels, box: Box) -> Pixels:
    return pixels[box.top : box.bottom, box.left : box.right]


def observe(image: Image.Image, reader: TextReader) -> ScreenObservations:
    pixels: Pixels = np.asarray(image)
    height, width = pixels.shape[:2]
    texts = reader.read(pixels)
    boxes = find_boxes(pixels)

    # The detector misses short labels on filled shapes, so look again at small shapes without text.
    for box, _ in boxes:
        if not (16 <= box.height <= 90 and 28 <= box.width <= 480):
            continue
        if any(found.overlap(box) > 0.3 * min(found.area, box.area) for found, _, _ in texts):
            continue
        padding = 24
        surface = crop(pixels, box)
        framed = cv2.copyMakeBorder(
            surface,
            padding,
            padding,
            padding,
            padding,
            cv2.BORDER_CONSTANT,
            value=[float(channel) for channel in dominant_color(surface)],
        )
        for found, text, score in reader.read(as_pixels(framed), scale=2.0):
            moved = Box(
                max(0, found.left - padding + box.left),
                max(0, found.top - padding + box.top),
                min(width, found.right - padding + box.left),
                min(height, found.bottom - padding + box.top),
            )
            # A label is smaller than its button. A plain bar can be misread as one full-size dash.
            is_inside = moved.area < 0.7 * box.area
            if is_inside and moved.width > 0 and moved.height > 0:
                texts.append((moved, text, score))

    def bounds(box: Box) -> Bounds:
        return Bounds(
            x=round(box.left / width, 5),
            y=round(box.top / height, 5),
            width=round(box.width / width, 5),
            height=round(box.height / height, 5),
        )

    regions: list[RegionObservation] = []
    for box, radius in boxes:
        # Letters also form closed shapes.
        if any(
            found.overlap(box) > 0.8 * box.area and box.height <= found.height * 1.15 for found, _, _ in texts
        ):
            continue
        surface = crop(pixels, box)
        fill = dominant_color(surface)
        edge = np.median(
            np.concatenate([surface[:2, box.width // 4 : -box.width // 4].reshape(-1, 3)]), axis=0
        )
        regions.append(
            RegionObservation(
                id=f"r{len(regions) + 1}",
                bounds=bounds(box),
                fill=to_hex(fill),
                border=to_hex(edge) if color_distance(edge, fill) > 10 else None,
                radius_pixels=radius,
                is_picture=min(box.width, box.height) >= 40 and is_picture(surface),
            )
        )

    texts.sort(key=lambda entry: (entry[0].top, entry[0].left))
    return ScreenObservations(
        width=width,
        height=height,
        texts=[
            TextObservation(
                id=f"t{index}",
                text=text,
                score=round(min(score, 1.0), 4),
                bounds=bounds(box),
                height_pixels=box.height,
                color=to_hex(ink_color(crop(pixels, box))),
            )
            for index, (box, text, score) in enumerate(texts[:MAX_TEXTS], start=1)
        ],
        regions=regions,
        colors=find_colors(pixels),
    )
