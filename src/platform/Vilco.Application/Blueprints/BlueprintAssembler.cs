using System.Text.Json;
using Vilco.Application.Analysis;
using Vilco.Application.Requirements;
using Vilco.Domain.Analysis;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;

namespace Vilco.Application.Blueprints;

public sealed record AssemblyInput(
    Project Project,
    Guid BlueprintId,
    int Version,
    ReviewedDesign Design,
    IReadOnlyList<DesignAsset> Assets,
    IReadOnlyList<DesignToken> Tokens,
    IReadOnlyList<RequirementQuestion> Questions,
    IReadOnlyList<ProjectRequirement> Requirements);

/// <summary>
/// Builds a Blueprint from reviewed facts only. Behavior comes from accepted links and answers. Anything else
/// is listed as unresolved instead of being guessed.
/// </summary>
public sealed class BlueprintAssembler
{
    private readonly AssemblyInput _input;
    private readonly Dictionary<string, RequirementQuestion> _questions;
    private readonly Dictionary<Guid, ProjectRequirement> _requirementsByQuestion;
    private readonly Dictionary<string, EntityBuilder> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, BlueprintBinding> _bindings = [];
    private readonly List<BlueprintUnresolved> _unresolved = [];
    private readonly List<BlueprintProvenance> _provenance = [];

    private BlueprintAssembler(AssemblyInput input)
    {
        _input = input;
        _questions = input.Questions.ToDictionary(question => question.Key, StringComparer.Ordinal);
        _requirementsByQuestion = input.Requirements
            .Where(requirement => requirement.QuestionId is not null)
            .ToDictionary(requirement => requirement.QuestionId!.Value);
    }

    public static BlueprintDocument Assemble(AssemblyInput input) => new BlueprintAssembler(input).Build();

    public static BlueprintTarget CreateTarget(string scope) => new(
        scope,
        scope == "backend" ? null : new BlueprintFrontend("react", "typescript", "tailwind"),
        scope == "ui" ? null : new BlueprintBackend("aspnet-core", "csharp", "11"),
        scope == "ui" ? null : new BlueprintDatabase("sqlserver"));

    private BlueprintDocument Build()
    {
        var routes = BuildRoutes();
        CollectEntities();
        var components = BuildComponents();
        var interactions = BuildInteractions();
        foreach (var question in _input.Questions.Where(question => question.Status != QuestionStatus.Answered))
        {
            var kind = question.Status == QuestionStatus.Open ? "open_question" : "undecided";
            _unresolved.Add(new(kind, question.Id.ToString(), question.Prompt));
        }

        var requirements = _input.Requirements
            .Where(requirement => requirement.ReviewStatus != ReviewStatus.Rejected)
            .Select(requirement => new BlueprintRequirement(
                requirement.Id.ToString(),
                requirement.Key,
                requirement.Title,
                requirement.Description,
                BlueprintJson.Name(requirement.Type),
                BlueprintJson.Name(requirement.Priority),
                BlueprintJson.Name(requirement.EvidenceStatus),
                BlueprintJson.Name(requirement.ReviewStatus)))
            .ToList();
        _provenance.AddRange(requirements.Select(requirement => new BlueprintProvenance(
            $"requirement:{requirement.Id}",
            "requirement",
            requirement.Id,
            requirement.EvidenceStatus == "manually_edited" ? "manual_edit" : "user_answer",
            null,
            null)));

        var paths = routes.ToDictionary(route => route.ScreenId, route => route.Path, StringComparer.Ordinal);
        var tokens = _input.Tokens.Where(token => token.ReviewStatus != ReviewStatus.Rejected).ToLookup(token => token.Category);
        var entities = _entities.Values.Select(entity => entity.Build()).ToList();
        return new BlueprintDocument(
            BlueprintJson.SchemaVersion,
            _input.BlueprintId.ToString(),
            _input.Version,
            new BlueprintApplication(
                _input.Project.Name,
                _input.Project.Description,
                AnswerTo(QuestionPlanner.KindKey) ?? "unknown",
                null),
            CreateTarget(BlueprintJson.Name(_input.Project.GenerationScope)),
            [.. _input.Assets.Select(asset => new BlueprintSource(
                asset.Id.ToString(),
                "image",
                asset.OriginalFileName,
                asset.Width,
                asset.Height))],
            new BlueprintDesignSystem(Values(tokens["color"]), Values(tokens["typography"]), Values(tokens["radius"])),
            [.. _input.Design.Screens.Select(row => new BlueprintScreen(
                row.Screen.Id.ToString(),
                row.Screen.Name,
                paths[row.Screen.Id.ToString()],
                [row.Screen.AssetId.ToString()],
                new BlueprintViewport(row.Screen.Width, row.Screen.Height),
                [.. row.Elements.Select(element => element.Id.ToString())]))],
            components,
            routes,
            interactions,
            requirements,
            new BlueprintDataModel(entities),
            new BlueprintApi(BuildOperations(entities)),
            new BlueprintArchitecture(BuildModules(entities)),
            new BlueprintQuality(_unresolved),
            _provenance);

        static Dictionary<string, string> Values(IEnumerable<DesignToken> tokens) =>
            tokens.ToDictionary(token => token.Name, token => token.Value, StringComparer.Ordinal);
    }

