using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Requirements;
using Vilco.Domain.Analysis;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Common;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;

namespace Vilco.UnitTests;

public sealed class BlueprintTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Guid RunId = Guid.NewGuid();
    private static readonly ElementBounds Bounds = new(0.1, 0.1, 0.2, 0.2);

    [Theory]
    [InlineData("Customer order", "CustomerOrder", "customer-order", "customer-orders")]
    [InlineData("OrderLine", "OrderLine", "order-line", "order-lines")]
    [InlineData("Catégorie", "Categorie", "categorie", "categories")]
    [InlineData("Company", "Company", "company", "companies")]
    [InlineData("Address", "Address", "address", "addresses")]
    [InlineData("عميل", "Record", "records", "recordses")]
    [InlineData("'; DROP TABLE Users; --", "DropTableUsers", "drop-table-users", "drop-table-userses")]
    public void Labels_become_safe_identifiers(string label, string pascal, string slug, string plural)
    {
        Assert.Equal(pascal, Naming.Pascal(label, "Record"));
        Assert.Equal(slug, Naming.Slug(label, "records"));
        Assert.Equal(plural, Naming.Plural(Naming.Slug(label, "records")));
    }

    [Fact]
    public void Questions_cover_behavior_and_ask_once_about_repeated_controls()
    {
        var form = Screen("New customer", ("input", "Email"), ("button", "Save"), ("link", "Help"));
        var list = Screen("Customers", ("table", "Customer list"), ("link", "Help"), ("button", "Pay now"));
        var help = form.Elements[2];
        var design = new ReviewedDesign([form, list], []);

        var questions = QuestionPlanner.Plan(design).ToDictionary(question => question.Key);

        Assert.Equal(
            [
                "action:button:pay now", "action:button:save", "action:link:help", "app:access", "app:kind",
                "app:payments", "data:customers", "form:new customer",
            ],
            questions.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(2, questions["action:link:help"].SubjectIds.Count);
        Assert.Contains(questions["action:button:save"].Options, option => option.Value == AnswerValues.SubmitForm);
        Assert.DoesNotContain(questions["action:button:pay now"].Options, option => option.Value == AnswerValues.SubmitForm);

        // An accepted link already answers what the control does.
        var link = ScreenLink.Create(RunId, form.Screen.Id, help.Id, list.Screen.Id, "");
        link.Review(ReviewStatus.Accepted);
        var explained = QuestionPlanner.Plan(design with { Links = [link] });
        Assert.Single(explained.Single(question => question.Key == "action:link:help").SubjectIds);
    }

    [Fact]
    public void Blueprint_contains_only_confirmed_behavior()
    {
        var form = Screen("New customer", ("input", "Email"), ("input", "Password"), ("toggle", "Active"), ("button", "Save"));
        var list = Screen("Customers", ("table", "Customer list"), ("button", "Remove"), ("button", "Export"));
        var document = Assemble([form, list], new()
        {
            ["app:kind"] = ("internal_tool", null),
            ["app:access"] = (AnswerValues.OwnRecords, null),
            ["form:new customer"] = (AnswerValues.CreateRecord, "Customer"),
            ["data:customers"] = (AnswerValues.Records, "customer"),
            ["action:button:save"] = (AnswerValues.SubmitForm, null),
            ["action:button:remove"] = (AnswerValues.DeleteRecord, "Customer"),
        });

        Assert.Equal(
            ["Email>email", "Active>active", "Customer list>"],
            document.Components.Where(item => item.Binding is not null).Select(item => $"{item.Name}>{item.Binding!.Field}"));
        var entity = Assert.Single(document.DataModel.Entities);
        Assert.Equal(["email:email", "active:boolean"], entity.Fields.Select(field => $"{field.Name}:{field.Type}"));
        Assert.Equal(
            ["POST /api/customers owner", "DELETE /api/customers/{id} owner", "GET /api/customers owner"],
            document.Api.Operations.Select(operation => $"{operation.Method} {operation.Path} {operation.Access}"));
        Assert.Equal(
            ["create_record accepted", "delete_record accepted", "unknown pending"],
            document.Interactions.Select(interaction => $"{interaction.ActionType} {interaction.ConfirmationStatus}"));
        Assert.Equal(["/", "/customers"], document.Routes.Select(route => route.Path));
        Assert.Equal(["Identity", "Customer"], document.Architecture.Modules.Select(module => module.Name));

        var issues = BlueprintRules.FindIssues(document);
        var error = Assert.Single(issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Equal("open_question", error.Code);
        Assert.Contains(issues, issue => issue.Message.Contains("password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Sign_in_screens_are_connected_to_accounts()
    {
        var signIn = Screen("Sign in", ("input", "Email address"), ("input", "Password"), ("button", "Continue"));
        var register = Screen("Join", ("input", "Full name"), ("button", "Create"));
        var document = Assemble([signIn, register], new()
        {
            ["app:kind"] = ("web_app", null),
            ["app:access"] = (AnswerValues.SignedIn, null),
            ["form:sign in"] = (AnswerValues.SignIn, null),
            ["form:join"] = (AnswerValues.Register, null),
            ["action:button:continue"] = (AnswerValues.SubmitForm, null),
            ["action:button:create"] = (AnswerValues.SubmitForm, null),
        });

        Assert.Equal(["identity:sign_in", "identity:register"], document.Interactions.Select(item => item.TargetId));
        Assert.Equal(
            ["email", "password", "displayName"],
            document.Components.Where(item => item.Binding is not null).Select(item => item.Binding!.Field));
        Assert.Empty(document.DataModel.Entities);
        var issues = BlueprintRules.FindIssues(document);
        Assert.DoesNotContain(issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Contains("Join", Assert.Single(issues, issue => issue.Code == "account_fields_missing").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Undecided_behavior_is_allowed_but_stays_visible()
    {
        var document = Assemble([Screen("Home", ("button", "Go"))], new()
        {
            ["app:kind"] = ("website", null),
            ["app:access"] = (AnswerValues.Public, null),
            ["action:button:go"] = (null, null),
        });

        var issues = BlueprintRules.FindIssues(document);
        Assert.DoesNotContain(issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Contains(issues, issue => issue.Code == "undecided");
        var interaction = Assert.Single(document.Interactions);
        Assert.Equal(("unknown", "needs_clarification"), (interaction.ActionType, interaction.ConfirmationStatus));
    }

    public static TheoryData<string, Func<BlueprintDocument, BlueprintDocument>> BrokenDocuments => new()
    {
        { "duplicate_id", document => document with { Screens = [.. document.Screens, document.Screens[0]] } },
        { "duplicate_route", document => WithRoutes(document, "/orders", "/Orders") },
        { "invalid_route", document => WithRoutes(document, "/", "javascript:alert(1)") },
        { "invalid_route", document => WithRoutes(document, "/", "/api/customers") },
        { "invalid_route", document => WithRoutes(document, "/", "/../admin") },
        { "missing_route", document => document with { Routes = [document.Routes[0]] } },
        { "unsupported_stack", document => document with { Target = document.Target with { Database = new("oracle") } } },
        { "broken_reference", document => document with { Interactions = [document.Interactions[0] with { TargetId = "gone", ActionType = "navigate" }] } },
        { "missing_operation", document => document with { Api = new([]) } },
        { "invalid_name", document => WithEntity(document, entity => entity with { Name = "Task" }) },
        { "invalid_name", document => WithEntity(document, entity => entity with { Name = "A; DROP" }) },
        { "invalid_name", document => WithField(document, item => item with { Name = "id" }) },
        { "mixed_access", document => document with { Api = new([.. document.Api.Operations, new("extra", document.DataModel.Entities[0].Id, "list", "GET", "/api/customers", "owner")]) } },
        { "invalid_name", document => WithField(document, item => item with { Name = "customer" }) },
        { "invalid_fields", document => WithField(document, item => item with { Type = "blob" }) },
        { "invalid_fields", document => WithEntity(document, entity => entity with { Fields = [] }) },
        { "duplicate_field", document => WithEntity(document, entity => entity with { Fields = [entity.Fields[0], entity.Fields[0]] }) },
        { "invalid_operation", document => document with { Api = new([.. document.Api.Operations.Select(operation => operation with { Method = "GET" })]) } },
        { "invalid_operation", document => document with { Api = new([.. document.Api.Operations.Select(operation => operation with { Access = "everyone" })]) } },
        { "invalid_hierarchy", document => document with { Components = [.. document.Components.Select(component => component with { ParentId = component.Id })] } },
        { "invalid_bounds", document => document with { Components = [.. document.Components.Select(component => component with { Bounds = new(0.9, 0, 0.5, 0.1) })] } },
        { "schema", document => document with { Application = document.Application with { Name = "" } } },
        { "schema", document => document with { Application = document.Application with { Kind = "game" } } },
        { "unsafe_text", document => document with { Application = document.Application with { Description = "a\u0000b" } } },
    };

    [Theory]
    [MemberData(nameof(BrokenDocuments), DisableDiscoveryEnumeration = true)]
    public void Broken_documents_are_reported(string code, Func<BlueprintDocument, BlueprintDocument> change)
    {
        var valid = CreateValidDocument();
        Assert.DoesNotContain(BlueprintRules.FindIssues(valid), issue => issue.Severity == IssueSeverity.Error);
        Assert.Contains(
            BlueprintRules.FindIssues(change(valid)),
            issue => issue.Severity == IssueSeverity.Error && issue.Code == code);
    }

    [Fact]
    public void Backend_scope_needs_data()
    {
        var document = CreateValidDocument();
        var empty = document with
        {
            Target = BlueprintAssembler.CreateTarget("backend"),
            DataModel = new([]),
            Api = new([]),
            Interactions = [],
        };
        Assert.Contains(BlueprintRules.FindIssues(empty), issue => issue.Code == "missing_data");
    }

    [Fact]
    public void Comparison_names_what_changed()
    {
        var before = CreateValidDocument();
        Assert.Empty(BlueprintDiff.Compare(before, before with { Version = 2 }));

        var after = WithField(before, field => field with { Required = true }) with
        {
            Application = before.Application with { Name = "Renamed" },
            Requirements = [],
        };
        var changes = BlueprintDiff.Compare(before, after)
            .Select(change => $"{change.Kind} {change.Section} {string.Join(',', change.Fields)}".Trim())
            .Distinct();
        Assert.Equal(["Changed application name", "Removed requirements", "Changed entities fields"], changes);
    }

    [Fact]
    public void Approved_version_cannot_change()
    {
        var version = BlueprintVersion.CreateDraft(Guid.NewGuid(), Guid.NewGuid(), RunId, 1, "1.0.0", Guid.NewGuid(), Now);
        version.SetContent("key", "hash", Now);
        version.Approve(Guid.NewGuid(), Now);

        Assert.Equal("blueprint_locked", Assert.Throws<DomainRuleException>(() => version.SetContent("k", "h", Now)).Code);
        Assert.Throws<DomainRuleException>(() => version.Approve(Guid.NewGuid(), Now));
        Assert.Throws<DomainRuleException>(() => version.Discard(Now));
    }

    private static BlueprintDocument CreateValidDocument() => Assemble(
        [Screen("New customer", ("input", "Email"), ("button", "Save")), Screen("Done", ("text", "Thanks"))],
        new()
        {
            ["app:kind"] = ("web_app", null),
            ["app:access"] = (AnswerValues.SignedIn, null),
            ["form:new customer"] = (AnswerValues.CreateRecord, "Customer"),
            ["action:button:save"] = (AnswerValues.SubmitForm, null),
        });

    private static BlueprintDocument WithRoutes(BlueprintDocument document, params string[] paths) => document with
    {
        Routes = [.. document.Routes.Select((route, index) => route with { Path = paths[index] })],
        Screens = [.. document.Screens.Select((screen, index) => screen with { Route = paths[index] })],
    };

    private static BlueprintDocument WithEntity(BlueprintDocument document, Func<BlueprintEntity, BlueprintEntity> change) =>
        document with { DataModel = new([.. document.DataModel.Entities.Select(change)]) };

    private static BlueprintDocument WithField(BlueprintDocument document, Func<BlueprintField, BlueprintField> change) =>
        WithEntity(document, entity => entity with { Fields = [.. entity.Fields.Select(change)] });

    private static ReviewedScreen Screen(string name, params (string Type, string Name)[] elements)
    {
        var screen = DesignScreen.Create(RunId, Guid.NewGuid(), 0, name, 1000, 800);
        return new ReviewedScreen(screen, [.. elements.Select((element, index) =>
        {
            var created = DesignElement.FromAnalysis(
                Guid.NewGuid(), screen.Id, null, $"e{index}", index, element.Type, element.Name, element.Name,
                Bounds, EvidenceStatus.Observed, "medium");
            created.Accept();
            return created;
        })]);
    }

    /// <summary>A null answer means undecided. Questions without an entry stay open.</summary>
    private static BlueprintDocument Assemble(
        IReadOnlyList<ReviewedScreen> screens,
        Dictionary<string, (string? Value, string? Text)> answers)
    {
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid(), "Shop", "", GenerationScope.Fullstack, Now);
        var design = new ReviewedDesign(screens, []);
        var requirements = new List<ProjectRequirement>();
        var questions = QuestionPlanner.Plan(design).Select((plan, index) =>
        {
            var question = RequirementQuestion.Create(project.Id, plan.Key);
            question.Describe(
                index, plan.Subject, plan.Prompt, plan.Reason, "[]",
                System.Text.Json.JsonSerializer.Serialize(plan.SubjectIds));
            if (answers.Remove(plan.Key, out var answer))
            {
                if (answer.Value is null)
                {
                    question.LeaveUndecided(Guid.NewGuid(), Now);
                }
                else
                {
                    question.Answer(answer.Value, answer.Text, Guid.NewGuid(), Now);
                }

                var requirement = ProjectRequirement.Create(project.Id, index + 1, question.Id, Now);
                requirement.SetFromAnswer(plan.Subject, RequirementType.Functional, answer.Value is not null, Now);
                requirements.Add(requirement);
            }

            return question;
        }).ToList();
        Assert.Empty(answers);

        var assets = screens.Select(screen => DesignAsset.Create(
            screen.Screen.AssetId, project.Id, "screen.png", "image/png", 10, "hash", "key", 1000, 800, Guid.NewGuid(), Now));
        return BlueprintAssembler.Assemble(new AssemblyInput(
            project,
            Guid.NewGuid(),
            1,
            design,
            [.. assets],
            [DesignToken.Create(RunId, "color", "accent", "#1f4fd8", 1)],
            questions,
            requirements));
    }
}
