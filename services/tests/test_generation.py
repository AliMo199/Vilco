"""The generator must be deterministic, and design text must never become code."""

import json
import re
from typing import Any

import pytest
from fastapi.testclient import TestClient
from sample_blueprint import HOSTILE, create_blueprint

from vilco_services.generation import app as generation_app
from vilco_services.generation.app import generate
from vilco_services.generation.blueprint import Blueprint
from vilco_services.generation.text import html_text, markdown_text, ts_string

PAGE = "src/features/create-your-account/CreateYourAccountPage.tsx"


def build(document: dict[str, Any] | None = None) -> dict[str, str]:
    result = generate(Blueprint.model_validate(document or create_blueprint()))
    return {file.path: file.content for file in result.files}


def test_output_is_deterministic_and_complete() -> None:
    files = build()
    assert files == build()
    assert {
        "package.json", "package-lock.json", "README.md", ".env.example", ".gitignore", "THIRD_PARTY_NOTICES.md",
        "index.html", "src/main.tsx", "src/lib/entities.ts", "src/tests/screens.test.tsx", PAGE,
    } <= files.keys()  # fmt: skip
    assert all(re.fullmatch(r"[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*", path) for path in files)
    assert not any("\r" in content for content in files.values())
    assert "- react 19.3.1: MIT" in files["THIRD_PARTY_NOTICES.md"]


def test_confirmed_behavior_is_built_and_the_rest_says_so() -> None:
    files = build()
    page = files[PAGE]
    assert '<RecordForm entity="Member"' in page
    assert 'name="yourName" type="text" required' in page
    assert '<Button type="submit"' in page
    assert 'notice.show("This is not decided yet.")' in page
    assert page.count("Your name") == 1
    members = files["src/features/members/MembersPage.tsx"]
    assert '<Link to="/"' in members
    assert '<RecordTable entity="Member"' in members
    assert "canDelete: true" in files["src/lib/entities.ts"]
    assert "Undecided: what does Member desk do?" in files["README.md"]


def test_stacked_controls_do_not_share_a_line() -> None:
    lines = [line.strip() for line in build()[PAGE].splitlines()]
    link = next(index for index, line in enumerate(lines) if "Already registered? Sign in" in line)
    assert lines[link - 1].startswith("<div")
    assert "w-full" in next(line for line in lines if line.startswith("<Button"))


def test_removed_operations_are_not_called() -> None:
    document = create_blueprint()
    document["api"]["operations"] = []
    files = build(document)
    assert "<PlainForm" in files[PAGE]
    assert "RecordTable" not in files["src/features/members/MembersPage.tsx"]


def test_projects_without_records_have_no_data_code() -> None:
    document = create_blueprint()
    document["dataModel"]["entities"] = []
    document["api"]["operations"] = []
    files = build(document)
    assert "src/lib/entities.ts" not in files
    assert not any("lib/api" in content for content in files.values())


def test_hostile_text_stays_text() -> None:
    files = build(create_blueprint(HOSTILE, HOSTILE))
    literal = ts_string(HOSTILE)
    assert json.loads(literal) == HOSTILE
    for path, content in files.items():
        if path.endswith((".tsx", ".ts")):
            without_literals = re.sub(r'"(?:[^"\\]|\\.)*"', '""', content)
            assert "onerror" not in without_literals, path
        assert "\u202e" not in content, path
    assert "<img" not in files["index.html"]
    assert "](javascript" not in files["README.md"]
    assert not re.search(r"(?<!\\)<", files["README.md"])


@pytest.mark.parametrize(
    ("value", "expected"),
    [("a\u202eb", '"a\\u202eb"'), ("\u2028", '"\\u2028"'), ("\ud83d\ude00".encode("utf-16", "surrogatepass").decode("utf-16"), '"😀"'), ('"\\', '"\\"\\\\"')],
)  # fmt: skip
def test_typescript_strings(value: str, expected: str) -> None:
    assert ts_string(value) == expected


def test_other_formats_are_escaped() -> None:
    assert html_text('<b> "x"\n&') == "&lt;b&gt; &quot;x&quot; &amp;"
    assert markdown_text("# [a](b)\n<i>") == "\\# \\[a\\]\\(b\\) \\<i\\>"


@pytest.mark.parametrize(
    "change",
    [
        lambda document: document["screens"][0].update(route='/"><script>'),
        lambda document: document["dataModel"]["entities"][0].update(name="A{}"),
        lambda document: document["dataModel"]["entities"][0]["fields"][0].update(name="a;b"),
        lambda document: document["designSystem"]["colors"].update(accent="red;}"),
        lambda document: document["designSystem"]["radii"].update({"radius-1": "1px;}"}),
        lambda document: document["components"][0].update(style={"fill": "url(x)"}),
        lambda document: document["api"]["operations"][0].update(path="/api/${x}"),
        lambda document: document["api"]["operations"][0].update(access="everyone"),
        lambda document: document.update(schemaVersion="9.0.0"),
    ],
)
def test_service_rejects_values_that_are_written_unescaped(
    change: Any, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")
    client = TestClient(generation_app.create())
    headers = {"X-Vilco-Service-Key": "test-key"}
    document = create_blueprint()
    assert client.post("/v1/generate", headers=headers, json={"blueprint": document}).status_code == 200
    assert client.post("/v1/generate", json={"blueprint": document}).status_code == 401
    change(document)
    assert client.post("/v1/generate", headers=headers, json={"blueprint": document}).status_code == 422


def test_names_in_any_script_give_usable_files() -> None:
    document = create_blueprint()
    document["screens"][0]["name"] = "إنشاء حساب"
    document["screens"][1]["name"] = "إنشاء حساب"
    files = build(document)
    assert {"src/features/screen1/Screen1Page.tsx", "src/features/screen2/Screen2Page.tsx"} <= files.keys()


def test_phone_screens_use_css_pixels() -> None:
    document = create_blueprint()
    document["screens"][0]["viewport"] = {"width": 1170, "height": 2532}
    result = generate(Blueprint.model_validate(document))
    assert (result.pages[0].width, result.pages[0].height) == (390, 844)


def test_shifts_change_only_the_space_above_elements() -> None:
    document = Blueprint.model_validate(create_blueprint())
    plain = {file.path: file.content for file in generate(document).files}
    assert plain == {file.path: file.content for file in generate(document, {}).files}
    fields = [
        item
        for item in document.components
        if item.type == "input" and item.id in document.screens[0].components
    ]
    shifted = {file.path: file.content for file in generate(document, {fields[0].id: 40}).files}
    assert {path for path in plain if plain[path] != shifted[path]} == {PAGE}
    spacing = re.compile(r"\b[mp][tb]-\d+ ?")
    assert spacing.sub("", plain[PAGE]) == spacing.sub("", shifted[PAGE])


def test_service_rejects_extreme_shifts(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("VILCO_SERVICE_KEY", "test-key")
    client = TestClient(generation_app.create())
    for shift, status in ((40, 200), (90_000, 422), ("40; color: red", 422)):
        response = client.post(
            "/v1/generate",
            headers={"X-Vilco-Service-Key": "test-key"},
            json={"blueprint": create_blueprint(), "shifts": {"any": shift}},
        )
        assert response.status_code == status
