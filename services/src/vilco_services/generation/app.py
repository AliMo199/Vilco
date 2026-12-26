"""Generation engine. Run: uvicorn --factory vilco_services.generation.app:create"""

import json
from typing import Annotated

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import Field, ValidationError

from ..contracts import Contract
from ..http import create_app, read_body, required_setting
from . import aspnetcore, fullstack, react
from .blueprint import Blueprint
from .layout import pixel_scale

WEB_CHECKS = ["typecheck", "lint", "test", "build", "pages"]
BACKEND_CHECKS = ["backend_build", "migrations", "backend_format", "backend_test"]


class GenerationRequest(Contract):
    blueprint: Blueprint
    # How far elements must move down, in CSS pixels, according to earlier comparisons with the design.
    shifts: Annotated[
        dict[str, Annotated[int, Field(ge=-4000, le=4000)]], Field(max_length=2000, default_factory=dict)
    ]


class GeneratedFile(Contract):
    path: str
    content: str


class PageInfo(Contract):
    """Where the build should take a picture, in CSS pixels."""

    screen_id: str
    name: str
    path: str
    width: int
    height: int


class FlowField(Contract):
    name: str
    type: str


class Flow(Contract):
    """A form that the build fills in with a real browser. The record must arrive in the database."""

    page: str
    entity: str
    fields: list[FlowField]
    list_path: str | None


class AccountInfo(Contract):
    sign_in: str
    register_page: str
    # The built-in page starts with signing in, so registering takes one more click.
    is_built_in_register: bool


class GenerationResult(Contract):
    adapter_id: str
    adapter_version: str
    files: list[GeneratedFile]
    pages: list[PageInfo]
    flows: list[Flow]
    accounts: AccountInfo | None
    # The build must report a pass for every one of these.
    expected_checks: list[str]


def find_flows(document: Blueprint) -> list[Flow]:
    operations = {(item.entity_id, item.action): item for item in document.api.operations}
    entities = {entity.id: entity for entity in document.data_model.entities}
    flows = []
    for screen in document.screens:
        listed = set(screen.components)
        target = next(
            (
                item.target_id or ""
                for item in document.interactions
                if item.source_component_id in listed and item.action_type == "create_record"
            ),
            "",
        )
        bound = {
            item.binding.field
            for item in document.components
            if item.id in listed and item.binding and item.binding.entity_id == target
        }
        entity = entities.get(target)
        if entity is None or (target, "create") not in operations:
            continue
        # A form that leaves out a required field cannot be sent, which the Blueprint already warns about.
        if any(
            field.required and field.name not in bound for field in entity.fields if field.type != "boolean"
        ):
            continue
        listing = operations.get((target, "list"))
        flows.append(
            Flow(
                page=screen.route,
                entity=entity.name,
                fields=[
                    FlowField(name=item.name, type=item.type) for item in entity.fields if item.name in bound
                ],
                list_path=listing.path if listing else None,
            )
        )
    return flows


def generate(document: Blueprint, shifts: dict[str, int] | None = None) -> GenerationResult:
    scope = document.target.scope
    pages = []
    for screen in document.screens if scope != "backend" else []:
        scale = pixel_scale(screen)
        pages.append(
            PageInfo(
                screen_id=screen.id,
                name=screen.name,
                path=screen.route,
                width=round(screen.viewport.width / scale),
                height=round(screen.viewport.height / scale),
            )
        )
    accounts = None
    if scope == "ui":
        adapter, version, output = (
            react.ADAPTER_ID,
            react.ADAPTER_VERSION,
            react.generate(document, shifts=shifts),
        )
        checks = WEB_CHECKS
    else:
        adapter = fullstack.ADAPTER_ID if scope == "fullstack" else fullstack.BACKEND_ADAPTER_ID
        version, output = fullstack.ADAPTER_VERSION, fullstack.generate(document, shifts)
        checks = [*(WEB_CHECKS if scope == "fullstack" else []), *BACKEND_CHECKS, "integration"]
        if scope == "fullstack" and aspnetcore.needs_accounts(document):
            found = react.find_account_pages(document)
            accounts = AccountInfo(
                sign_in=found.sign_in,
                register_page=found.register,
                is_built_in_register=found.register == found.built_in,
            )
    return GenerationResult(
        adapter_id=adapter,
        adapter_version=version,
        files=[GeneratedFile(path=path, content=content) for path, content in output.items()],
        pages=pages,
        flows=find_flows(document) if scope == "fullstack" else [],
        accounts=accounts,
        expected_checks=checks,
    )


def create() -> FastAPI:
    app = create_app("Vilco generation engine", required_setting("VILCO_SERVICE_KEY"))

    @app.post("/v1/generate", dependencies=[app.state.require_key])
    async def generate_project(request: Request) -> GenerationResult:
        try:
            body = GenerationRequest.model_validate(json.loads(await read_body(request)))
        except (ValidationError, ValueError) as error:
            raise HTTPException(
                status_code=422, detail="The Blueprint is not supported by this generator."
            ) from error
        document = body.blueprint
        scope = document.target.scope
        if (scope != "backend" and not document.screens) or (
            scope == "backend" and not document.data_model.entities
        ):
            raise HTTPException(
                status_code=422, detail="The Blueprint has nothing to generate for its scope."
            )
        return await run_in_threadpool(generate, document, body.shifts)

    return app
