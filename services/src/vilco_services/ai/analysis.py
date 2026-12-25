"""Turns a provider's answer into a validated screen analysis, with bounded retries and one correction."""

import base64
import io
import random
import time
from collections.abc import Callable
from importlib.resources import files
from typing import Annotated, get_args

from PIL import Image
from pydantic import Field, ValidationError

from ..contracts import (
    Bounds,
    Confidence,
    Contract,
    Element,
    ElementType,
    ModelExecution,
    ScreenAnalysis,
    ScreenAnalysisResponse,
    ScreenObservations,
)
from .providers import JsonObject, Price, Prompt, Provider, Reply, parse_json

PROMPT_VERSION = "screen_analysis.v1"
MAX_IMAGE_SIDE = 2800
MAX_TRANSIENT_RETRIES = 2
MAX_RETRY_DELAY_SECONDS = 20.0
INSTRUCTIONS = files(__package__).joinpath("prompts", f"{PROMPT_VERSION}.md").read_text(encoding="utf-8")


class DraftBounds(Contract):
    x: float
    y: float
    width: float
    height: float


class DraftElement(Contract):
    key: Annotated[str, Field(pattern=r"^[A-Za-z0-9_-]{1,80}$")]
    type: ElementType
    name: Annotated[str, Field(min_length=1, max_length=120)]
    text: Annotated[str, Field(max_length=2000)] | None
    bounds: DraftBounds
    parent_key: str | None
    evidence_ids: Annotated[list[str], Field(max_length=100)]
    confidence: Confidence


class DraftScreen(Contract):
    name: Annotated[str, Field(min_length=1, max_length=120)]
    purpose: Annotated[str, Field(max_length=500)]
    elements: Annotated[list[DraftElement], Field(max_length=250)]
    warnings: Annotated[list[str], Field(max_length=30)]


def strict_object(properties: JsonObject) -> JsonObject:
    return {
        "type": "object",
        "properties": properties,
        "required": list(properties),
        "additionalProperties": False,
    }


# Written by hand because providers support only part of JSON Schema. DraftScreen enforces the rest.
STRING: JsonObject = {"type": "string"}
NUMBER: JsonObject = {"type": "number"}
OPTIONAL_STRING: JsonObject = {"anyOf": [{"type": "string"}, {"type": "null"}]}
OUTPUT_SCHEMA = strict_object(
    {
        "name": STRING,
        "purpose": STRING,
        "elements": {
            "type": "array",
            "items": strict_object(
                {
                    "key": STRING,
                    "type": {"type": "string", "enum": list(get_args(ElementType))},
                    "name": STRING,
                    "text": OPTIONAL_STRING,
                    "bounds": strict_object({"x": NUMBER, "y": NUMBER, "width": NUMBER, "height": NUMBER}),
                    "parentKey": OPTIONAL_STRING,
                    "evidenceIds": {"type": "array", "items": STRING},
                    "confidence": {"type": "string", "enum": list(get_args(Confidence))},
                }
            ),
        },
        "warnings": {"type": "array", "items": STRING},
    }
)


def check(draft: DraftScreen, observations: ScreenObservations) -> list[str]:
    """Rules that a JSON schema cannot express."""
    problems = []
    parents = {element.key: element.parent_key for element in draft.elements}
    if len(parents) != len(draft.elements):
        problems.append("Element keys must be unique.")
    evidence = {text.id for text in observations.texts} | {region.id for region in observations.regions}
    for element in draft.elements:
        box = element.bounds
        inside = min(box.x, box.y) >= -0.01 and box.x + box.width <= 1.01 and box.y + box.height <= 1.01
        if not inside or box.width <= 0 or box.height <= 0:
            problems.append(
                f"{element.key}: bounds must be fractions inside the image, with a positive size."
            )
        if element.parent_key is not None and element.parent_key not in parents:
            problems.append(f"{element.key}: parentKey does not exist.")
        if unknown := set(element.evidence_ids) - evidence:
            problems.append(f"{element.key}: unknown evidenceIds {sorted(unknown)[:5]}.")

        visited = {element.key}
        parent = element.parent_key
        while parent is not None and parent in parents:
            if parent in visited:
                problems.append(f"{element.key}: parentKey forms a loop.")
                break
            visited.add(parent)
            parent = parents[parent]
    return problems


def clamp_bounds(box: DraftBounds) -> Bounds:
    left, top = max(0.0, min(box.x, 1.0)), max(0.0, min(box.y, 1.0))
    return Bounds(x=left, y=top, width=min(box.width, 1 - left), height=min(box.height, 1 - top))