    /// <summary>The first screen becomes the start page. The user can change every path.</summary>
    private List<BlueprintRoute> BuildRoutes()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        return [.. _input.Design.Screens.Select((row, index) => new BlueprintRoute(
            index == 0 ? "/" : "/" + Naming.Unique(Naming.Slug(row.Screen.Name, $"screen-{index + 1}"), used, "-"),
            row.Screen.Id.ToString()))];
    }

    private List<BlueprintComponent> BuildComponents()
    {
        var components = new List<BlueprintComponent>();
        foreach (var (screen, elements) in _input.Design.Screens)
        {
            // Children of a rejected element have no parent here, because rejected elements were not loaded.
            var known = elements.Select(element => element.Id).ToHashSet();
            var children = elements
                .Where(element => element.ParentId is { } parent && known.Contains(parent))
                .ToLookup(element => element.ParentId!.Value, element => element.Id.ToString());
            foreach (var element in elements)
            {
                components.Add(new BlueprintComponent(
                    element.Id.ToString(),
                    element.Type,
                    element.Name,
                    screen.Id.ToString(),
                    element.ParentId is { } parent && known.Contains(parent) ? parent.ToString() : null,
                    [.. children[element.Id]],
                    element.Text,
                    new BoundsData(element.X, element.Y, element.Width, element.Height),
                    BlueprintJson.Name(element.EvidenceStatus),
                    BlueprintJson.Name(element.ReviewStatus),
                    element.StyleJson is null
                        ? null
                        : JsonSerializer.Deserialize<ElementStyle>(element.StyleJson, AnalysisJson.Options),
                    _bindings.GetValueOrDefault(element.Id)));
                _provenance.Add(new BlueprintProvenance(
                    $"component:{element.Id}",
                    "component",
                    element.Id.ToString(),
                    element.IsEdited ? "manual_edit"
                        : element.OriginEvidence == EvidenceStatus.Observed ? "source_region"
                        : "model_inference",
                    screen.AssetId.ToString(),
                    null));
            }

            var pending = elements.Count(element => element.ReviewStatus == ReviewStatus.Pending);
            if (pending > 0)
            {
                _unresolved.Add(new("unreviewed", screen.Id.ToString(), $"{pending} elements on “{screen.Name}” were not reviewed."));
            }
        }

        return components;
    }

    private void CollectEntities()
    {
        foreach (var (screen, elements) in _input.Design.Screens)
        {
            if (Answered(QuestionPlanner.FormKey(screen)) is { AnswerValue: AnswerValues.CreateRecord } form)
            {
                var entity = GetEntity(form.AnswerText!, "create");
                foreach (var element in elements.Where(QuestionPlanner.IsField))
                {
                    if (entity.AddField(element) is { } field)
                    {
                        _bindings[element.Id] = new BlueprintBinding(entity.Id, field);
                    }
                    else
                    {
                        _unresolved.Add(new(
                            "unsupported",
                            element.Id.ToString(),
                            $"The password field on “{screen.Name}” is not stored with the record."));
                    }
                }
            }

            if (Answered(QuestionPlanner.FormKey(screen)) is { AnswerValue: AnswerValues.SignIn or AnswerValues.Register })
            {
                BindAccountFields(elements);
            }

            if (Answered(QuestionPlanner.DataKey(screen)) is { AnswerValue: AnswerValues.Records } list)
            {
                var entity = GetEntity(list.AnswerText!, "list");
                foreach (var element in elements.Where(element => element.Type is "list" or "table"))
                {
                    _bindings[element.Id] = new BlueprintBinding(entity.Id, null);
                }
            }
        }

        foreach (var question in _input.Questions.Where(question => question.AnswerValue == AnswerValues.DeleteRecord))
        {
            GetEntity(question.AnswerText!, "delete");
        }
    }

    /// <summary>Finds the email, password and name fields. A second password field is only a repetition.</summary>
    private void BindAccountFields(IReadOnlyList<DesignElement> elements)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in elements.Where(element => element.Type == "input"))
        {
            var words = Naming.Slug(element.Name, string.Empty).Split('-');
            var field = words.Contains("password") ? "password"
                : words.Contains("email") || words.Contains("mail") ? "email"
                : words.Contains("name") ? "displayName"
                : null;
            if (field is not null && used.Add(field))
            {
                _bindings[element.Id] = new BlueprintBinding(BlueprintBinding.Identity, field);
            }
        }
    }

    private List<BlueprintInteraction> BuildInteractions()
    {
        var interactions = new List<BlueprintInteraction>();
        foreach (var link in _input.Design.Links.Where(link => link.ReviewStatus == ReviewStatus.Accepted))
        {
            interactions.Add(Create(link.ElementId, "navigate", link.ToScreenId.ToString(), null, "accepted"));
        }

        var screenOf = _input.Design.Screens
            .SelectMany(row => row.Elements.Select(element => (element.Id, row.Screen)))
            .ToDictionary(row => row.Id, row => row.Screen);
        foreach (var question in _input.Questions)
        {
            if (!question.Key.StartsWith(QuestionPlanner.ActionPrefix, StringComparison.Ordinal)
                || question.AnswerValue == AnswerValues.None)
            {
                continue;
            }

            var requirementId = _requirementsByQuestion.GetValueOrDefault(question.Id)?.Id.ToString();
            var subjects = JsonSerializer.Deserialize<IReadOnlyList<Guid>>(question.SubjectIdsJson, JsonSerializerOptions.Web)!;
            foreach (var elementId in subjects.Where(screenOf.ContainsKey))
            {
                var (action, target) = Resolve(question, screenOf[elementId]);
                var status = question.Status switch
                {
                    QuestionStatus.Open => "pending",
                    QuestionStatus.Undecided => "needs_clarification",
                    _ => "accepted",
                };
                interactions.Add(Create(elementId, action, target, requirementId, status));
            }

            if (question.AnswerValue == AnswerValues.Other)
            {
                _unresolved.Add(new(
                    "unsupported",
                    question.Id.ToString(),
                    $"{question.Subject}: “{question.AnswerText}” needs to be built by hand."));
            }
        }

        return interactions;

        static BlueprintInteraction Create(
            Guid elementId,
            string action,
            string? target,
            string? requirementId,
            string status) =>
            new($"interaction:{elementId}", elementId.ToString(), "click", action, target, requirementId, status);
    }

    private (string Action, string? Target) Resolve(RequirementQuestion question, DesignScreen screen)
    {
        switch (question.AnswerValue)
        {
            case { } value when value.StartsWith(AnswerValues.NavigatePrefix, StringComparison.Ordinal):
                return ("navigate", value[AnswerValues.NavigatePrefix.Length..]);
            case AnswerValues.Search:
                return ("search", null);
            case AnswerValues.DeleteRecord:
                return ("delete_record", GetEntity(question.AnswerText!, "delete").Id);
            case AnswerValues.SubmitForm:
                return Answered(QuestionPlanner.FormKey(screen)) switch
                {
                    { AnswerValue: AnswerValues.CreateRecord } form =>
                        ("create_record", GetEntity(form.AnswerText!, "create").Id),
                    { AnswerValue: AnswerValues.Search } => ("search", null),
                    { AnswerValue: AnswerValues.SignIn } => ("submit_form", BlueprintBinding.SignInTarget),
                    { AnswerValue: AnswerValues.Register } => ("submit_form", BlueprintBinding.RegisterTarget),
                    _ => ("submit_form", null),
                };
            default:
                return ("unknown", null);
        }
    }

    private List<BlueprintOperation> BuildOperations(IReadOnlyList<BlueprintEntity> entities)
    {
        var access = AnswerTo(QuestionPlanner.AccessKey) switch
        {
            AnswerValues.Public => "anonymous",
            AnswerValues.OwnRecords => "owner",

            // Without an answer, the safer choice is to require signing in.
            _ => "authenticated",
        };
        var operations = new List<BlueprintOperation>();
        foreach (var entity in entities)
        {
            var path = "/api/" + Naming.Plural(Naming.Slug(entity.Name, "records"));
            foreach (var action in _entities[entity.Name].Actions.Order(StringComparer.Ordinal))
            {
                var (method, suffix) = BlueprintRules.Actions[action];
                operations.Add(new BlueprintOperation($"{entity.Id}:{action}", entity.Id, action, method, path + suffix, access));
            }
        }

        return operations;
    }

    private List<BlueprintModule> BuildModules(IReadOnlyList<BlueprintEntity> entities)
    {
        var modules = entities
            .Select(entity => new BlueprintModule(entity.Name, $"Stores and serves {entity.Label} records."))
            .ToList();
        var signsIn = _input.Questions.Any(question =>
            question.AnswerValue is AnswerValues.SignIn or AnswerValues.Register or AnswerValues.SignedIn or AnswerValues.OwnRecords);
        if (signsIn)
        {
            modules.Insert(0, new BlueprintModule("Identity", "Accounts and signing in."));
        }

        return modules;
    }

    private EntityBuilder GetEntity(string label, string action)
    {
        var name = Naming.Pascal(label, "Item");
        if (!_entities.TryGetValue(name, out var entity))
        {
            entity = new EntityBuilder(name, label);
            _entities.Add(name, entity);
        }

        entity.Actions.Add(action);
        return entity;
    }

    private RequirementQuestion? Answered(string key) =>
        _questions.GetValueOrDefault(key) is { Status: QuestionStatus.Answered } question ? question : null;

    private string? AnswerTo(string key) => Answered(key)?.AnswerValue;

    private sealed class EntityBuilder(string name, string label)
    {
        private readonly Dictionary<string, BlueprintField> _fields = new(StringComparer.Ordinal);

        public string Id { get; } = $"entity:{name}";

        public HashSet<string> Actions { get; } = [];

        /// <summary>Returns the field's name, or null for fields that must not be stored as plain data.</summary>
        public string? AddField(DesignElement element)
        {
            var type = GuessType(element);
            if (type is null)
            {
                return null;
            }

            var fieldName = Naming.Camel(element.Name, $"field{_fields.Count + 1}");
            if (BlueprintRules.ReservedFields.Contains(fieldName))
            {
                fieldName += "Value";
            }

            _fields.TryAdd(fieldName, new BlueprintField(fieldName, element.Name, type, Required: false));
            return fieldName;
        }

        // An entity without known fields still needs one to be usable. The user reviews it in the draft.
        public BlueprintEntity Build() => new(
            Id,
            name,
            label,
            _fields.Count > 0 ? [.. _fields.Values] : [new BlueprintField("title", "Title", "string", Required: true)]);

        private static string? GuessType(DesignElement element)
        {
            if (element.Type is "checkbox" or "toggle")
            {
                return "boolean";
            }

            var words = Naming.Slug(element.Name, string.Empty).Split('-');
            return Has("password", "passcode", "pin", "cvv", "cvc") ? null
                : Has("email", "mail") ? "email"
                : Has("date", "birthday", "deadline") ? "date"
                : Has("price", "amount", "total", "cost") ? "decimal"
                : Has("quantity", "count", "age") ? "integer"
                : Has("description", "notes", "message", "comment", "bio") ? "text"
                : Has("website", "url") ? "url"
                : "string";

            bool Has(params string[] candidates) => words.Any(candidates.Contains);
        }
    }
}
