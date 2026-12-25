using Vilco.Domain.Analysis;
using Vilco.Domain.Requirements;

namespace Vilco.Application.Requirements;

/// <summary>TextLabel is set when choosing the option also needs a short text.</summary>
public sealed record QuestionOption(string Value, string Label, string? TextLabel = null);

public sealed record PlannedQuestion(
    string Key,
    string Subject,
    string Prompt,
    string Reason,
    IReadOnlyList<QuestionOption> Options,
    IReadOnlyList<Guid> SubjectIds);

public sealed record ReviewedScreen(DesignScreen Screen, IReadOnlyList<DesignElement> Elements);

/// <summary>The part of an analysis that the user did not reject.</summary>
public sealed record ReviewedDesign(IReadOnlyList<ReviewedScreen> Screens, IReadOnlyList<ScreenLink> Links);

public static class AnswerValues
{
    public const string NavigatePrefix = "navigate:";
    public const string SubmitForm = "submit_form";
    public const string Search = "search";
    public const string DeleteRecord = "delete_record";
    public const string CreateRecord = "create_record";
    public const string SignIn = "sign_in";
    public const string Register = "register";
    public const string Records = "records";
    public const string None = "none";
    public const string Other = "other";
    public const string Public = "public";
    public const string SignedIn = "signed_in";
    public const string OwnRecords = "own_records";
}

/// <summary>
/// Decides what to ask. It asks only where an answer changes behavior, data, access or money, and asks once
/// about controls that repeat across screens.
/// </summary>
public static class QuestionPlanner
{
    public const string KindKey = "app:kind";
    public const string AccessKey = "app:access";
    public const string PaymentsKey = "app:payments";
    public const string ActionPrefix = "action:";
    public const string FormPrefix = "form:";
    public const string DataPrefix = "data:";

    private const int MaxActionQuestions = 60;

    private static readonly HashSet<string> FieldTypes = ["input", "select", "checkbox", "radio", "toggle"];

    private static readonly string[] PaymentWords = ["pay", "checkout", "card number", "cvv", "billing", "subscribe"];

    public static bool IsField(DesignElement element) => FieldTypes.Contains(element.Type);

    public static string FormKey(DesignScreen screen) => FormPrefix + ScreenKey(screen);

    public static string DataKey(DesignScreen screen) => DataPrefix + ScreenKey(screen);

    public static IReadOnlyList<PlannedQuestion> Plan(ReviewedDesign design)
    {
        List<PlannedQuestion> questions =
        [
            new(
                KindKey,
                "Kind of application",
                "What kind of application is this?",
                "It sets sensible defaults for structure and navigation.",
                [
                    new("web_app", "A web app that people work in"),
                    new("website", "A website that people mostly read"),
                    new("dashboard", "A dashboard with figures and reports"),
                    new("ecommerce", "An online shop"),
                    new("internal_tool", "An internal tool for a team"),
                ],
                []),
            new(
                AccessKey,
                "Access",
                "Who may use it?",
                "A screenshot cannot show who is allowed to see or change data.",
                [
                    new(AnswerValues.Public, "Anyone, without signing in"),
                    new(AnswerValues.SignedIn, "Signed-in people, who share the same data"),
                    new(AnswerValues.OwnRecords, "Signed-in people, who each see only their own data"),
                ],
                []),
        ];

        foreach (var (screen, elements) in design.Screens)
        {
            if (elements.Any(IsField))
            {
                questions.Add(CreateFormQuestion(screen));
            }

            if (elements.Any(element => element.Type is "list" or "table"))
            {
                questions.Add(CreateDataQuestion(screen));
            }
        }

        questions.AddRange(CreateActionQuestions(design));

        var paymentTexts = design.Screens
            .SelectMany(screen => screen.Elements)
            .Where(element => PaymentWords.Any(word =>
                (element.Text ?? element.Name).Contains(word, StringComparison.OrdinalIgnoreCase)));
        if (paymentTexts.Any())
        {
            questions.Add(new PlannedQuestion(
                PaymentsKey,
                "Payments",
                "Your screens mention payments. How should they work?",
                "Handling real money needs a payment provider, which Vilco does not set up.",
                [
                    new(AnswerValues.None, "Show the screens only. No money moves"),
                    new("provider_later", "I will connect a payment provider myself later"),
                ],
                []));
        }

        return questions;
    }

