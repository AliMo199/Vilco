"""The React + TypeScript + Tailwind adapter."""

import json
from dataclasses import dataclass, field, replace
from importlib.resources import files
from itertools import pairwise

from .blueprint import Blueprint, Component, Entity, Interaction, Screen
from .files import read_tree
from .layout import Box, Node, build_tree, is_centered, pixel_scale, spacing, split_rows, surround
from .text import html_text, jsx_text, kebab, markdown_text, pascal, ts_string, unique

ADAPTER_ID = "react-tailwind"
ADAPTER_VERSION = "1.2.0"
TEMPLATE = files(__package__).joinpath("templates", "react")

ACCOUNT_KINDS = {"identity:sign_in": "signIn", "identity:register": "register"}
DEFAULT_COLORS = {
    "background": "#ffffff",
    "text": "#0f172a",
    "accent": "#1d4ed8",
    "surface": "#ffffff",
    "border": "#cbd5e1",
}
# "line" instead of "border", because Tailwind already uses that name for border utilities.
COLOR_NAMES = {
    "background": "page",
    "text": "ink",
    "accent": "accent",
    "surface": "surface",
    "border": "line",
}
FONT_SIZES = [
    (12, "xs"),
    (14, "sm"),
    (16, "base"),
    (18, "lg"),
    (20, "xl"),
    (24, "2xl"),
    (30, "3xl"),
    (36, "4xl"),
    (48, "5xl"),
    (60, "6xl"),
]
FIELD_TYPES = {"input", "select", "checkbox", "radio", "toggle"}
CONTAINER_TAGS = {"header": "header", "footer": "footer", "sidebar": "aside", "navigation": "nav"}
INPUT_TYPES = {
    "integer": ("number", "1"),
    "decimal": ("number", "any"),
    "date": ("date", None),
    "datetime": ("datetime-local", None),
    "email": ("email", None),
    "url": ("url", None),
}


def channels(color: str) -> tuple[int, int, int]:
    return int(color[1:3], 16), int(color[3:5], 16), int(color[5:7], 16)


def distance(first: str, second: str) -> int:
    return max(abs(a - b) for a, b in zip(channels(first), channels(second), strict=True))


def luminance(color: str) -> float:
    linear = [
        value / 255 / 12.92 if value / 255 <= 0.04045 else ((value / 255 + 0.055) / 1.055) ** 2.4
        for value in channels(color)
    ]
    return 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2]


def contrast(first: str, second: str) -> float:
    lighter, darker = sorted((luminance(first), luminance(second)), reverse=True)
    return (lighter + 0.05) / (darker + 0.05)


@dataclass
class Project:
    blueprint: Blueprint
    colors: dict[str, str]
    interactions: dict[str, Interaction]
    routes: dict[str, str]
    entities: dict[str, Entity]
    operations: set[tuple[str, str]]
    # Whether a generated backend runs next to this application.
    connected: bool = False
    # How far elements must move down, in CSS pixels, according to a comparison with the design.
    shifts: dict[str, int] = field(default_factory=dict)


