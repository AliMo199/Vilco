using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using Vilco.Application.Analysis;

namespace Vilco.Application.Blueprints;

public enum IssueSeverity
{
    Error,
    Warning,
}

public sealed record BlueprintIssue(IssueSeverity Severity, string Code, string SubjectId, string Message);

/// <summary>Errors block approval. Warnings stay visible in the approved version.</summary>
public static partial class BlueprintRules
{
    public static IReadOnlyDictionary<string, (string Method, string Suffix)> Actions { get; } =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["list"] = ("GET", ""),
            ["get"] = ("GET", "/{id}"),
            ["create"] = ("POST", ""),
            ["update"] = ("PUT", "/{id}"),
            ["delete"] = ("DELETE", "/{id}"),
        };

    /// <summary>Generators add these themselves.</summary>
    public static IReadOnlySet<string> ReservedFields { get; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "ownerId", "createdAtUtc", "updatedAtUtc", "rowVersion",

            // Members that every .NET object already has.
            "equals", "getHashCode", "getType", "toString", "finalize", "memberwiseClone", "referenceEquals",
        };

    private static readonly HashSet<string> ReservedEntities =
    [
        "Object", "String", "Task", "Program", "System", "Type", "Action", "Exception", "Guid", "Entity", "Startup", "Identity",

        // Names that the generated projects use themselves.
        "App", "AppUser", "Api", "Application", "Domain", "Infrastructure", "Common", "Accounts", "Account", "Endpoints",
        "Http", "Field", "EntityMap", "EntityName", "EntityInfo", "Record", "Promise", "Array", "Error", "Number", "Boolean",
    ];

    private static readonly HashSet<string> FieldTypes =
        ["string", "text", "integer", "decimal", "boolean", "date", "datetime", "email", "url"];

    private static readonly HashSet<string> ActionTypes =
    [
        "navigate", "open_modal", "close_modal", "submit_form", "toggle", "select", "filter", "search", "sort",
        "create_record", "update_record", "delete_record", "unknown",
    ];

    private static readonly Lazy<JsonSchema> Schema = new(LoadSchema);

    public static IReadOnlyList<BlueprintIssue> FindIssues(BlueprintDocument document)
    {
        var issues = new IssueList();
        CheckSchema(document, issues);
        CheckTarget(document, issues);
        CheckScreens(document, issues);
        CheckInteractions(document, issues);
        CheckData(document, issues);
        CheckEvidence(document, issues);
        return issues.Items;
    }

    private static JsonSchema LoadSchema()
    {
        using var stream = typeof(BlueprintRules).Assembly.GetManifestResourceStream("blueprint.schema.json")!;
        using var reader = new StreamReader(stream);
        return JsonSchema.FromText(reader.ReadToEnd());
    }

    private static void CheckSchema(BlueprintDocument document, IssueList issues)
    {
        var json = JsonSerializer.SerializeToElement(document, BlueprintJson.Options);
        var results = Schema.Value.Evaluate(json, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (results.IsValid)
        {
            return;
        }

        foreach (var detail in (results.Details ?? []).Where(detail => detail.Errors is { Count: > 0 }).Take(20))
        {
            issues.Error("schema", detail.InstanceLocation.ToString(), string.Join(" ", detail.Errors!.Values));
        }

        if (issues.Items.Count == 0)
        {
            issues.Error("schema", string.Empty, "The document does not match the Blueprint schema.");
        }
    }

    private static void CheckTarget(BlueprintDocument document, IssueList issues)
    {
        var scope = document.Target.Scope;
        if (document.Target != BlueprintAssembler.CreateTarget(scope))
        {
            issues.Error("unsupported_stack", "target", "This combination of technologies is not supported.");
        }

        if (scope != "backend" && document.Screens.Count == 0)
        {
            issues.Error("missing_screens", "target", "A user interface needs at least one screen.");
        }

        if (scope == "ui")
        {
            return;
        }

        var hasEntities = document.DataModel.Entities.Count > 0;
        if (scope == "backend" && !hasEntities)
        {
            issues.Error("missing_data", "target", "A backend needs at least one kind of record. Add one under Data.");
        }
        else if (!hasEntities)
        {
            issues.Warning("missing_data", "target", "Nothing is stored yet, so the backend will be almost empty.");
        }
    }

    private static void CheckScreens(BlueprintDocument document, IssueList issues)
    {
        var sources = CheckUnique(document.Sources.Select(source => source.Id), "source", issues);
        var screens = CheckUnique(document.Screens.Select(screen => screen.Id), "screen", issues);
        CheckUnique(document.Components.Select(component => component.Id), "component", issues);
        var components = document.Components.DistinctBy(component => component.Id).ToDictionary(component => component.Id);

        foreach (var screen in document.Screens)
        {
            var isConsistent = screen.SourceIds.All(sources.Contains)
                && screen.Components.All(id => components.GetValueOrDefault(id)?.ScreenId == screen.Id);
            if (!isConsistent)
            {
                issues.Error("broken_reference", screen.Id, $"“{screen.Name}” refers to something that does not exist.");
            }
        }

        foreach (var component in document.Components)
        {
            if (!screens.Contains(component.ScreenId)
                || component.ChildIds.Any(id => components.GetValueOrDefault(id)?.ParentId != component.Id))
            {
                issues.Error("broken_reference", component.Id, $"“{component.Name}” refers to something that does not exist.");
            }

            if (!AnalysisRules.ToBounds(component.Bounds).IsValid)
            {
                issues.Error("invalid_bounds", component.Id, $"“{component.Name}” lies outside its screen.");
            }

            var visited = new HashSet<string>(StringComparer.Ordinal) { component.Id };
            for (var parentId = component.ParentId; parentId is not null; parentId = components[parentId].ParentId)
            {
                if (components.GetValueOrDefault(parentId)?.ScreenId != component.ScreenId || !visited.Add(parentId))
                {
                    issues.Error("invalid_hierarchy", component.Id, $"“{component.Name}” has an invalid parent.");
                    break;
                }
            }
        }

        // Paths that differ only by letter case confuse people and some servers.
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in document.Routes)
        {
            var screen = document.Screens.FirstOrDefault(candidate => candidate.Id == route.ScreenId);
            if (screen is null || screen.Route != route.Path)
            {
                issues.Error("broken_reference", route.ScreenId, $"The address {route.Path} does not match a screen.");
            }

            if (!RoutePattern().IsMatch(route.Path) || route.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase))
            {
                issues.Error("invalid_route", route.ScreenId, $"“{route.Path}” is not a usable address. Try one like /orders.");
            }

            if (!paths.Add(route.Path))
            {
                issues.Error("duplicate_route", route.ScreenId, $"Two screens use the address {route.Path}.");
            }
        }

        foreach (var screen in document.Screens.Where(screen => document.Routes.Count(route => route.ScreenId == screen.Id) != 1))
        {
            issues.Error("missing_route", screen.Id, $"“{screen.Name}” needs exactly one address.");
        }
    }

    private static void CheckInteractions(BlueprintDocument document, IssueList issues)
    {
        CheckUnique(document.Interactions.Select(interaction => interaction.Id), "interaction", issues);
        var components = document.Components.Select(component => component.Id).ToHashSet();
        var screens = document.Screens.Select(screen => screen.Id).ToHashSet();
        var requirements = document.Requirements.Select(requirement => requirement.Id).ToHashSet();
        var operations = document.Api.Operations.Select(operation => (operation.EntityId, operation.Action)).ToHashSet();
        foreach (var interaction in document.Interactions)
        {
            var isKnown = components.Contains(interaction.SourceComponentId)
                && ActionTypes.Contains(interaction.ActionType)
                && (interaction.RequirementId is null || requirements.Contains(interaction.RequirementId));
            var hasTarget = interaction.ActionType != "navigate"
                || (interaction.TargetId is not null && screens.Contains(interaction.TargetId));
            if (!isKnown || !hasTarget)
            {
                issues.Error("broken_reference", interaction.Id, "An interaction refers to something that does not exist.");
            }

            if (document.Target.Scope != "ui"
                && interaction.ActionType is "create_record" or "delete_record"
                && !operations.Contains((interaction.TargetId ?? string.Empty, interaction.ActionType.Split('_')[0])))
            {
                var name = document.Components
                    .FirstOrDefault(component => component.Id == interaction.SourceComponentId)?.Name;
                issues.Error("missing_operation", interaction.Id, $"“{name}” needs an API operation that was removed.");
            }
        }
    }

    private static void CheckData(BlueprintDocument document, IssueList issues)
    {
        var entities = CheckUnique(document.DataModel.Entities.Select(entity => entity.Id), "record", issues);
        CheckUnique(document.DataModel.Entities.Select(entity => entity.Name.ToUpperInvariant()), "record name", issues);
        foreach (var entity in document.DataModel.Entities)
        {
            if (!EntityPattern().IsMatch(entity.Name) || ReservedEntities.Contains(entity.Name))
            {
                issues.Error("invalid_name", entity.Id, $"“{entity.Name}” cannot be used as a record name. Try one like Customer.");
            }

            if (entity.Label.Length is 0 or > 200)
            {
                issues.Error("invalid_label", entity.Id, "Every record needs a label.");
            }

            if (entity.Fields.Count is 0 or > 100)
            {
                issues.Error("invalid_fields", entity.Id, $"{entity.Name} needs between 1 and 100 fields.");
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in entity.Fields)
            {
                var isUsable = FieldPattern().IsMatch(field.Name)
                    && !ReservedFields.Contains(field.Name)
                    && !field.Name.Equals(entity.Name, StringComparison.OrdinalIgnoreCase);
                if (!isUsable)
                {
                    issues.Error("invalid_name", entity.Id, $"“{field.Name}” cannot be used as a field name in {entity.Name}.");
                }

                if (!names.Add(field.Name))
                {
                    issues.Error("duplicate_field", entity.Id, $"{entity.Name} has two fields called {field.Name}.");
                }

                if (!FieldTypes.Contains(field.Type) || field.Label.Length is 0 or > 200)
                {
                    issues.Error("invalid_fields", entity.Id, $"The field {field.Name} needs a label and a supported type.");
                }
            }
        }

        foreach (var entity in document.DataModel.Entities)
        {
            var access = document.Api.Operations
                .Where(operation => operation.EntityId == entity.Id)
                .Select(operation => operation.Access)
                .ToHashSet();
            if (access.Contains("owner") && access.Count > 1)
            {
                issues.Error("mixed_access", entity.Id, $"{entity.Label} is private to its creator, so every action needs that same rule.");
            }
        }

        CheckBindings(document, issues);
        CheckUnique(document.Api.Operations.Select(operation => operation.Id), "operation", issues);
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var operation in document.Api.Operations)
        {
            var isValid = entities.Contains(operation.EntityId)
                && Actions.TryGetValue(operation.Action, out var expected)
                && operation.Method == expected.Method
                && operation.Path.EndsWith(expected.Suffix, StringComparison.Ordinal)
                && ApiPathPattern().IsMatch(operation.Path)
                && operation.Access is "anonymous" or "authenticated" or "owner";
            if (!isValid)
            {
                issues.Error("invalid_operation", operation.Id, $"The operation {operation.Method} {operation.Path} is not valid.");
            }

            if (!endpoints.Add($"{operation.Method} {operation.Path}"))
            {
                issues.Error("duplicate_operation", operation.Id, $"{operation.Method} {operation.Path} exists twice.");
            }

            if (operation is { Access: "anonymous", Action: "create" or "update" or "delete" })
            {
                issues.Warning("open_write", operation.Id, $"Anyone on the internet can use {operation.Method} {operation.Path}.");
            }
        }
    }

    private static void CheckBindings(BlueprintDocument document, IssueList issues)
    {
        var known = document.DataModel.Entities
            .SelectMany(entity => entity.Fields.Select(field => (entity.Id, (string?)field.Name)).Append((entity.Id, null)))
            .Concat(BlueprintBinding.IdentityFields.Select(field => (BlueprintBinding.Identity, (string?)field)))
            .ToHashSet();
        var bound = new HashSet<(string, string?)>();
        foreach (var component in document.Components.Where(component => component.Binding is not null))
        {
            var target = (component.Binding!.EntityId, component.Binding.Field);
            bound.Add(target);
            if (!known.Contains(target))
            {
                issues.Error("broken_reference", component.Id, $"“{component.Name}” is connected to data that does not exist.");
            }
        }

        foreach (var form in document.Interactions.Where(interaction =>
            interaction.TargetId is BlueprintBinding.SignInTarget or BlueprintBinding.RegisterTarget))
        {
            var screenId = document.Components.FirstOrDefault(component => component.Id == form.SourceComponentId)?.ScreenId;
            var fields = document.Components
                .Where(component => component.ScreenId == screenId && component.Binding?.EntityId == BlueprintBinding.Identity)
                .Select(component => component.Binding!.Field)
                .ToHashSet();
            if (!fields.IsSupersetOf(["email", "password"]))
            {
                var name = document.Screens.FirstOrDefault(screen => screen.Id == screenId)?.Name;
                issues.Warning(
                    "account_fields_missing",
                    form.Id,
                    $"“{name}” has no recognizable email and password fields, so a standard account page is added instead.");
            }
        }

        foreach (var entity in document.DataModel.Entities.Where(entity => document.Api.Operations.Any(
            operation => operation.EntityId == entity.Id && operation.Action == "create")))
        {
            foreach (var field in entity.Fields.Where(field => field.Required && !bound.Contains((entity.Id, field.Name))))
            {
                issues.Warning(
                    "required_field_missing",
                    entity.Id,
                    $"{entity.Label} requires “{field.Label}”, but no screen asks for it.");
            }
        }
    }

    private static void CheckEvidence(BlueprintDocument document, IssueList issues)
    {
        CheckUnique(document.Requirements.Select(requirement => requirement.Id), "requirement", issues);
        CheckUnique(document.Provenance.Select(entry => entry.Id), "provenance", issues);
        var sources = document.Sources.Select(source => source.Id).ToHashSet();
        if (document.Provenance.Any(entry => entry.SourceId is not null && !sources.Contains(entry.SourceId)))
        {
            issues.Error("broken_reference", "provenance", "Some evidence refers to a design file that does not exist.");
        }

        foreach (var item in document.Quality.Unresolved)
        {
            if (item.Kind == "open_question")
            {
                issues.Error(item.Kind, item.SubjectId, $"Not answered: {item.Note}");
            }
            else
            {
                issues.Warning(item.Kind, item.SubjectId, item.Kind == "undecided" ? $"Undecided: {item.Note}" : item.Note);
            }
        }

        // Names and labels end up in generated files, so control characters are never acceptable.
        string?[] texts =
        [
            document.Application.Name,
            document.Application.Description,
            .. document.Screens.Select(screen => screen.Name),
            .. document.Components.SelectMany(component => new[] { component.Name, component.Text }),
            .. document.DataModel.Entities.SelectMany(entity => entity.Fields.Select(field => field.Label).Append(entity.Label)),
        ];
        if (texts.Any(text => text is not null && text.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t'))))
        {
            issues.Error("unsafe_text", "application", "Some text contains invisible control characters.");
        }
    }

    private static HashSet<string> CheckUnique(IEnumerable<string> ids, string kind, IssueList issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!seen.Add(id))
            {
                issues.Error("duplicate_id", id, $"Two entries use the same {kind}.");
            }
        }

        return seen;
    }

    [GeneratedRegex(@"^/([a-z0-9]+(-[a-z0-9]+)*(/[a-z0-9]+(-[a-z0-9]+)*){0,4})?$")]
    private static partial Regex RoutePattern();

    [GeneratedRegex(@"^/api/[a-z0-9]+(-[a-z0-9]+)*(/\{id\})?$")]
    private static partial Regex ApiPathPattern();

    [GeneratedRegex("^[A-Z][A-Za-z0-9]{0,59}$")]
    private static partial Regex EntityPattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,59}$")]
    private static partial Regex FieldPattern();

    private sealed class IssueList
    {
        public List<BlueprintIssue> Items { get; } = [];

        public void Error(string code, string subject, string message) =>
            Items.Add(new BlueprintIssue(IssueSeverity.Error, code, subject, message));

        public void Warning(string code, string subject, string message) =>
            Items.Add(new BlueprintIssue(IssueSeverity.Warning, code, subject, message));
    }
}