    private static string ScreenKey(DesignScreen screen) => KeyPart(screen.Name);

    /// <summary>Keeps every script, so labels in different languages do not collide.</summary>
    private static string KeyPart(string text)
    {
        var normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        return normalized.Length > 100 ? normalized[..100] : normalized;
    }

    private static PlannedQuestion CreateFormQuestion(DesignScreen screen) => new(
        FormKey(screen),
        $"Information entered on “{screen.Name}”",
        $"What should happen with the information entered on “{screen.Name}”?",
        "The fields are visible, but not what they are for.",
        [
            new(AnswerValues.CreateRecord, "It is saved as a new record", "What is one record called? For example: Customer"),
            new(AnswerValues.SignIn, "It signs the person in"),
            new(AnswerValues.Register, "It creates an account"),
            new(AnswerValues.Search, "It searches or filters what is shown"),
            new(AnswerValues.None, "Nothing is saved"),
        ],
        [screen.Id]);

    private static PlannedQuestion CreateDataQuestion(DesignScreen screen) => new(
        DataKey(screen),
        $"List on “{screen.Name}”",
        $"What does the list or table on “{screen.Name}” show?",
        "It decides whether the application needs to store this data.",
        [
            new(AnswerValues.Records, "Saved records", "What is one record called? For example: Order"),
            new(AnswerValues.None, "Fixed content that does not change"),
        ],
        [screen.Id]);

    private static IEnumerable<PlannedQuestion> CreateActionQuestions(ReviewedDesign design)
    {
        var explained = design.Links
            .Where(link => link.ReviewStatus == ReviewStatus.Accepted)
            .Select(link => link.ElementId)
            .ToHashSet();
        var controls = design.Screens
            .SelectMany(screen => screen.Elements.Select(element => (screen.Screen, Element: element)))
            .Where(row => row.Element.Type is "button" or "link" or "tab" && !explained.Contains(row.Element.Id))
            .GroupBy(row => $"{ActionPrefix}{row.Element.Type}:{KeyPart(row.Element.Text ?? row.Element.Name)}")
            .Take(MaxActionQuestions);
        foreach (var group in controls)
        {
            var (firstScreen, element) = group.First();
            var label = element.Text ?? element.Name;
            label = label.Length > 80 ? label[..80] : label;
            var screenIds = group.Select(row => row.Screen.Id).ToHashSet();
            var hasForm = design.Screens.Any(screen =>
                screenIds.Contains(screen.Screen.Id) && screen.Elements.Any(QuestionPlanner.IsField));
            var place = screenIds.Count == 1 ? $"on “{firstScreen.Name}”" : $"on {screenIds.Count} screens";

            List<QuestionOption> options =
            [
                .. design.Screens
                    .Where(screen => screenIds.Count > 1 || !screenIds.Contains(screen.Screen.Id))
                    .Select(screen => new QuestionOption(
                        AnswerValues.NavigatePrefix + screen.Screen.Id,
                        $"Opens “{screen.Screen.Name}”")),
            ];
            if (hasForm)
            {
                options.Add(new(AnswerValues.SubmitForm, "Sends the information entered on the screen"));
            }

            options.Add(new(AnswerValues.Search, "Searches or filters what is shown"));
            options.Add(new(AnswerValues.DeleteRecord, "Deletes a record", "What is deleted? For example: Customer"));
            options.Add(new(AnswerValues.None, "Nothing. It is only decoration"));
            options.Add(new(AnswerValues.Other, "Something else", "Describe what should happen"));
            yield return new PlannedQuestion(
                group.Key,
                $"“{label}” {place}",
                $"What happens when someone uses “{label}” {place}?",
                "A label does not prove what a control does.",
                options,
                [.. group.Select(row => row.Element.Id)]);
        }
    }
}