@dataclass
class PageWriter:
    """Writes one screen. Collects what it uses, so that imports are exact."""

    project: Project
    screen: Screen
    controls: set[str] = field(default_factory=set)
    components: set[str] = field(default_factory=set)
    uses_link: bool = False
    uses_notice: bool = False
    names: set[str] = field(default_factory=set)
    labelled: set[str] = field(default_factory=set)
    label_ids: dict[str, str] = field(default_factory=dict)
    applied_shift: int = 0
    # Above zero inside rows with several elements next to each other, which do not push each other down.
    side_by_side: int = 0
    main_heading: str | None = None
    submit: Component | None = None
    form_owner: str | None = None
    background: str = "#ffffff"

    def write(self, function_name: str) -> str:
        project, screen = self.project, self.screen
        listed = set(screen.components)
        components = [item for item in project.blueprint.components if item.id in listed]
        page, roots = build_tree(screen, components)
        self.background = project.colors["background"]
        headings = [item for item in components if item.type == "heading"]
        if headings:
            self.main_heading = max(headings, key=self._text_height).id
        self.submit = self._find_submit(components)
        self.form_owner = self._find_form_owner(roots, components)

        body = self._children(roots, page, is_page=True)
        if self.main_heading is None:
            body = [f'<h1 className="sr-only">{jsx_text(screen.name)}</h1>', *body]
        if self.form_owner == "":
            body = self._wrap_form(body, "")
        lines = [
            '<main className="flow-root min-h-screen bg-page px-4 pb-10 text-ink">',
            *indent(body),
            "</main>",
        ]
        return "\n".join(
            [
                *self._imports(),
                "",
                f"export function {function_name}() {{",
                *self._hooks(),
                "  return (",
                *indent(lines, 2),
                "  );",
                "}",
                "",
            ]
        )

    # --- forms

    def _find_submit(self, components: list[Component]) -> Component | None:
        if not any(item.type in FIELD_TYPES for item in components):
            return None
        buttons = [item for item in components if item.type == "button"]
        for action in ("create_record", "submit_form", "search"):
            for button in buttons:
                interaction = self.project.interactions.get(button.id)
                if interaction and interaction.action_type == action:
                    return button
        return None

    def _find_form_owner(self, roots: list[Node], components: list[Component]) -> str | None:
        """The innermost container with every field and the submit button. Empty means the whole page."""
        if self.submit is None:
            return None
        needed = {item.id for item in components if item.type in FIELD_TYPES} | {self.submit.id}

        def contained(node: Node) -> set[str]:
            return {node.component.id}.union(*(contained(child) for child in node.children))

        owner, candidates = "", roots
        while True:
            inner = next(
                (
                    node
                    for node in candidates
                    if node.children and needed <= contained(node) - {node.component.id}
                ),
                None,
            )
            if inner is None:
                return owner
            owner, candidates = inner.component.id, inner.children

    def _wrap_form(self, body: list[str], class_name: str) -> list[str]:
        assert self.submit is not None  # noqa: S101 - callers check form_owner first
        interaction = self.project.interactions[self.submit.id]
        attributes = f" className={ts_string(class_name)}" if class_name else ""
        entity = self.project.entities.get(interaction.target_id or "")
        if (
            interaction.action_type == "create_record"
            and entity
            and (entity.id, "create") in self.project.operations
        ):
            self.components.add("RecordForm")
            return [f'<RecordForm entity="{entity.name}"{attributes}>', *indent(body), "</RecordForm>"]
        account_kind = ACCOUNT_KINDS.get(interaction.target_id or "")
        if self.project.connected and account_kind and self._has_credentials():
            self.components.add("AccountForm")
            return [f'<AccountForm kind="{account_kind}"{attributes}>', *indent(body), "</AccountForm>"]
        self.components.add("PlainForm")
        message = (
            "Search is not connected yet."
            if interaction.action_type == "search"
            else "This form is not connected yet."
        )
        return [f'<PlainForm message="{message}"{attributes}>', *indent(body), "</PlainForm>"]

    def _has_credentials(self) -> bool:
        listed = set(self.screen.components)
        fields = {
            item.binding.field
            for item in self.project.blueprint.components
            if item.id in listed and item.binding and item.binding.entity_id == "identity"
        }
        return {"email", "password"} <= fields

    # --- layout

    def _children(
        self, nodes: list[Node], parent: Box, is_page: bool = False, extra_top: float = 0
    ) -> list[str]:
        nodes = self._without_field_labels(nodes)
        if not nodes:
            return []
        content = surround(nodes)
        # A narrow block in the middle, such as a sign-in form with a logo above it, stays together.
        if is_page and is_centered(content, parent):
            top = self._space(split_rows(nodes)[0], content.top - parent.top, 480)
            inner = self._children(nodes, content)
            return [
                f'<div className="mx-auto max-w-[{round(content.width)}px] pt-{top}">',
                *indent(inner),
                "</div>",
            ]

        lines: list[str] = []
        previous_bottom = parent.top + extra_top
        for row in split_rows(nodes):
            box = surround(row)
            margin = self._space(row, box.top - previous_bottom)
            top_class = f"mt-{margin}" if margin else ""
            lines += self._row(row, parent, top_class, is_page)
            previous_bottom = box.bottom
        return lines

    def _row(self, row: list[Node], parent: Box, top_class: str, is_page: bool) -> list[str]:
        # Room for the padding of the page is already there. Small screens have no space to indent.
        left = surround(row).left - parent.left - (16 if is_page else 0)
        indentation = f"sm:ml-{spacing(left, 480)}" if left >= 8 else ""
        if len(row) == 1:
            node = row[0]
            is_text = node.component.type in (
                "text",
                "heading",
                "link",
                "badge",
                "button",
                "tab",
                "checkbox",
                "radio",
                "toggle",
            )
            limit = (
                []
                if is_text or node.box.width >= 0.92 * parent.width
                else ["w-full", f"max-w-[{round(node.box.width)}px]"]
            )
            alignment = [*limit, indentation]
            if is_centered(node.box, parent):
                alignment = (
                    ["text-center"]
                    if node.component.type in ("text", "heading", "link", "badge")
                    else ["mx-auto", *limit]
                )
            elif is_page and node.box.width >= 0.98 * parent.width:
                # Bars reach the edges of the window, past the padding of the page.
                alignment = ["-mx-4"]
            if node.component.type in ("button", "link", "tab", "list_item", "icon"):
                # These flow like text, so without a block of their own two rows could share a line.
                return [
                    f"<div{class_attribute(classes(top_class, *alignment))}>",
                    *indent(self._node(node, parent, "")),
                    "</div>",
                ]
            return self._node(node, parent, classes(top_class, *alignment))

        top_class = classes(top_class, indentation)
        gap = min(right.box.left - left.box.right for left, right in pairwise(row))
        widest = [node for node in row if node.box.width > 0.2 * parent.width]
        if row[0].component.type == "sidebar":
            side, *rest = row
            self.side_by_side += 1
            inner = self._children(rest, surround(rest))
            beside = self._node(side, parent, f"shrink-0 md:w-[{round(side.box.width)}px]")
            self.side_by_side -= 1
            return [
                f'<div className="{classes(top_class, "flex flex-col gap-6 md:flex-row")}">',
                *indent(beside),
                *indent(['<div className="min-w-0 grow">', *indent(inner), "</div>"]),
                "</div>",
            ]
        if len(widest) == len(row) and len(row) <= 6:
            layout = f"grid gap-{spacing(gap, 48)} sm:grid-cols-{len(row)}"
        else:
            reaches_both_sides = (
                row[0].box.left - parent.left < 0.1 * parent.width
                and parent.right - row[-1].box.right < 0.1 * parent.width
            )
            spread = " justify-between" if reaches_both_sides and gap > 0.1 * parent.width else ""
            layout = f"flex flex-wrap items-center gap-x-{max(2, spacing(gap, 48))} gap-y-2{spread}"
        lines = [f'<div className="{classes(top_class, layout)}">']
        self.side_by_side += 1
        for node in row:
            lines += indent(self._node(node, node.box, ""))
        self.side_by_side -= 1
        return [*lines, "</div>"]

    def _space(self, row: list[Node], pixels: float, limit: int = 160) -> int:
        """
        The space above a row. After a comparison with the design, it also corrects how far the row was off.
        Everything below moves along, so only the part that is not corrected yet is added.
        """
        steps = spacing(pixels, limit)
        ids = [
            identifier
            for node in row
            for identifier in (self.label_ids.get(node.component.id), node.component.id)
        ]
        wanted = next((self.project.shifts[item] for item in ids if item in self.project.shifts), None)
        if wanted is None or self.side_by_side > 0:
            return steps
        corrected = max(0, steps + round((wanted - self.applied_shift) / 4))
        self.applied_shift += (corrected - steps) * 4
        return corrected

    def _without_field_labels(self, nodes: list[Node]) -> list[Node]:
        """The label above a field becomes part of the field, so the separate text would repeat it."""
        labels: dict[str, Node] = {}
        for item in nodes:
            if item.component.type not in ("input", "select"):
                continue
            for text in nodes:
                if (
                    text.component.type in ("text", "link", "heading")
                    and text.component.text == item.component.name
                    and 0 <= item.box.top - text.box.top < 60
                    and abs(item.box.left - text.box.left) < 24
                ):
                    labels[item.component.id] = text
                    self.label_ids[item.component.id] = text.component.id
        self.labelled |= labels.keys()
        used = {text.component.id for text in labels.values()}
        return [
            replace(node, box=surround([node, labels[node.component.id]]))
            if node.component.id in labels
            else node
            for node in nodes
            if node.component.id not in used
        ]

    # --- elements

    def _node(self, node: Node, parent: Box, extra: str) -> list[str]:
        component = node.component
        kind = component.type
        if kind == "heading":
            tag = "h1" if component.id == self.main_heading else "h2"
            return self._text(
                tag, component, classes(extra, self._font(component), "font-semibold", self._ink(component))
            )
        if kind in ("link", "tab", "list_item") and not node.children:
            return self._action(
                component,
                classes(
                    extra,
                    self._font(component),
                    "text-left underline underline-offset-2",
                    self._ink(component, "accent"),
                ),
            )
        if kind == "button":
            return self._button(node, parent, extra)
        if kind in FIELD_TYPES:
            return self._field(component, extra)
        if kind in ("table", "list") and component.binding is not None:
            entity = self.project.entities.get(component.binding.entity_id)
            if entity and (entity.id, "list") in self.project.operations:
                self.components.add("RecordTable")
                return [
                    f'<RecordTable entity="{entity.name}" label={jsx_text(component.name)}{class_attribute(extra)} />'
                ]
        if kind in ("image", "chart"):
            self.controls.add("Placeholder")
            return [
                f"<Placeholder label={jsx_text(component.name)}{class_attribute(classes(extra, f'h-[{round(node.box.height)}px] w-full max-w-[{round(node.box.width)}px]'))} />"
            ]
        if kind == "icon" and not node.children:
            return [
                f'<span aria-hidden="true" className="{classes(extra, "inline-block size-6 rounded bg-slate-300")}" />'
            ]
        if kind == "divider":
            return [f'<hr className="{classes(extra, "border-line")}" />']
        if kind == "badge" and not node.children:
            return self._text("p", component, classes(extra, "text-xs font-medium"))
        if not node.children:
            if component.text:
                return self._text("p", component, classes(extra, self._font(component), self._ink(component)))
            if kind in ("table", "list"):
                return [
                    f'<p className="{classes(extra, "rounded-control border border-line p-4 text-sm")}">{jsx_text(component.name)}</p>'
                ]
            return []
        return self._container(node, extra)

    def _container(self, node: Node, extra: str) -> list[str]:
        component, box = node.component, node.box
        content = surround(node.children)
        surface = ""
        outer_background = self.background
        if component.type in ("card", "form", "modal", "header", "footer", "sidebar", "container"):
            style = component.style
            fill = style.fill if style and style.fill else None
            if fill or component.type in ("card", "form", "modal"):
                self.background = fill or self.project.colors["surface"]
                surface = self._color("bg", self.background)
            if (style is None and component.type == "card") or (style and style.border):
                border = style.border if style and style.border else self.project.colors["border"]
                surface = classes(surface, "border", self._color("border", border))
            if component.type in ("card", "form", "modal"):
                surface = classes(surface, "rounded-panel")
        padding_x = spacing(min(content.left - box.left, box.right - content.right), 48)
        padding_top, padding_bottom = (
            spacing(content.top - box.top, 64),
            spacing(box.bottom - content.bottom, 64),
        )
        padding = f"px-{padding_x} pt-{padding_top} pb-{padding_bottom}"
        inner_box = Box(content.left, content.top, content.width, content.height)
        body = self._children(node.children, inner_box)
        self.background = outer_background

        class_name = classes(extra, surface, padding)
        if component.id == self.form_owner:
            return self._wrap_form(body, class_name)
        tag = CONTAINER_TAGS.get(
            component.type, "section" if component.type in ("card", "form", "modal") else "div"
        )
        label = f" aria-label={jsx_text(component.name)}" if tag in ("aside", "nav") else ""
        return [f'<{tag}{label} className="{class_name}">', *indent(body), f"</{tag}>"]

    def _button(self, node: Node, parent: Box, extra: str) -> list[str]:
        component = node.component
        style = component.style
        fill = style.fill if style and style.fill else self.project.colors["accent"]
        ink = "#ffffff" if contrast(fill, "#ffffff") >= contrast(fill, "#0f172a") else "#0f172a"
        share = node.box.width / parent.width if node.box is not parent else 0
        width = (
            "w-full" if share > 0.98 else f"w-full max-w-[{round(node.box.width)}px]" if share > 0.5 else ""
        )
        look = classes(
            extra,
            self._color("bg", fill),
            "text-white" if ink == "#ffffff" else "text-slate-900",
            "border border-line" if distance(fill, self.background) < 12 else "",
            "rounded-control",
            width,
        )
        return self._action(component, look, is_button=True)

    def _action(self, component: Component, class_name: str, is_button: bool = False) -> list[str]:
        """Navigation becomes a link. Behavior that is not built says so when used."""
        label = jsx_text(component.text or component.name)
        interaction = self.project.interactions.get(component.id)
        route = self.project.routes.get(interaction.target_id or "") if interaction else None
        if interaction and interaction.action_type == "navigate" and route:
            self.uses_link = True
            shape = (
                "inline-flex min-h-10 items-center justify-center px-4 text-sm font-medium"
                if is_button
                else "inline-block"
            )
            return [f'<Link to="{route}" className="{classes(shape, class_name)}">{label}</Link>']
        if self.submit is not None and component.id == self.submit.id:
            self.controls.add("Button")
            return [f'<Button type="submit" className="{class_name}">{label}</Button>']
        if interaction is None:
            # The user said that this control does nothing.
            tag, look = (
                ("span", "inline-flex min-h-10 items-center px-4 text-sm font-medium")
                if is_button
                else ("p", "")
            )
            return [f'<{tag} className="{classes(look, class_name)}">{label}</{tag}>']

        self.uses_notice = True
        message = {
            "search": "Search is not connected yet.",
            "delete_record": "Choose a record in its list to delete it.",
        }.get(interaction.action_type, "This is not decided yet.")
        opening = f'className="{class_name}" onClick={{() => {{ notice.show("{message}"); }}}}'
        if is_button:
            self.controls.add("Button")
            return [f"<Button {opening}>{label}</Button>"]
        return [f'<button type="button" {opening}>{label}</button>']

    def _field(self, component: Component, extra: str) -> list[str]:
        definition = None
        account_field = (
            component.binding.field
            if component.binding and component.binding.entity_id == "identity"
            else None
        )
        if component.binding is not None:
            entity = self.project.entities.get(component.binding.entity_id)
            definition = (
                next((item for item in entity.fields if item.name == component.binding.field), None)
                if entity
                else None
            )
        if definition is not None and definition.name.lower() not in self.names:
            self.names.add(definition.name.lower())
            name = definition.name
        elif account_field and account_field.lower() not in self.names:
            self.names.add(account_field.lower())
            name = account_field
        else:
            stem = pascal(component.name, "Field")
            name = unique(stem[0].lower() + stem[1:], self.names)

        attributes = [f"label={jsx_text(component.name)}", f'name="{name}"']
        if component.type in ("checkbox", "radio", "toggle"):
            tag = "CheckField"
            if component.type == "radio":
                attributes.append('type="radio"')
        elif component.type == "select":
            tag = "SelectField"
        elif definition is not None and definition.type == "text":
            tag = "TextArea"
        else:
            tag = "TextField"
            kind, step = INPUT_TYPES.get(definition.type, ("text", None)) if definition else ("text", None)
            if definition is None and "password" in component.name.lower():
                kind = "password"
                attributes.append('autoComplete="off"')
            if account_field == "email":
                kind = "email"
                attributes.append('autoComplete="username"')
            attributes.append(f'type="{kind}"')
            if step:
                attributes.append(f'step="{step}"')
        if (
            account_field in ("email", "password") or (definition is not None and definition.required)
        ) and tag != "CheckField":
            attributes.append("required")
        if tag != "CheckField" and component.id not in self.labelled:
            attributes.append("hideLabel")
            if component.text:
                attributes.append(f"placeholder={jsx_text(component.text)}")
        self.controls.add(tag)
        return [f"<{tag} {' '.join(attributes)}{class_attribute(extra)} />"]

    @staticmethod
    def _text(tag: str, component: Component, class_name: str) -> list[str]:
        return [f'<{tag} className="{class_name}">{jsx_text(component.text or component.name)}</{tag}>']

    # --- styles

    def _color(self, prefix: str, color: str) -> str:
        """Uses a design token when the color is practically the same."""
        colors = self.project.colors
        token = min(colors, key=lambda name: distance(color, colors[name]))
        return (
            f"{prefix}-{COLOR_NAMES[token]}"
            if distance(color, colors[token]) <= 10
            else f"{prefix}-[{color}]"
        )

    def _ink(self, component: Component, fallback: str = "") -> str:
        """Keeps a measured text color only when it is distinct and readable."""
        color = component.style.text_color if component.style else None
        if color is None or contrast(color, self.background) < 4.5:
            return f"text-{fallback}" if fallback else ""
        if not fallback and distance(color, self.project.colors["text"]) <= 60:
            return ""
        return self._color("text", color)

    @staticmethod
    def _text_height(component: Component) -> float:
        height = component.style.text_height_pixels if component.style else None
        return height or 0

    def _font(self, component: Component) -> str:
        height = self._text_height(component)
        if not height:
            return "text-xl" if component.type == "heading" else "text-sm"
        # The measured line box is about 1.4 times the font size.
        pixels = height / pixel_scale(self.screen) * 0.7
        return "text-" + min(FONT_SIZES, key=lambda size: abs(size[0] - pixels))[1]

    # --- module

    def _hooks(self) -> list[str]:
        return ["  const notice = useNotice();"] if self.uses_notice else []

    def _imports(self) -> list[str]:
        lines = ['import { Link } from "react-router";'] if self.uses_link else []
        if self.uses_notice:
            lines.append('import { useNotice } from "../../components/notice-context";')
        lines += [f'import {{ {name} }} from "../../components/{name}";' for name in sorted(self.components)]
        if self.controls:
            lines.append(
                f'import {{ {", ".join(sorted(self.controls))} }} from "../../design-system/controls";'
            )
        return lines