def finish(draft: DraftScreen, observations: ScreenObservations) -> ScreenAnalysis:
    """Prefers measured geometry over the model's estimate when an element maps to one shape or text."""
    measured = {text.id: text.bounds for text in observations.texts}
    measured |= {region.id: region.bounds for region in observations.regions}
    elements = []
    for element in draft.elements:
        regions = [identifier for identifier in element.evidence_ids if identifier.startswith("r")]
        single = (
            regions if len(regions) == 1 else element.evidence_ids if len(element.evidence_ids) == 1 else []
        )
        elements.append(
            Element(
                key=element.key,
                type=element.type,
                name=element.name,
                text=element.text,
                bounds=measured[single[0]] if single else clamp_bounds(element.bounds),
                parent_key=element.parent_key,
                evidence_ids=element.evidence_ids,
                evidence_status="observed" if element.evidence_ids else "inferred",
                confidence=element.confidence,
            )
        )
    return ScreenAnalysis(
        name=draft.name,
        purpose=draft.purpose,
        elements=elements,
        warnings=[warning[:500] for warning in draft.warnings],
    )


def shrink(image_png: str) -> str:
    """Large images cost more and are scaled down by providers anyway."""
    with Image.open(io.BytesIO(base64.b64decode(image_png, validate=True)), formats=["PNG"]) as image:
        if max(image.size) <= MAX_IMAGE_SIDE:
            return image_png
        smaller = image.convert("RGB")
        smaller.thumbnail((MAX_IMAGE_SIDE, MAX_IMAGE_SIDE), Image.Resampling.LANCZOS)
    buffer = io.BytesIO()
    smaller.save(buffer, "PNG")
    return base64.b64encode(buffer.getvalue()).decode("ascii")


class ScreenAnalyst:
    def __init__(self, provider: Provider, price: Price, sleep: Callable[[float], None] = time.sleep) -> None:
        self._provider = provider
        self._price = price
        self._sleep = sleep

    def analyze(self, image_png: str, observations: ScreenObservations) -> ScreenAnalysisResponse:
        executions: list[ModelExecution] = []
        measurements = observations.model_dump_json(
            by_alias=True, include={"width", "height", "texts", "regions"}
        )
        request = f"<measurements>\n{measurements}\n</measurements>\nDescribe the screen."
        image = shrink(image_png)
        text = request
        for attempt in range(2):
            reply = self._send_with_retries(Prompt(INSTRUCTIONS, text, image, OUTPUT_SCHEMA), executions)
            if reply.outcome != "succeeded":
                return self._failure(f"ai_{reply.outcome}", reply.outcome == "unavailable", executions)

            problems, analysis = self._validate(reply.text, observations)
            if analysis is not None:
                return ScreenAnalysisResponse(
                    analysis=analysis, failure_code=None, retryable=False, executions=executions
                )

            executions[-1] = executions[-1].model_copy(update={"outcome": "invalid_output"})
            if attempt == 0:
                listed = "\n".join(f"- {problem}" for problem in problems[:20])
                text = f"{request}\nAn earlier answer was rejected. Avoid these problems:\n{listed}"
        return self._failure("ai_invalid_output", False, executions)

    @staticmethod
    def _validate(text: str, observations: ScreenObservations) -> tuple[list[str], ScreenAnalysis | None]:
        value = parse_json(text)
        if value is None:
            return ["The answer was not a JSON object."], None
        try:
            draft = DraftScreen.model_validate(value)
        except ValidationError as error:
            details = error.errors(include_input=False, include_url=False)
            return [f"{'.'.join(map(str, detail['loc']))}: {detail['msg']}" for detail in details], None
        problems = check(draft, observations)
        return problems, None if problems else finish(draft, observations)

    def _send_with_retries(self, prompt: Prompt, executions: list[ModelExecution]) -> Reply:
        for attempt in range(MAX_TRANSIENT_RETRIES + 1):
            reply = self._provider.send(prompt)
            executions.append(
                ModelExecution(
                    provider=self._provider.name,
                    model=self._provider.model,
                    prompt_version=PROMPT_VERSION,
                    outcome=reply.outcome,
                    input_tokens=reply.input_tokens,
                    output_tokens=reply.output_tokens,
                    estimated_cost_usd=self._price.cost(reply.input_tokens, reply.output_tokens),
                    latency_ms=reply.latency_ms,
                    request_id=reply.request_id,
                )
            )
            if reply.outcome != "unavailable" or attempt == MAX_TRANSIENT_RETRIES:
                break
            backoff = 2 ** (attempt + 1) * random.uniform(0.75, 1.25)  # noqa: S311
            self._sleep(min(reply.retry_after_seconds or backoff, MAX_RETRY_DELAY_SECONDS))
        return reply

    @staticmethod
    def _failure(code: str, retryable: bool, executions: list[ModelExecution]) -> ScreenAnalysisResponse:
        return ScreenAnalysisResponse(
            analysis=None, failure_code=code, retryable=retryable, executions=executions
        )