public enum ChangeKind
{
    Added,
    Removed,
    Changed,
}

public sealed record BlueprintChange(string Section, string Label, ChangeKind Kind, IReadOnlyList<string> Fields);

public static class BlueprintDiff
{
    private static readonly string[] IgnoredSections = ["schemaVersion", "blueprintId", "version", "provenance"];

    /// <summary>Compares entries by their ID, so moving an entry is not a change.</summary>
    public static IReadOnlyList<BlueprintChange> Compare(BlueprintDocument before, BlueprintDocument after)
    {
        var changes = new List<BlueprintChange>();
        var old = JsonSerializer.SerializeToNode(before, BlueprintJson.Options)!.AsObject();
        foreach (var (section, value) in JsonSerializer.SerializeToNode(after, BlueprintJson.Options)!.AsObject())
        {
            if (!IgnoredSections.Contains(section))
            {
                CompareSection(section, old[section], value, changes);
            }
        }

        return changes;
    }

    private static void CompareSection(string section, JsonNode? before, JsonNode? after, List<BlueprintChange> changes)
    {
        if (before is JsonArray oldItems && after is JsonArray newItems)
        {
            CompareItems(section, oldItems, newItems, changes);
        }
        else if (section is "dataModel" or "api" or "architecture" or "quality")
        {
            foreach (var (name, value) in after!.AsObject())
            {
                CompareItems(name, before![name]!.AsArray(), value!.AsArray(), changes);
            }
        }
        else if (ChangedFields(before, after) is { Count: > 0 } fields)
        {
            changes.Add(new BlueprintChange(section, section, ChangeKind.Changed, fields));
        }
    }

