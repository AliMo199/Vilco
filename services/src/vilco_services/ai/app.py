"""AI orchestrator. Run: uvicorn --factory vilco_services.ai.app:create"""

import json

from fastapi import FastAPI, HTTPException, Request
from fastapi.concurrency import run_in_threadpool
from pydantic import ValidationError

from ..contracts import ProviderInfo, ProviderStatus, ScreenAnalysisRequest, ScreenAnalysisResponse
from ..http import create_app, read_body, required_setting
from .analysis import ScreenAnalyst
from .providers import from_environment


def create() -> FastAPI:
    app = create_app("Vilco AI orchestrator", required_setting("VILCO_SERVICE_KEY"))
    protected = [app.state.require_key]
    configured = from_environment()

    @app.get("/v1/provider", dependencies=protected)
    def provider_status() -> ProviderStatus:
        if configured is None:
            return ProviderStatus(external=None)
        return ProviderStatus(external=ProviderInfo(provider=configured[0].name, model=configured[0].model))

    @app.post("/v1/screen-analysis", dependencies=protected)
    async def analyze_screen(request: Request) -> ScreenAnalysisResponse:
        if configured is None:
            raise HTTPException(status_code=409, detail="No external AI provider is configured.")
        try:
            body = ScreenAnalysisRequest.model_validate(json.loads(await read_body(request)))
        except (ValidationError, ValueError) as error:
            raise HTTPException(status_code=422, detail="The request does not match the contract.") from error
        return await run_in_threadpool(ScreenAnalyst(*configured).analyze, body.image_png, body.observations)

    return app