def classes(*names: str) -> str:
    return " ".join(name for name in names if name)


def class_attribute(class_name: str) -> str:
    return f' className="{class_name}"' if class_name else ""


def indent(lines: list[str], levels: int = 1) -> list[str]:
    return [f"{'  ' * levels}{line}" for line in lines]


def write_styles(project: Project) -> str:
    radii = [int(value[:-2]) for value in project.blueprint.design_system.radii.values()]
    control = min(radii, default=6)
    colors = [f"  --color-{COLOR_NAMES[token]}: {value};" for token, value in project.colors.items()]
    return "\n".join(
        [
            '@import "tailwindcss";',
            "",
            "/* Values measured in the design. Change them here to restyle the whole application. */",
            "@theme {",
            '  --font-sans: "Inter", "Segoe UI", system-ui, sans-serif;',
            *colors,
            f"  --radius-control: {min(control, 24)}px;",
            f"  --radius-panel: {min(max(radii, default=8), 32)}px;",
            "}",
            "",
            "@layer base {",
            "  :focus-visible {",
            "    outline: 2px solid var(--color-accent);",
            "    outline-offset: 2px;",
            "  }",
            "}",
            "",
        ]
    )


def write_entities(project: Project) -> str:
    types = {"integer": "number", "decimal": "number", "boolean": "boolean"}
    lines = [
        "export interface Field {",
        "  name: string;",
        "  label: string;",
        "  type: string;",
        "}",
        "",
    ]
    entities = list(project.entities.values())
    for entity in entities:
        lines += [
            f"export interface {entity.name} {{",
            "  id: string;",
            *(f"  {item.name}: {types.get(item.type, 'string')} | null;" for item in entity.fields),
            "}",
            "",
        ]
    lines += [
        "export interface EntityMap {",
        *(f"  {entity.name}: {entity.name};" for entity in entities),
        "}",
        "",
    ]
    lines += [
        "export type EntityName = keyof EntityMap;",
        "",
        "interface EntityInfo {",
        "  path: string;",
        "  canDelete: boolean;",
        "  fields: Field[];",
        "}",
        "",
        "export const entities: Record<EntityName, EntityInfo> = {",
    ]
    for entity in entities:
        path = next(
            (
                item.path.removesuffix("/{id}")
                for item in project.blueprint.api.operations
                if item.entity_id == entity.id
            ),
            f"/api/{kebab(entity.name)}s",
        )
        can_delete = "true" if (entity.id, "delete") in project.operations else "false"
        lines += [
            f"  {entity.name}: {{",
            f'    path: "{path}",',
            f"    canDelete: {can_delete},",
            "    fields: [",
            *(
                f'      {{ name: "{item.name}", label: {ts_string(item.label)}, type: "{item.type}" }},'
                for item in entity.fields
            ),
            "    ],",
            "  },",
        ]
    return "\n".join([*lines, "};", ""])


