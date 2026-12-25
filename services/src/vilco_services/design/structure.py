"""Rule-based interpretation of the observations. Nothing is sent elsewhere, and confidence is never high."""

import colorsys
from collections import Counter
from collections.abc import Iterable

from ..contracts import (
    Bounds,
    Element,
    ElementType,
    RegionObservation,
    ScreenAnalysis,
    ScreenObservations,
    TextObservation,
)

BODY_LINE_PIXELS = 20


def saturation(color: str) -> float:
    red, green, blue = (int(color[index : index + 2], 16) / 255 for index in (1, 3, 5))
    return colorsys.rgb_to_hsv(red, green, blue)[1]


def lightness(color: str) -> float:
    red, green, blue = (int(color[index : index + 2], 16) / 255 for index in (1, 3, 5))
    return colorsys.rgb_to_hls(red, green, blue)[1]


def is_vivid(color: str) -> bool:
    """Colors that draw attention, such as links. Very dark or pale tints do not count."""
    return saturation(color) > 0.5 and 0.25 < lightness(color) < 0.75


def most_common_color(colors: Iterable[str]) -> tuple[str, int] | None:
    """Groups nearly equal shades, which anti-aliasing produces, before counting."""
    groups: list[tuple[str, int]] = []
    for color, count in Counter(colors).most_common():
        for index, (leader, total) in enumerate(groups):
            channels = (1, 3, 5)
            if all(abs(int(color[at : at + 2], 16) - int(leader[at : at + 2], 16)) <= 40 for at in channels):
                groups[index] = (leader, total + count)
                break
        else:
            groups.append((color, count))
    return max(groups, key=lambda group: group[1]) if groups else None


def smallest_container(bounds: Bounds, regions: list[RegionObservation], own_id: str = "") -> str | None:
    containers = [
        region
        for region in regions
        if region.id != own_id and region.bounds.area > bounds.area and region.bounds.contains(bounds)
    ]
    return min(containers, key=lambda region: region.bounds.area).id if containers else None


def find_label_above(region: RegionObservation, texts: list[TextObservation]) -> TextObservation | None:
    """The closest text just above a field that starts at about the same left edge."""
    above = [
        text
        for text in texts
        if abs(text.bounds.x - region.bounds.x) < 0.02
        and -0.004 <= region.bounds.y - (text.bounds.y + text.bounds.height) < text.bounds.height
    ]
    return max(above, key=lambda text: text.bounds.y) if above else None


def classify_region(
    region: RegionObservation,
    texts: list[TextObservation],
    child_regions: int,
    screen: ScreenObservations,
    scale: float,
) -> ElementType:
    width = region.bounds.width * screen.width / scale
    height = region.bounds.height * screen.height / scale
    if region.is_picture:
        return "image"
    if region.bounds.width > 0.9 and region.bounds.y < 0.02 and region.bounds.height < 0.16:
        return "header"
    if region.bounds.height > 0.7 and region.bounds.width < 0.3 and region.bounds.x < 0.02:
        return "sidebar"
    if child_regions == 0 and height <= 90:
        if len(texts) == 1:
            text = texts[0].bounds
            left_gap = text.x - region.bounds.x
            right_gap = region.bounds.x + region.bounds.width - text.x - text.width
            centered = abs(left_gap - right_gap) < 0.12 * region.bounds.width + 0.004
            if height < 28 and centered:
                return "badge"
            if centered and region.bounds.width < 0.95:
                return "button"
            if region.border is not None and lightness(region.fill) > 0.9:
                return "input"
        if not texts and region.border is not None and width > 3 * height and height >= 24:
            return "input"
        if not texts and max(width, height) <= 28:
            return (
                "checkbox"
                if region.border is not None and region.radius_pixels / scale < width / 3
                else "icon"
            )
        if not texts and max(width, height) <= 64:
            return "icon"
    return "card" if texts or child_regions else "unknown"


def analyze_locally(screen: ScreenObservations) -> ScreenAnalysis:
    text_parents = {text.id: smallest_container(text.bounds, screen.regions) for text in screen.texts}
    region_parents = {
        region.id: smallest_container(region.bounds, screen.regions, region.id) for region in screen.regions
    }
    child_counts = Counter(parent for parent in region_parents.values() if parent)
    # The lower third is body text, even on a screen with only a title and one line.
    heights = sorted(text.height_pixels for text in screen.texts)
    body_height = heights[(len(heights) - 1) // 3] if heights else 0
    # Body text is normally about 20 pixels tall with its line box. High-density screenshots multiply that.
    scale = max(1.0, body_height / BODY_LINE_PIXELS)

    elements: list[Element] = []
    labelled: set[str] = set()
    for region in screen.regions:
        inside = [text for text in screen.texts if text_parents[text.id] == region.id]
        kind = classify_region(region, inside, child_counts[region.id], screen, scale)
        # A button's or field's own text belongs to it instead of being a separate element.
        label = inside[0] if kind in ("button", "badge", "input") and inside else None
        if label is not None:
            labelled.add(label.id)
        # A field is named after its label, and keeps its own text, such as a placeholder.
        name_source = (find_label_above(region, screen.texts) if kind == "input" else None) or label
        elements.append(
            Element(
                key=region.id,
                type=kind,
                name=(name_source.text if name_source else kind.replace("_", " ").capitalize())[:120],
                text=label.text if label else None,
                bounds=region.bounds,
                parent_key=region_parents[region.id],
                evidence_ids=[region.id, *([name_source.id] if name_source else [])],
                evidence_status="observed",
                confidence="medium" if name_source else "low",
            )
        )

    headings = []
    for text in screen.texts:
        if text.id in labelled:
            continue
        if text.height_pixels >= 1.22 * body_height:
            kind = "heading"
            headings.append(text)
        elif is_vivid(text.color):
            kind = "link"
        else:
            kind = "text"
        elements.append(
            Element(
                key=text.id,
                type=kind,
                name=text.text[:120],
                text=text.text,
                bounds=text.bounds,
                parent_key=text_parents[text.id],
                evidence_ids=[text.id],
                evidence_status="observed",
                confidence="medium",
            )
        )

    # A vivid heading is more often a brand name than the title of the screen.
    title = (
        max(headings, key=lambda text: (not is_vivid(text.color), text.height_pixels)).text
        if headings
        else "Untitled screen"
    )
    return ScreenAnalysis(
        name=title[:120],
        purpose="",
        elements=elements[:500],
        warnings=["Element types come from simple visual rules. Review them before continuing."],
    )
