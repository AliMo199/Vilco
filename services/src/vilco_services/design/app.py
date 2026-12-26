"""Design processor. Run: uvicorn --factory vilco_services.design.app:create"""

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import ValidationError

from ..contracts import (
    Comparison,
    ComparisonRequest,
    CrossScreenAnalysis,
    CrossScreenRequest,
    NormalizedImage,
    Observation,
)
from ..http import create_app, read_body, required_setting
from .compare import compare_page
from .cross_screen import compare
from .imaging import UndecodableImageError, decode, normalize
from .observe import TextReader, observe
from .structure import analyze_locally


def create() -> FastAPI:
    app = create_app("Vilco design processor", required_setting("VILCO_SERVICE_KEY"))
    protected = [app.state.require_key]
    reader = TextReader()

    @app.post("/v1/normalize", dependencies=protected)
    async def normalize_image(request: Request) -> NormalizedImage:
        content = await read_body(request)
        try:
            return await run_in_threadpool(normalize, content)
        except UndecodableImageError as error:
            raise HTTPException(status_code=422, detail=str(error)) from error

    def observe_content(content: bytes) -> Observation:
        observations = observe(decode(content), reader)
        return Observation(observations=observations, local_analysis=analyze_locally(observations))

    @app.post("/v1/observe", dependencies=protected)
    async def observe_image(request: Request) -> Observation:
        content = await read_body(request)
        try:
            return await run_in_threadpool(observe_content, content)
        except UndecodableImageError as error:
            raise HTTPException(status_code=422, detail=str(error)) from error

    @app.post("/v1/cross-screen", dependencies=protected)
    def cross_screen(request: CrossScreenRequest) -> CrossScreenAnalysis:
        return compare(request.screens)

    @app.post("/v1/compare", dependencies=protected)
    async def compare_with_design(request: Request) -> Comparison:
        try:
            body = ComparisonRequest.model_validate_json(await read_body(request))
            return await run_in_threadpool(compare_page, body, reader)
        except (ValidationError, UndecodableImageError) as error:
            raise HTTPException(status_code=422, detail="The pictures cannot be compared.") from error

    return app