    private static void CompareItems(string section, JsonArray before, JsonArray after, List<BlueprintChange> changes)
    {
        var old = before.GroupBy(Identity).ToDictionary(group => group.Key, group => group.First());
        foreach (var item in after)
        {
            if (!old.Remove(Identity(item), out var previous))
            {
                changes.Add(new BlueprintChange(section, Label(item), ChangeKind.Added, []));
            }
            else if (ChangedFields(previous, item) is { Count: > 0 } fields)
            {
                changes.Add(new BlueprintChange(section, Label(item), ChangeKind.Changed, fields));
            }
        }

        changes.AddRange(old.Values.Select(item => new BlueprintChange(section, Label(item), ChangeKind.Removed, [])));
    }

    private static List<string> ChangedFields(JsonNode? before, JsonNode? after)
    {
        var old = before as JsonObject ?? [];
        var current = after as JsonObject ?? [];
        return [.. old.Select(entry => entry.Key)
            .Union(current.Select(entry => entry.Key))
            .Where(name => !JsonNode.DeepEquals(old[name], current[name]))];
    }

    private static string Identity(JsonNode? item) =>
        (item!["id"] ?? item["screenId"] ?? item["subjectId"] ?? item["name"])!.ToString();

    private static string Label(JsonNode? item) =>
        (item!["name"] ?? item["title"] ?? item["note"] ?? item["path"] ?? item["actionType"] ?? item["id"])!.ToString();
}
