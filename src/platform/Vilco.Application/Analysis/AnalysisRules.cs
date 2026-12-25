using System.Text.RegularExpressions;
using Vilco.Domain.Analysis;

namespace Vilco.Application.Analysis;

/// <summary>
/// Checks results from the Python services before anything is saved. Their content derives from untrusted
/// images and external models, so a valid shape is not enough.
/// </summary>
public static partial class AnalysisRules
{
    public const string SchemaVersion = "1.0";
    public const int MaxElements = 500;

    public static IReadOnlySet<string> ElementTypes { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "container", "header", "footer", "sidebar", "navigation", "card", "list", "list_item", "table", "form",
        "modal", "tab", "button", "link", "input", "select", "checkbox", "radio", "toggle", "heading", "text",
        "image", "icon", "badge", "chart", "divider", "unknown",
    };

    public static IReadOnlyList<string> FindProblems(ScreenAnalysis analysis)
    {
        var problems = new List<string>();
        Check(analysis.SchemaVersion == SchemaVersion, "unsupported schema version");
        Check(analysis.Name.Length is > 0 and <= DesignScreen.NameMaxLength, "screen name length");
        Check(analysis.Purpose.Length <= DesignScreen.PurposeMaxLength, "purpose length");
        Check(analysis.Elements.Count <= MaxElements, "too many elements");
        Check(analysis.Warnings.Count <= 50 && analysis.Warnings.All(warning => warning.Length <= 500), "warnings");

        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var element in analysis.Elements)
        {
            Check(KeyPattern().IsMatch(element.Key), "element key format");
            Check(parents.TryAdd(element.Key, element.ParentKey), "duplicate element key");
            Check(ElementTypes.Contains(element.Type), "element type");
            Check(element.Name.Length is > 0 and <= DesignElement.NameMaxLength, "element name length");
            Check((element.Text?.Length ?? 0) <= DesignElement.TextMaxLength, "element text length");
            Check(element.Confidence is "low" or "medium" or "high", "confidence");
            Check(element.EvidenceStatus is "observed" or "inferred", "evidence status");
            Check(ToBounds(element.Bounds).IsValid, "element bounds");
        }

        foreach (var key in parents.Keys)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { key };
            for (var parent = parents[key]; parent is not null; parent = parents[parent])
            {
                if (!parents.ContainsKey(parent) || !visited.Add(parent))
                {
                    problems.Add("element hierarchy");
                    break;
                }
            }
        }

        return problems;

        void Check(bool passed, string problem)
        {
            if (!passed)
            {
                problems.Add(problem);
            }
        }
    }

    public static ElementBounds ToBounds(BoundsData data) => new(data.X, data.Y, data.Width, data.Height);

    public static bool IsValidTokenValue(string category, string value) => category switch
    {
        "color" => ColorPattern().IsMatch(value),
        "typography" or "radius" => SizePattern().IsMatch(value),
        _ => false,
    };

    [GeneratedRegex("^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex ColorPattern();

    [GeneratedRegex("^[0-9]{1,3}px( line)?$")]
    private static partial Regex SizePattern();
}
