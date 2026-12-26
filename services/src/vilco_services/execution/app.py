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
from ..generation.app import AccountInfo, Flow, GeneratedFile, PageInfo
from ..http import create_app, read_body, required_setting
from .packages import PackageError, fetch_all, read_lockfile
from .sandbox import CODE, FULLSTACK, PROFILES, SandboxError, find_cpu, run_project

# A complete application needs up to 5 GB of memory, so only one is built at a time.
MAX_WEB_RUNS = 2
MAX_FULLSTACK_RUNS = 1
MAX_CODE_BYTES = 80 * 1024 * 1024


class RunRequest(Contract):
    adapter_id: Literal["react-tailwind", "react-aspnetcore-sqlserver", "aspnetcore-sqlserver"]
    files: Annotated[list[GeneratedFile], Field(min_length=1, max_length=1000)]
    pages: Annotated[list[PageInfo], Field(max_length=100)]
    flows: Annotated[list[Flow], Field(max_length=100, default_factory=list)]
    accounts: AccountInfo | None = None


class Check(Contract):
    name: Annotated[str, Field(pattern=r"^[a-z_]{1,40}$")]
    status: Literal["not_run", "passed", "failed", "warning", "blocked"]
    duration_ms: Annotated[int, Field(ge=0)]
    log: Annotated[str, Field(max_length=40_000)]


class Capture(Contract):
    screen_id: Annotated[str, Field(max_length=100)]
    png: str


class CodeFile(Contract):
    path: Annotated[str, Field(min_length=1, max_length=400)]
    content: str
    is_base64: bool = False


class CodeRequest(Contract):
    files: Annotated[list[CodeFile], Field(min_length=1, max_length=20_000)]
    # Folders with a package.json and a package-lock.json. Empty stands for the top folder.
    directories: Annotated[
        list[Annotated[str, Field(pattern=r"^([A-Za-z0-9._@-]+(/[A-Za-z0-9._@-]+)*)?$", max_length=300)]],
        Field(min_length=1, max_length=5),
    ]


class CodeCheck(Check):
    directory: Annotated[str, Field(max_length=300)]


class CodeResult(Contract):
    checks: Annotated[list[CodeCheck], Field(max_length=40)]
    failure_code: str | None = None
    failure_message: str | None = None


class RunResult(Contract):
    checks: Annotated[list[Check], Field(max_length=20)]
    captures: Annotated[list[Capture], Field(max_length=100)]
    # Files that only exist after a build, such as database migrations.
    artifacts: Annotated[list[GeneratedFile], Field(max_length=20, default_factory=list)]
    failure_code: str | None = None
    failure_message: str | None = None


def create() -> FastAPI:
    logging.basicConfig(level=logging.INFO)
    app = create_app("Vilco execution service", required_setting("VILCO_SERVICE_KEY"))
    web_slots = threading.BoundedSemaphore(MAX_WEB_RUNS)
    fullstack_slots = threading.BoundedSemaphore(MAX_FULLSTACK_RUNS)

    def execute(request: RunRequest) -> RunResult:
        profile = PROFILES[request.adapter_id]
        with fullstack_slots if profile is FULLSTACK else web_slots:
            try:
                body = request.model_dump(mode="json", by_alias=True, exclude={"adapter_id"})
                result = run_project(body, profile=profile)
                return RunResult.model_validate(result)
            except SandboxError as error:
                if error.code in ("sandbox_missing", "sandbox_unavailable"):
                    raise HTTPException(status_code=503, detail=str(error)) from error
                return RunResult(
                    checks=[], captures=[], artifacts=[], failure_code=error.code, failure_message=str(error)
                )
            except ValidationError:
                return RunResult(
                    checks=[],
                    captures=[],
                    artifacts=[],
                    failure_code="sandbox_output",
                    failure_message="The build result was not valid.",
                )

    def check_code(request: CodeRequest) -> CodeResult:
        contents = {file.path: file.content for file in request.files if not file.is_base64}
        with fullstack_slots:
            try:
                locks = [
                    contents.get(f"{directory}/package-lock.json".lstrip("/"), "")
                    for directory in request.directories
                ]
                packages = {
                    package.path: package for lock in locks for package in read_lockfile(lock, find_cpu())
                }
                fetched = fetch_all(list(packages.values()))
                body = request.model_dump(mode="json", by_alias=True)
                body["packages"] = [
                    {"path": package.path, "size": path.stat().st_size} for package, path in fetched
                ]
                result = run_project(body, profile=CODE, attachments=[path for _, path in fetched])
                return CodeResult.model_validate({"checks": result.get("checks")})
            except PackageError as error:
                return CodeResult(checks=[], failure_code="packages", failure_message=str(error))
            except SandboxError as error:
                if error.code in ("sandbox_missing", "sandbox_unavailable"):
                    raise HTTPException(status_code=503, detail=str(error)) from error
                return CodeResult(checks=[], failure_code=error.code, failure_message=str(error))
            except ValidationError:
                return CodeResult(
                    checks=[], failure_code="sandbox_output", failure_message="The result was not valid."
                )

    @app.post("/v1/code-checks", dependencies=[app.state.require_key])
    async def run_code_checks(request: Request) -> CodeResult:
        try:
            body = CodeRequest.model_validate_json(await read_body(request, MAX_CODE_BYTES))
        except ValidationError as error:
            raise HTTPException(status_code=422, detail="The request does not match the contract.") from error
        return await run_in_threadpool(check_code, body)

    @app.post("/v1/runs", dependencies=[app.state.require_key])
    async def run(request: Request) -> RunResult:
        try:
            body = RunRequest.model_validate(json.loads(await read_body(request)))
        except (ValidationError, ValueError) as error:
            raise HTTPException(status_code=422, detail="The request does not match the contract.") from error
        return await run_in_threadpool(execute, body)

    return app
