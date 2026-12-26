"""Turns measured boxes into rows and columns that adapt to the window, instead of fixed positions."""

from dataclasses import dataclass, field

from .blueprint import Component, Screen

PHONE_WIDTH = 390
CENTER_TOLERANCE = 0.03


@dataclass(frozen=True)
class Box:
    """CSS pixels."""

    left: float
    top: float
    width: float
    height: float

    @property
    def right(self) -> float:
        return self.left + self.width

    @property
    def bottom(self) -> float:
        return self.top + self.height


@dataclass
class Node:
    component: Component
    box: Box
    children: list["Node"] = field(default_factory=list)


def pixel_scale(screen: Screen) -> float:
    """Screenshot pixels per CSS pixel. Phones and high-density displays have more than one."""
    width, height = screen.viewport.width, screen.viewport.height
    if height / width > 1.5 and 600 < width < 1600:
        return width / PHONE_WIDTH
    return width / 1440 if width > 2000 else 1.0


def build_tree(screen: Screen, components: list[Component]) -> tuple[Box, list[Node]]:
    scale = pixel_scale(screen)
    width, height = screen.viewport.width / scale, screen.viewport.height / scale
    nodes = {
        component.id: Node(
            component,
            Box(
                component.bounds.x * width,
                component.bounds.y * height,
                component.bounds.width * width,
                component.bounds.height * height,
            ),
        )
        for component in components
    }
    roots: list[Node] = []
    for component in components:
        siblings = nodes[component.parent_id].children if component.parent_id in nodes else roots
        siblings.append(nodes[component.id])
    return Box(0, 0, width, height), roots


def surround(nodes: list[Node]) -> Box:
    left = min(node.box.left for node in nodes)
    top = min(node.box.top for node in nodes)
    return Box(
        left,
        top,
        max(node.box.right for node in nodes) - left,
        max(node.box.bottom for node in nodes) - top,
    )


def split_rows(nodes: list[Node]) -> list[list[Node]]:
    """Elements that overlap vertically by more than half share a row."""
    rows: list[list[Node]] = []
    for node in sorted(nodes, key=lambda item: (item.box.top, item.box.left)):
        if rows:
            row = surround(rows[-1])
            overlap = min(row.bottom, node.box.bottom) - max(row.top, node.box.top)
            if overlap > 0.5 * min(row.height, node.box.height):
                rows[-1].append(node)
                continue
        rows.append([node])
    return [sorted(row, key=lambda item: item.box.left) for row in rows]


def is_centered(box: Box, parent: Box) -> bool:
    left, right = box.left - parent.left, parent.right - box.right
    return abs(left - right) <= CENTER_TOLERANCE * parent.width and box.width < 0.92 * parent.width


def spacing(pixels: float, limit: int = 160) -> int:
    """Tailwind spacing steps of four pixels."""
    return round(max(0.0, min(pixels, limit)) / 4)