def write_readme(blueprint: Blueprint) -> str:
    unresolved = [f"- {markdown_text(item.note)}" for item in blueprint.quality.unresolved]
    description = (
        [markdown_text(blueprint.application.description), ""] if blueprint.application.description else []
    )
    return "\n".join(
        [
            f"# {markdown_text(blueprint.application.name)}",
            "",
            *description,
            f"Generated by Vilco from Blueprint version {blueprint.version}.",
            "",
            "## Run it",
            "",
            "You need Node.js 22 or later.",
            "",
            "```",
            "npm ci",
            "npm run dev",
            "```",
            "",
            "`npm run typecheck`, `npm run lint`, `npm test` and `npm run build` check the project.",
            "",
            "## Data",
            "",
            "Records are kept in the browser until `VITE_API_URL` in `.env` points to a backend. This is only for",
            "trying the application. Do not enter real personal data.",
            "",
            "## Before you use it for real",
            "",
            "Have a developer review this project. A successful build does not make it ready for production.",
            "",
            "- Signing in and access rules are not part of this project.",
            "- Pictures, charts and icons are placeholders.",
            *unresolved,
            "",
        ]
    )


def write_notices(lock: str) -> str:
    """Lists every package that can end up in the built application."""
    packages = json.loads(lock)["packages"]
    rows = [
        f"- {path.removeprefix('node_modules/')} {info['version']}: {info.get('license', 'see package')}"
        for path, info in sorted(packages.items())
        if path and not info.get("dev") and not info.get("devOptional")
    ]
    return "\n".join(
        ["# Third-party software", "", "The built application contains these packages:", "", *rows, ""]
    )


