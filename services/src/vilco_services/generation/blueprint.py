"""The parts of the Blueprint that generators read. The API has already validated the whole document."""

from typing import Annotated, Literal

from pydantic import BaseModel, ConfigDict, Field
from pydantic.alias_generators import to_camel

from ..contracts import Bounds, ElementType, HexColor


class Part(BaseModel):
    """Ignores members that generators do not need."""

    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, extra="ignore", frozen=True)


class Application(Part):
    name: str
    description: str
    kind: str


class Target(Part):
    scope: Literal["ui", "backend", "fullstack"]


class DesignSystem(Part):
    colors: dict[str, HexColor]
    radii: dict[str, Annotated[str, Field(pattern=r"^[0-9]{1,3}px$")]]


class Viewport(Part):
    width: Annotated[int, Field(gt=0)]
    height: Annotated[int, Field(gt=0)]


class Screen(Part):
    id: str
    name: str
    route: Annotated[str, Field(pattern=r"^/[a-z0-9/-]*$")]
    viewport: Viewport
    components: list[str]


class Style(Part):
    fill: HexColor | None = None
    border: HexColor | None = None
    radius_pixels: int | None = None
    text_color: HexColor | None = None
    text_height_pixels: int | None = None


class Binding(Part):
    entity_id: str
    field: str | None = None


class Component(Part):
    id: str
    type: ElementType
    name: str
    screen_id: str
    parent_id: str | None
    text: str | None
    bounds: Bounds
    style: Style | None = None
    binding: Binding | None = None


class Interaction(Part):
    source_component_id: str
    action_type: str
    target_id: str | None
    confirmation_status: str


FieldType = Literal["string", "text", "integer", "decimal", "boolean", "date", "datetime", "email", "url"]


class EntityField(Part):
    name: Annotated[str, Field(pattern=r"^[a-z][A-Za-z0-9]{0,59}$")]
    label: str
    type: FieldType
    required: bool


class Entity(Part):
    id: str
    name: Annotated[str, Field(pattern=r"^[A-Z][A-Za-z0-9]{0,59}$")]
    label: str
    fields: list[EntityField]


class DataModel(Part):
    entities: list[Entity]


class Operation(Part):
    entity_id: str
    action: Literal["list", "get", "create", "update", "delete"]
    access: Literal["anonymous", "authenticated", "owner"]
    path: Annotated[str, Field(pattern=r"^/api/[a-z0-9-]+(/\{id\})?$")]


class Api(Part):
    operations: list[Operation]


class Unresolved(Part):
    note: str


class Quality(Part):
    unresolved: list[Unresolved]


class Blueprint(Part):
    schema_version: Literal["1.0.0"]
    version: int
    application: Application
    target: Target
    design_system: DesignSystem
    screens: list[Screen]
    components: list[Component]
    interactions: list[Interaction]
    data_model: DataModel
    api: Api
    quality: Quality
