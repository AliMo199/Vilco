"""Execution service. Run: uvicorn --factory vilco_services.execution.app:create

It needs access to Docker, so run it on a host of its own. Never mount the Docker socket into another service.
"""

import json
import logging
import threading
from typing import Annotated, Literal

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import Field, ValidationError

from ..contracts import Contract
from ..generation.app import GeneratedFile, PageInfo
from ..http import create_app, read_body, required_setting
from .sandbox import SandboxError, run_project

MAX_PARALLEL_RUNS = 2


class RunRequest(Contract):
    adapter_id: Literal["react-tailwind"]
    files: Annotated[list[GeneratedFile], Field(min_length=1, max_length=1000)]
    pages: Annotated[list[PageInfo], Field(max_length=100)]


class Check(Contract):
    name: Annotated[str, Field(pattern=r"^[a-z_]{1,40}$")]
    status: Literal["not_run", "passed", "failed", "warning", "blocked"]
    duration_ms: Annotated[int, Field(ge=0)]
    log: Annotated[str, Field(max_length=40_000)]


class Capture(Contract):
    screen_id: Annotated[str, Field(max_length=100)]
    png: str


class RunResult(Contract):
    checks: Annotated[list[Check], Field(max_length=20)]
    captures: Annotated[list[Capture], Field(max_length=100)]
    failure_code: str | None = None
    failure_message: str | None = None


def create() -> FastAPI:
    logging.basicConfig(level=logging.INFO)
    app = create_app("Vilco execution service", required_setting("VILCO_SERVICE_KEY"))
    slots = threading.BoundedSemaphore(MAX_PARALLEL_RUNS)

    def execute(request: RunRequest) -> RunResult:
        with slots:
            try:
                result = run_project(
                    request.model_dump(mode="json", by_alias=True, include={"files", "pages"})
                )
                return RunResult.model_validate(result)
            except SandboxError as error:
                if error.code in ("sandbox_missing", "sandbox_unavailable"):
                    raise HTTPException(status_code=503, detail=str(error)) from error
                return RunResult(checks=[], captures=[], failure_code=error.code, failure_message=str(error))
            except ValidationError:
                return RunResult(
                    checks=[],
                    captures=[],
                    failure_code="sandbox_output",
                    failure_message="The build result was not valid.",
                )

    @app.post("/v1/runs", dependencies=[app.state.require_key])
    async def run(request: Request) -> RunResult:
        try:
            body = RunRequest.model_validate(json.loads(await read_body(request)))
        except (ValidationError, ValueError) as error:
            raise HTTPException(status_code=422, detail="The request does not match the contract.") from error
        return await run_in_threadpool(execute, body)

    return app
