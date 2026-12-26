using System.Text.Json;
using System.Text.Json.Serialization;
using Vilco.Application.Analysis;

namespace Vilco.Application.Blueprints;

// The typed form of contracts/blueprint/1.0.0/blueprint.schema.json. Names follow the schema.
public sealed record BlueprintDocument(
    string SchemaVersion,
    string BlueprintId,
    int Version,
    BlueprintApplication Application,
    BlueprintTarget Target,
    IReadOnlyList<BlueprintSource> Sources,
    BlueprintDesignSystem DesignSystem,
    IReadOnlyList<BlueprintScreen> Screens,
    IReadOnlyList<BlueprintComponent> Components,
    IReadOnlyList<BlueprintRoute> Routes,
    IReadOnlyList<BlueprintInteraction> Interactions,
    IReadOnlyList<BlueprintRequirement> Requirements,
    BlueprintDataModel DataModel,
    BlueprintApi Api,
    BlueprintArchitecture Architecture,
    BlueprintQuality Quality,
    IReadOnlyList<BlueprintProvenance> Provenance);

public sealed record BlueprintApplication(string Name, string Description, string Kind, string? Locale);

public sealed record BlueprintTarget(
    string Scope,
    BlueprintFrontend? Frontend,
    BlueprintBackend? Backend,
    BlueprintDatabase? Database);

public sealed record BlueprintFrontend(string Framework, string Language, string Styling);

public sealed record BlueprintBackend(string Framework, string Language, string RuntimeVersion);

public sealed record BlueprintDatabase(string Engine);

public sealed record BlueprintSource(string Id, string Kind, string Name, int Width, int Height);

public sealed record BlueprintDesignSystem(
    IReadOnlyDictionary<string, string> Colors,
    IReadOnlyDictionary<string, string> Typography,
    IReadOnlyDictionary<string, string> Radii);

public sealed record BlueprintViewport(int Width, int Height);

public sealed record BlueprintScreen(
    string Id,
    string Name,
    string? Route,
    IReadOnlyList<string> SourceIds,
    BlueprintViewport Viewport,
    IReadOnlyList<string> Components);

public sealed record BlueprintComponent(
    string Id,
    string Type,
    string Name,
    string ScreenId,
    string? ParentId,
    IReadOnlyList<string> ChildIds,
    string? Text,
    BoundsData Bounds,
    string EvidenceStatus,
    string ReviewStatus,
    ElementStyle? Style = null,
    BlueprintBinding? Binding = null);

/// <summary>
/// Connects a field to the record field it fills, or a list to the records it shows. The entity "identity" stands for
/// the account of the person using the application.
/// </summary>
public sealed record BlueprintBinding(string EntityId, string? Field)
{
    public const string Identity = "identity";
    public const string SignInTarget = "identity:sign_in";
    public const string RegisterTarget = "identity:register";

    public static IReadOnlySet<string> IdentityFields { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "email", "password", "displayName" };
}

public sealed record BlueprintRoute(string Path, string ScreenId);

public sealed record BlueprintInteraction(
    string Id,
    string SourceComponentId,
    string Event,
    string ActionType,
    string? TargetId,
    string? RequirementId,
    string ConfirmationStatus);

public sealed record BlueprintRequirement(
    string Id,
    string Key,
    string Title,
    string Description,
    string Type,
    string Priority,
    string EvidenceStatus,
    string ReviewStatus);

public sealed record BlueprintField(string Name, string Label, string Type, bool Required);

public sealed record BlueprintEntity(string Id, string Name, string Label, IReadOnlyList<BlueprintField> Fields);

public sealed record BlueprintDataModel(IReadOnlyList<BlueprintEntity> Entities);

public sealed record BlueprintOperation(string Id, string EntityId, string Action, string Method, string Path, string Access);

public sealed record BlueprintApi(IReadOnlyList<BlueprintOperation> Operations);

public sealed record BlueprintModule(string Name, string Purpose);

public sealed record BlueprintArchitecture(IReadOnlyList<BlueprintModule> Modules);

/// <summary>Kind is open_question, undecided, unreviewed or unsupported.</summary>
public sealed record BlueprintUnresolved(string Kind, string SubjectId, string Note);

public sealed record BlueprintQuality(IReadOnlyList<BlueprintUnresolved> Unresolved);

public sealed record BlueprintProvenance(
    string Id,
    string SubjectType,
    string SubjectId,
    string EvidenceType,
    string? SourceId,
    string? Note);

/// <summary>The parts a user can edit. Everything else comes from the analysis and the answers.</summary>
public sealed record BlueprintEdit(
    BlueprintApplication Application,
    string Scope,
    IReadOnlyList<BlueprintRoute> Routes,
    BlueprintDataModel DataModel,
    BlueprintApi Api);

public static class BlueprintJson
{
    public const string SchemaVersion = "1.0.0";

    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>Schema enums are snake case: ManuallyEdited becomes manually_edited.</summary>
    public static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
