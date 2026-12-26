"""A small Blueprint with a sign-up form, a list, navigation and undecided behavior."""

from typing import Any

HOSTILE = "\"}</script><img src=x onerror=alert(1)>${process.env}`'{`\\ \u202e */ [x](javascript:alert(1))"


def component(
    identifier: str, kind: str, name: str, box: tuple[float, float, float, float], **extra: Any
) -> dict[str, Any]:
    x, y, width, height = box
    return {
        "id": identifier,
        "type": kind,
        "name": name,
        "screenId": identifier.split("-")[0],
        "parentId": None,
        "childIds": [],
        "text": name,
        "bounds": {"x": x / 1280, "y": y / 720, "width": width / 1280, "height": height / 720},
        "evidenceStatus": "observed",
        "reviewStatus": "accepted",
        **extra,
    }


def interaction(source: str, action: str, target: str | None = None) -> dict[str, Any]:
    return {
        "id": f"interaction:{source}",
        "sourceComponentId": source,
        "event": "click",
        "actionType": action,
        "targetId": target,
        "requirementId": None,
        "confirmationStatus": "accepted",
    }


def create_blueprint(name: str = "Member desk", label: str = "Your name") -> dict[str, Any]:
    entity = "entity:Member"
    in_card = {"parentId": "a-card"}
    components = [
        component(
            "a-logo", "link", name, (430, 60, 100, 28), style={"textColor": "#1f4fd8", "textHeightPixels": 28}
        ),
        component(
            "a-card",
            "card",
            "Card",
            (431, 111, 418, 510),
            text=None,
            style={"fill": "#ffffff", "border": "#d8dee9", "radiusPixels": 8},
        ),
        component(
            "a-title",
            "heading",
            "Create your account",
            (464, 147, 194, 28),
            style={"textHeightPixels": 28},
            **in_card,
        ),
        component("a-label", "text", label, (464, 194, 76, 20), **in_card),
        component(
            "a-name",
            "input",
            label,
            (464, 218, 352, 42),
            text=None,
            binding={"entityId": entity, "field": "yourName"},
            **in_card,
        ),
        component(
            "a-email",
            "input",
            "Email",
            (464, 300, 352, 42),
            text="you@example.com",
            binding={"entityId": entity, "field": "email"},
            **in_card,
        ),
        component(
            "a-news",
            "checkbox",
            "Send me news",
            (464, 360, 20, 20),
            text=None,
            binding={"entityId": entity, "field": "news"},
            **in_card,
        ),
        component("a-secret", "input", "Password", (464, 400, 352, 42), text=None, **in_card),
        component(
            "a-save",
            "button",
            "Create account",
            (464, 546, 351, 41),
            style={"fill": "#1f4fd8", "textHeightPixels": 20},
            **in_card,
        ),
        component("a-help", "link", "Already registered? Sign in", (429, 640, 172, 21)),
        component("b-bar", "header", "Header", (0, 0, 1280, 64), text=None, style={"fill": "#14213d"}),
        component(
            "b-brand", "text", name, (24, 20, 90, 24), parentId="b-bar", style={"textColor": "#ffffff"}
        ),
        component(
            "b-new", "button", "Add member", (1120, 12, 130, 40), parentId="b-bar", style={"fill": "#ffffff"}
        ),
        component("b-title", "heading", "Members", (24, 100, 200, 44), style={"textHeightPixels": 44}),
        component("b-search", "input", "Search", (24, 160, 300, 40), text="Search members"),
        component("b-one", "card", "Active", (24, 220, 390, 100), text=None),
        component("b-one-text", "text", "12 active", (40, 250, 90, 20), screenId="b", parentId="b-one"),
        component("b-two", "card", "Invited", (440, 220, 390, 100), text=None),
        component("b-two-text", "text", "3 invited", (456, 250, 90, 20), screenId="b", parentId="b-two"),
        component("b-photo", "image", "Team photo", (860, 220, 390, 100), text=None),
        component(
            "b-list",
            "table",
            "Member list",
            (24, 350, 1232, 300),
            text=None,
            binding={"entityId": entity, "field": None},
        ),
    ]
    return {
        "schemaVersion": "1.0.0",
        "blueprintId": "b1",
        "version": 1,
        "application": {
            "name": name,
            "description": "Keeps members in one place.",
            "kind": "internal_tool",
            "locale": None,
        },
        "target": {"scope": "ui", "frontend": None, "backend": None, "database": None},
        "sources": [],
        "designSystem": {
            "colors": {
                "background": "#f6f8fb",
                "text": "#14213d",
                "accent": "#1f4fd8",
                "surface": "#ffffff",
                "border": "#d8dee9",
            },
            "typography": {},
            "radii": {"radius-1": "6px", "radius-2": "8px"},
        },
        "screens": [
            {
                "id": "a",
                "name": "Create your account",
                "route": "/",
                "sourceIds": [],
                "viewport": {"width": 1280, "height": 720},
                "components": [item["id"] for item in components if item["id"][0] == "a"],
            },
            {
                "id": "b",
                "name": "Members",
                "route": "/members",
                "sourceIds": [],
                "viewport": {"width": 1280, "height": 720},
                "components": [item["id"] for item in components if item["id"][0] == "b"],
            },
        ],
        "components": components,
        "routes": [{"path": "/", "screenId": "a"}, {"path": "/members", "screenId": "b"}],
        "interactions": [
            interaction("a-save", "create_record", entity),
            interaction("a-help", "unknown"),
            interaction("b-new", "navigate", "a"),
        ],
        "requirements": [],
        "dataModel": {
            "entities": [
                {
                    "id": entity,
                    "name": "Member",
                    "label": "Member",
                    "fields": [
                        {"name": "yourName", "label": label, "type": "string", "required": True},
                        {"name": "email", "label": "Email", "type": "email", "required": False},
                        {"name": "news", "label": "Send me news", "type": "boolean", "required": False},
                    ],
                }
            ]
        },
        "api": {
            "operations": [
                {
                    "id": f"{entity}:{action}",
                    "entityId": entity,
                    "action": action,
                    "method": method,
                    "path": path,
                    "access": "authenticated",
                }
                for action, method, path in [
                    ("create", "POST", "/api/members"),
                    ("list", "GET", "/api/members"),
                    ("delete", "DELETE", "/api/members/{id}"),
                ]
            ]
        },
        "architecture": {"modules": []},
        "quality": {
            "unresolved": [
                {"kind": "undecided", "subjectId": "q", "note": f"Undecided: what does {name} do?"}
            ]
        },
        "provenance": [],
    }
