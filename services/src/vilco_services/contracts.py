"""Versioned contracts shared with the platform API. Keep in step with Vilco.Application.Analysis."""

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field
from pydantic.alias_generators import to_camel

SCHEMA_VERSION = "1.0"

ElementType = Literal[
    "container",
    "header",
    "footer",
    "sidebar",
    "navigation",
    "card",
    "list",
    "list_item",
    "table",
    "form",
    "modal",
    "tab",
    "button",
    "link",
    "input",
    "select",
    "checkbox",
    "radio",
    "toggle",
    "heading",
    "text",
    "image",
    "icon",
    "badge",
    "chart",
    "divider",
    "unknown",
]
Confidence = Literal["low", "medium", "high"]
Unit = Annotated[float, Field(ge=0, le=1)]
HexColor = Annotated[str, Field(pattern=r"^#[0-9a-f]{6}$")]


class Contract(BaseModel):
    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, extra="forbid", frozen=True)


class Bounds(Contract):
    """Fractions of the screen size, so they survive scaling."""

    x: Unit
    y: Unit
    width: Unit
    height: Unit

    def contains(self, other: "Bounds", slack: float = 0.004) -> bool:
        return (
            self.x - slack <= other.x
            and self.y - slack <= other.y
            and self.x + self.width + slack >= other.x + other.width
            and self.y + self.height + slack >= other.y + other.height
        )

    @property
    def area(self) -> float:
        return self.width * self.height


class TextObservation(Contract):
    id: str
    text: str
    score: Unit
    bounds: Bounds
    height_pixels: int
    color: HexColor


class RegionObservation(Contract):
    id: str
    bounds: Bounds
    fill: HexColor
    border: HexColor | None
    radius_pixels: int
    is_picture: bool


class ColorShare(Contract):
    color: HexColor
    share: Unit


class ScreenObservations(Contract):
    schema_version: Literal["1.0"] = "1.0"
    width: int
    height: int
    texts: list[TextObservation]
    regions: list[RegionObservation]
    colors: list[ColorShare]


class Element(Contract):
    key: str
    type: ElementType
    name: str
    text: str | None
    bounds: Bounds
    parent_key: str | None
    evidence_ids: list[str]
    # "observed" means the element rests on measured text or shapes. Its type is still a judgement.
    evidence_status: Literal["observed", "inferred"]
    confidence: Confidence


class ScreenAnalysis(Contract):
    schema_version: Literal["1.0"] = "1.0"
    name: str
    purpose: str
    elements: list[Element]
    warnings: list[str]


class NormalizedImage(Contract):
    width: int
    height: int
    normalized_png: str
    thumbnail_webp: str


class Observation(Contract):
    observations: ScreenObservations
    local_analysis: ScreenAnalysis


class ExpectedElement(Contract):
    id: str
    type: ElementType
    name: str
    text: str | None
    bounds: Bounds


class ComparisonRequest(Contract):
    design_png: str
    page_png: str
    # The width that the page was rendered at. The design is scaled to it.
    page_width: Annotated[int, Field(ge=100, le=4000)]
    elements: Annotated[list[ExpectedElement], Field(max_length=500)]


class Difference(Contract):
    kind: Literal["missing", "position", "size", "typography", "color"]
    severity: Literal["low", "medium", "high"]
    element_id: str
    element_name: str
    message: str


class Measurement(Contract):
    """How far a found element is from its place in the design, in CSS pixels."""

    element_id: str
    offset_x: int
    offset_y: int
    height_ratio: float


class Comparison(Contract):
    # Structural similarity where either picture shows something. Empty background does not count.
    similarity: Unit
    changed_pixels: Unit
    expected_count: int
    found_count: int
    differences: list[Difference]
    measurements: list[Measurement]
    difference_png: str


class CrossScreenInput(Contract):
    screen_id: str
    observations: ScreenObservations
    analysis: ScreenAnalysis


class CrossScreenRequest(Contract):
    screens: Annotated[list[CrossScreenInput], Field(min_length=1, max_length=100)]


class Token(Contract):
    category: Literal["color", "typography", "radius"]
    name: str
    value: str
    usage_count: int


class SharedPattern(Contract):
    type: ElementType
    text: str
    screen_ids: list[str]


class NavigationHypothesis(Contract):
    from_screen_id: str
    element_key: str
    to_screen_id: str
    reason: str


class CrossScreenAnalysis(Contract):
    schema_version: Literal["1.0"] = "1.0"
    tokens: list[Token]
    shared_patterns: list[SharedPattern]
    navigation: list[NavigationHypothesis]


class AiConnection(Contract):
    """Where to send a request. It arrives with every request and is never kept."""

    kind: Literal["anthropic", "openai", "compatible"]
    base_url: Annotated[str, Field(max_length=300)] | None = None
    api_key: Annotated[str | None, Field(max_length=500, repr=False)] = None
    model: Annotated[str, Field(max_length=100)] = ""
    input_price: Annotated[float, Field(ge=0, le=10_000)] = 0
    output_price: Annotated[float, Field(ge=0, le=10_000)] = 0


class ModelList(Contract):
    models: list[str]
    failure_code: str | None


class ConnectionTest(Contract):
    # None when everything works. The codes are explained by the platform.
    failure_code: str | None
    latency_ms: int


class ScreenAnalysisRequest(Contract):
    connection: AiConnection
    image_png: str
    observations: ScreenObservations


class ModelExecution(Contract):
    provider: str
    model: str
    prompt_version: str
    outcome: Literal["succeeded", "invalid_output", "refused", "truncated", "rejected", "unavailable"]
    input_tokens: int
    output_tokens: int
    estimated_cost_usd: float
    latency_ms: int
    request_id: str | None


class ScreenAnalysisResponse(Contract):
    """Executions are returned on failure too, so their cost is always recorded."""

    analysis: ScreenAnalysis | None
    failure_code: str | None
    retryable: bool
    executions: list[ModelExecution]
