"""The backend must contain exactly the confirmed operations, with the confirmed access rules."""

import re
from typing import Any

import pytest
from sample_blueprint import HOSTILE, create_blueprint, create_fullstack_blueprint

from vilco_services.generation.app import GenerationResult, generate
from vilco_services.generation.blueprint import Blueprint


def build(document: dict[str, Any]) -> tuple[GenerationResult, dict[str, str]]:
    result = generate(Blueprint.model_validate(document))
    return result, {file.path: file.content for file in result.files}


def test_fullstack_projects_have_both_parts_and_expect_every_check() -> None:
    result, files = build(create_fullstack_blueprint())
    assert result.adapter_id == "react-aspnetcore-sqlserver"
    assert {
        "README.md",
        "compose.yaml",
        ".env.example",
        "web/package-lock.json",
        "backend/App.slnx",
    } <= files.keys()
    assert {"build", "pages", "backend_build", "migrations", "backend_test", "integration"} <= set(
        result.expected_checks
    )
    assert files == build(create_fullstack_blueprint())[1]
    assert all(re.fullmatch(r"[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*", path) for path in files)
    assert "usesDemoData: boolean = false" in files["web/src/lib/config.ts"]


def test_only_confirmed_operations_exist() -> None:
    _, files = build(create_fullstack_blueprint())
    company = files["backend/src/App.Api/Endpoints/CompanyEndpoints.cs"]
    assert "MapPost" in company
    assert "MapDelete" in company
    assert not re.search("MapGet|MapPut", company)
    service = files["backend/src/App.Application/Companies/CompanyService.cs"]
    assert "ListAsync" not in service


@pytest.mark.parametrize(
    ("access", "rule", "is_filtered"),
    [
        ("owner", "RequireAuthorization()", True),
        ("authenticated", "RequireAuthorization()", False),
        ("anonymous", "AllowAnonymous()", False),
    ],
)
def test_access_rules(access: str, rule: str, is_filtered: bool) -> None:
    _, files = build(create_fullstack_blueprint(access))
    endpoints = files["backend/src/App.Api/Endpoints/VersionEndpoints.cs"]
    assert endpoints.count(rule) == 5
    service = files["backend/src/App.Application/Versions/VersionService.cs"]
    # Reading a list and finding a single record are the only ways to reach existing data.
    assert service.count("record.OwnerId == user.Id") == (2 if is_filtered else 0)
    assert len(re.findall(r"await database\.Versions", service)) == 2


def test_accounts_exist_only_when_somebody_signs_in() -> None:
    document = create_fullstack_blueprint("anonymous")
    result, files = build(document)
    assert result.accounts is not None
    assert (result.accounts.sign_in, result.accounts.register_page) == ("/welcome", "/account")
    assert '<AccountForm kind="signIn"' in files["web/src/features/welcome-back/WelcomeBackPage.tsx"]

    document["interactions"] = [
        item for item in document["interactions"] if item["actionType"] != "submit_form"
    ]
    result, files = build(document)
    assert result.accounts is None
    assert not any(re.search("Accounts/|/AccountForm|/AccountPage|/account.ts", path) for path in files)
    assert "Identity" not in files["backend/src/App.Infrastructure/Persistence/AppDbContext.cs"]


def test_flows_describe_forms_that_can_be_sent() -> None:
    document = create_fullstack_blueprint()
    result, _ = build(document)
    assert [(flow.page, flow.entity, flow.list_path) for flow in result.flows] == [
        ("/", "Member", "/api/members"),
        ("/versions/new", "Version", "/api/versions"),
    ]
    document["dataModel"]["entities"][0]["fields"].append(
        {"name": "extra", "label": "Extra", "type": "string", "required": True}
    )
    assert [flow.entity for flow in build(document)[0].flows] == ["Version"]


def test_hostile_text_never_reaches_backend_code() -> None:
    _, files = build(create_fullstack_blueprint(name=HOSTILE))
    for path, content in files.items():
        if path.startswith("backend/"):
            assert "onerror" not in content, path
    assert "](javascript" not in files["README.md"]


def test_no_credentials_are_generated() -> None:
    _, files = build(create_fullstack_blueprint())
    assert files[".env.example"].rstrip().endswith("DATABASE_PASSWORD=")
    settings = [content for path, content in files.items() if "appsettings" in path]
    assert settings
    assert not any(re.search("password|user id", content, re.IGNORECASE) for content in settings)


def test_scopes_choose_their_parts() -> None:
    backend, files = build(create_fullstack_blueprint(scope="backend"))
    assert backend.adapter_id == "aspnetcore-sqlserver"
    assert (backend.pages, backend.flows, backend.accounts) == ([], [], None)
    assert not any(path.startswith("web/") for path in files)
    web, files = build(create_blueprint())
    assert web.adapter_id == "react-tailwind"
    assert not any(path.startswith("backend/") for path in files)