def write_config(connected: bool, sign_in_path: str | None, next_path: str) -> str:
    if not connected:
        return "\n".join(
            [
                "/** Address of a backend. Without one, records are kept in this browser only. */",
                'export const apiUrl: string = (import.meta.env.VITE_API_URL as string | undefined) ?? "";',
                'export const usesDemoData: boolean = apiUrl === "";',
                "export const signInPath: string | null = null;",
                "",
            ]
        )
    return "\n".join(
        [
            "/** The backend answers on the same address, below /api. */",
            'export const apiUrl: string = "";',
            "export const usesDemoData: boolean = false;",
            f"export const signInPath: string | null = {json.dumps(sign_in_path)};",
            f"export const afterSignInPath: string = {json.dumps(next_path)};",
            "",
        ]
    )


@dataclass(frozen=True)
class AccountPages:
    """Where people sign in and register. A built-in page covers whatever the design leaves out."""

    sign_in: str
    register: str
    built_in: str | None


def find_account_pages(blueprint: Blueprint) -> AccountPages:
    found: dict[str, str] = {}
    for screen in blueprint.screens:
        listed = set(screen.components)
        fields = {
            item.binding.field
            for item in blueprint.components
            if item.id in listed and item.binding and item.binding.entity_id == "identity"
        }
        for interaction in blueprint.interactions:
            kind = ACCOUNT_KINDS.get(interaction.target_id or "")
            if kind and interaction.source_component_id in listed and {"email", "password"} <= fields:
                found.setdefault(kind, screen.route)
    routes = {screen.route for screen in blueprint.screens}
    built_in = next(path for path in ("/account", "/your-account", "/app-account") if path not in routes)
    return AccountPages(
        found.get("signIn", built_in),
        found.get("register", built_in),
        built_in,
    )


