"""AI orchestrator. Run: uvicorn --factory vilco_services.ai.app:create"""

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import ValidationError

from ..contracts import (
    AiConnection,
    ConnectionTest,
    Contract,
    ModelList,
    ScreenAnalysisRequest,
    ScreenAnalysisResponse,
)
from ..http import create_app, read_body, required_setting
from .analysis import ScreenAnalyst
from .code_change import CodeChangeRequest, CodeChangeResponse, CodeEditor
from .connection import list_models, open_connection, try_connection
from .providers import Price, ProviderError


async def read[T: Contract](request: Request, contract: type[T]) -> T:
    """Answers without details, because the request contains a key."""
    try:
        return contract.model_validate_json(await read_body(request))
    except ValidationError as error:
        raise HTTPException(status_code=422, detail="The request does not match the contract.") from error


def analyze(body: ScreenAnalysisRequest) -> ScreenAnalysisResponse:
    connection = body.connection
    try:
        provider = open_connection(connection)
    except ProviderError:
        return ScreenAnalysisResponse(
            analysis=None, failure_code="ai_rejected", retryable=False, executions=[]
        )
    price = Price(connection.input_price, connection.output_price)
    return ScreenAnalyst(provider, price).analyze(body.image_png, body.observations)


def change_code(body: CodeChangeRequest) -> CodeChangeResponse:
    connection = body.connection
    try:
        provider = open_connection(connection)
    except ProviderError:
        return CodeChangeResponse(
            summary="", changes=[], problem=None, failure_code="ai_rejected", retryable=False, executions=[]
        )
    return CodeEditor(provider, Price(connection.input_price, connection.output_price)).change(body)


def create() -> FastAPI:
    app = create_app("Vilco AI orchestrator", required_setting("VILCO_SERVICE_KEY"))
    protected = [app.state.require_key]

    @app.post("/v1/models", dependencies=protected)
    async def models(request: Request) -> ModelList:
        return await run_in_threadpool(list_models, await read(request, AiConnection))

    @app.post("/v1/connection-test", dependencies=protected)
    async def check_connection(request: Request) -> ConnectionTest:
        return await run_in_threadpool(try_connection, await read(request, AiConnection))

    @app.post("/v1/screen-analysis", dependencies=protected)
    async def analyze_screen(request: Request) -> ScreenAnalysisResponse:
        return await run_in_threadpool(analyze, await read(request, ScreenAnalysisRequest))

    @app.post("/v1/code-change", dependencies=protected)
    async def code_change(request: Request) -> CodeChangeResponse:
        return await run_in_threadpool(change_code, await read(request, CodeChangeRequest))

    return app
