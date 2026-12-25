"""Compares screens to find design tokens, repeated parts and likely navigation."""

import re
from collections import Counter, defaultdict

from ..contracts import (
    CrossScreenAnalysis,
    CrossScreenInput,
    ElementType,
    NavigationHypothesis,
    SharedPattern,
    Token,
)
from .structure import is_vivid, most_common_color

COMMON_WORDS = {"a", "an", "and", "in", "my", "of", "on", "page", "screen", "the", "to", "your", "view"}


def cluster_sizes(sizes: list[int]) -> list[tuple[int, int]]:
    """Groups values within 12% of each other and returns (typical value, count), largest first."""
    clusters: list[list[int]] = []
    for size in sorted(sizes, reverse=True):
        if clusters and size >= 0.88 * clusters[-1][0]:
            clusters[-1].append(size)
        else:
            clusters.append([size])
    return [(sorted(cluster)[len(cluster) // 2], len(cluster)) for cluster in clusters]


def find_tokens(screens: list[CrossScreenInput]) -> list[Token]:
    texts = [text.color for screen in screens for text in screen.observations.texts]
    regions = [
        region for screen in screens for region in screen.observations.regions if not region.is_picture
    ]
    fills = [region.fill for region in regions]
    candidates = {
        "background": [
            screen.observations.colors[0].color for screen in screens if screen.observations.colors
        ],
        "text": [color for color in texts if not is_vivid(color)] or texts,
        "accent": [color for color in fills if is_vivid(color)]
        or [color for color in texts if is_vivid(color)],
        "surface": [color for color in fills if not is_vivid(color)],
        "border": [region.border for region in regions if region.border and not is_vivid(region.border)],
    }
    tokens = [
        Token(category="color", name=name, value=found[0], usage_count=found[1])
        for name, colors in candidates.items()
        if (found := most_common_color(colors)) is not None
    ]

    sizes = cluster_sizes([text.height_pixels for screen in screens for text in screen.observations.texts])
    frequent = sorted(sizes, key=lambda entry: entry[1], reverse=True)[:6]
    for position, (size, count) in enumerate(sorted(frequent, reverse=True), start=1):
        tokens.append(
            Token(category="typography", name=f"text-{position}", value=f"{size}px line", usage_count=count)
        )

    radii = Counter(region.radius_pixels for region in regions if 2 <= region.radius_pixels <= 40)
    for position, (radius, count) in enumerate(sorted(radii.most_common(3)), start=1):
        tokens.append(
            Token(category="radius", name=f"radius-{position}", value=f"{radius}px", usage_count=count)
        )
    return tokens


def find_shared_patterns(screens: list[CrossScreenInput]) -> list[SharedPattern]:
    """The same kind of element, with the same text, at about the same height on several screens."""
    seen: defaultdict[tuple[ElementType, str], dict[str, float]] = defaultdict(dict)
    for screen in screens:
        for element in screen.analysis.elements:
            if element.text:
                seen[(element.type, element.text.casefold())].setdefault(screen.screen_id, element.bounds.y)
    return [
        SharedPattern(type=kind, text=text, screen_ids=sorted(positions))
        for (kind, text), positions in seen.items()
        if len(positions) > 1 and max(positions.values()) - min(positions.values()) < 0.06
    ][:100]


def words(text: str) -> set[str]:
    return set(re.findall(r"\w+", text.casefold())) - COMMON_WORDS


def find_navigation(screens: list[CrossScreenInput]) -> list[NavigationHypothesis]:
    """A label that names another screen may lead there. The user has to confirm it."""
    names = {screen.screen_id: words(screen.analysis.name) for screen in screens}
    found = []
    for screen in screens:
        for element in screen.analysis.elements:
            label = words(element.text or "")
            if element.type not in ("button", "link", "tab", "list_item") or not label:
                continue
            for target_id, target in names.items():
                if (
                    target_id != screen.screen_id
                    and target
                    and len(label & target) / len(label | target) >= 0.6
                ):
                    found.append(
                        NavigationHypothesis(
                            from_screen_id=screen.screen_id,
                            element_key=element.key,
                            to_screen_id=target_id,
                            reason=f'The label "{(element.text or "")[:80]}" resembles the screen name.',
                        )
                    )
    return found[:200]


def compare(screens: list[CrossScreenInput]) -> CrossScreenAnalysis:
    return CrossScreenAnalysis(
        tokens=find_tokens(screens),
        shared_patterns=find_shared_patterns(screens),
        navigation=find_navigation(screens),
    )