def generate(
    blueprint: Blueprint,
    connected: bool = False,
    accounts: AccountPages | None = None,
    shifts: dict[str, int] | None = None,
) -> dict[str, str]:
    tokens = blueprint.design_system.colors
    project = Project(
        blueprint=blueprint,
        colors={token: tokens.get(token, default) for token, default in DEFAULT_COLORS.items()},
        interactions={item.source_component_id: item for item in blueprint.interactions},
        routes={screen.id: screen.route for screen in blueprint.screens},
        entities={entity.id: entity for entity in blueprint.data_model.entities},
        operations={(item.entity_id, item.action) for item in blueprint.api.operations},
        connected=connected,
        shifts=shifts or {},
    )
    template = read_tree(TEMPLATE)
    optional = ("data/", "account/", "connected/", "fullstack/")
    output = {
        path: content
        for path, content in template.items()
        if not path.startswith(optional) and path not in ("gitignore", "env.example")
    }
    output[".gitignore"] = template["gitignore"]
    output[".env.example"] = template["env.example"]

    def include(folder: str) -> None:
        output.update(
            {
                path.removeprefix(folder): content
                for path, content in template.items()
                if path.startswith(folder)
            }
        )

    if connected:
        include("fullstack/")
        output.pop(".env.example")
    if project.entities or accounts:
        include("connected/")
        account_routes = {accounts.sign_in, accounts.register} if accounts else set()
        next_path = next(
            (screen.route for screen in blueprint.screens if screen.route not in account_routes), "/"
        )
        output["src/lib/config.ts"] = write_config(
            connected, accounts.sign_in if accounts else None, next_path
        )
    if project.entities:
        include("data/")
        output["src/lib/entities.ts"] = write_entities(project)
    if accounts:
        include("account/")

    used: set[str] = {"account"} if accounts else set()
    imports, entries = [], []
    for number, screen in enumerate(blueprint.screens, start=1):
        name = unique(pascal(screen.name, f"Screen{number}"), used)
        folder = kebab(name)
        output[f"src/features/{folder}/{name}Page.tsx"] = PageWriter(project, screen).write(f"{name}Page")
        imports.append(f'import {{ {name}Page }} from "../features/{folder}/{name}Page";')
        entries.append(f'  {{ path: "{screen.route}", name: {ts_string(screen.name)}, Page: {name}Page }},')
    if accounts and accounts.built_in:
        imports.append('import { AccountPage as BuiltInAccountPage } from "../features/account/AccountPage";')
        entries.append(
            f'  {{ path: "{accounts.built_in}", name: "Your account", Page: BuiltInAccountPage }},'
        )
    output["src/app/screens.ts"] = "\n".join([*imports, "", "export const screens = [", *entries, "];", ""])
    output["src/styles/index.css"] = write_styles(project)
    output["index.html"] = "\n".join(
        [
            "<!doctype html>",
            '<html lang="en">',
            "  <head>",
            '    <meta charset="UTF-8" />',
            '    <meta name="viewport" content="width=device-width, initial-scale=1.0" />',
            f"    <title>{html_text(blueprint.application.name)}</title>",
            "  </head>",
            "  <body>",
            '    <div id="root"></div>',
            '    <script type="module" src="/src/main.tsx"></script>',
            "  </body>",
            "</html>",
            "",
        ]
    )
    output["README.md"] = write_readme(blueprint)
    output["THIRD_PARTY_NOTICES.md"] = write_notices(template["package-lock.json"])
    return dict(sorted(output.items()))
