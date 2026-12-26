using System.Text.Json;

namespace Vilco.Application.Codebases;

public sealed record LanguageCount(string Name, int Files);

/// <summary>What Vilco found in an archive. Directories are those whose checks can run.</summary>
public sealed record CodeOverview(
    int Files,
    int Ignored,
    IReadOnlyList<LanguageCount> Languages,
    IReadOnlyList<string> Withheld,
    IReadOnlyList<string> Directories,
    string? NoChecksReason)
{
    private const int MaxDirectories = 5;

    private static readonly Dictionary<string, string> KnownLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ts"] = "TypeScript",
        [".tsx"] = "TypeScript",
        [".js"] = "JavaScript",
        [".jsx"] = "JavaScript",
        [".mjs"] = "JavaScript",
        [".cjs"] = "JavaScript",
        [".vue"] = "Vue",
        [".svelte"] = "Svelte",
        [".cs"] = "C#",
        [".razor"] = "C#",
        [".fs"] = "F#",
        [".py"] = "Python",
        [".java"] = "Java",
        [".kt"] = "Kotlin",
        [".go"] = "Go",
        [".rs"] = "Rust",
        [".php"] = "PHP",
        [".rb"] = "Ruby",
        [".swift"] = "Swift",
        [".dart"] = "Dart",
        [".c"] = "C",
        [".h"] = "C",
        [".cpp"] = "C++",
        [".sql"] = "SQL",
        [".css"] = "CSS",
        [".scss"] = "CSS",
        [".html"] = "HTML",
    };

    public static CodeOverview Create(CodeArchive archive)
    {
        var texts = archive.Files.Where(file => file.Kind == CodeFileKind.Text).ToList();
        var (directories, reason) = FindChecks(texts);
        return new CodeOverview(
            archive.Files.Count(file => file.Kind != CodeFileKind.Ignored),
            archive.Files.Count(file => file.Kind == CodeFileKind.Ignored),
            [
                .. texts.Select(file => KnownLanguages.GetValueOrDefault(Path.GetExtension(file.Path)))
                    .OfType<string>()
                    .GroupBy(name => name)
                    .Select(group => new LanguageCount(group.Key, group.Count()))
                    .OrderByDescending(language => language.Files)
                    .ThenBy(language => language.Name, StringComparer.Ordinal)
                    .Take(8),
            ],
            [.. archive.Files.Where(file => file.Kind == CodeFileKind.Withheld).Select(file => file.Path).Take(100)],
            directories,
            reason);
    }

    private static (IReadOnlyList<string> Directories, string? Reason) FindChecks(List<CodeFile> texts)
    {
        var paths = texts.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var projects = texts.Where(file => file.Path.Split('/')[^1] == "package.json").ToList();
        if (projects.Count == 0)
        {
            return ([], "Vilco can only run the checks of npm projects so far. Changes work, but nothing tests them.");
        }

        var locked = projects.Select(file => Folder(file.Path))
            .Where(folder => paths.Contains(folder.Length == 0 ? "package-lock.json" : $"{folder}/package-lock.json"))
            .OrderBy(folder => folder.Count(character => character == '/'))
            .ThenBy(folder => folder, StringComparer.Ordinal)
            .Take(MaxDirectories)
            .ToList();
        if (locked.Count == 0)
        {
            return ([], "There is no package-lock.json, so Vilco cannot install the packages to run the checks. Yarn and pnpm are not supported yet.");
        }

        var usable = locked.FindAll(folder => HasScripts(texts, folder));
        return usable.Count > 0
            ? (usable, null)
            : ([], "The project has no scripts named typecheck, lint, test or build.");
    }

    private static bool HasScripts(List<CodeFile> texts, string folder)
    {
        var package = texts.Find(file => file.Path == (folder.Length == 0 ? "package.json" : $"{folder}/package.json"))!;
        try
        {
            using var document = JsonDocument.Parse(package.Text!);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("scripts", out var scripts)
                && scripts.ValueKind == JsonValueKind.Object
                && scripts.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Folder(string path) => path.LastIndexOf('/') is var slash and >= 0 ? path[..slash] : string.Empty;
}
