"""Generation engine. Run: uvicorn --factory vilco_services.generation.app:create"""

import json

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import ValidationError

from ..contracts import Contract
from ..http import create_app, read_body, required_setting
from . import react
from .blueprint import Blueprint
from .layout import pixel_scale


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


class GenerationResult(Contract):
    adapter_id: str
    adapter_version: str
    files: list[GeneratedFile]
    pages: list[PageInfo]


def generate(document: Blueprint) -> GenerationResult:
    pages = []
    for screen in document.screens:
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
    return GenerationResult(
        adapter_id=react.ADAPTER_ID,
        adapter_version=react.ADAPTER_VERSION,
        files=[
            GeneratedFile(path=path, content=content) for path, content in react.generate(document).items()
        ],
        pages=pages,
    )


def create() -> FastAPI:
    app = create_app("Vilco generation engine", required_setting("VILCO_SERVICE_KEY"))

    @app.post("/v1/generate", dependencies=[app.state.require_key])
    async def generate_project(request: Request) -> GenerationResult:
        try:
            document = Blueprint.model_validate(json.loads(await read_body(request)))
        except (ValidationError, ValueError) as error:
            raise HTTPException(
                status_code=422, detail="The Blueprint is not supported by this generator."
            ) from error
        if document.target.scope == "backend" or not document.screens:
            raise HTTPException(status_code=422, detail="This generator needs at least one screen.")
        return await run_in_threadpool(generate, document)

    return app
