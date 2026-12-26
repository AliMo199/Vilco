"""HTTP concerns shared by both services."""

import hmac
import os
from typing import Annotated

from fastapi import Depends, FastAPI, Header, HTTPException, Request

MAX_BODY_BYTES = 40 * 1024 * 1024


def required_setting(name: str) -> str:
    value = os.environ.get(name, "")
    if not value:
        raise RuntimeError(f"Environment variable {name} is required.")
    return value


def create_app(title: str, service_key: str) -> FastAPI:
    """Every route except the health check needs the shared service key."""

    def check_key(x_vilco_service_key: Annotated[str, Header()] = "") -> None:
        if not hmac.compare_digest(x_vilco_service_key.encode(), service_key.encode()):
            raise HTTPException(status_code=401, detail="Invalid service key.")

    app = FastAPI(title=title, docs_url=None, redoc_url=None, openapi_url=None)
    app.state.require_key = Depends(check_key)

    @app.get("/health")
    def health() -> dict[str, str]:
        return {"status": "ok"}

    return app


async def read_body(request: Request, limit: int = MAX_BODY_BYTES) -> bytes:
    """Stops reading at the limit instead of trusting Content-Length."""
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > limit:
            raise HTTPException(status_code=413, detail="The request is too large.")
    return bytes(body)
