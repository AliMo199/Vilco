using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Vilco.Application.Generation;

namespace Vilco.Application.Codebases;

/// <summary>What a change to existing code may touch, and what never leaves Vilco.</summary>
public static partial class CodeRules
{
    /// <summary>
    /// Files that decide what is installed, how strict the checks are, or what runs on other machines. The AI service gets
    /// the same list, so that it does not try.
    /// </summary>
    public static IReadOnlyList<string> Protected { get; } =
    [
        "package.json", "package-lock.json", "npm-shrinkwrap.json", "yarn.lock", "pnpm-lock.yaml", "bun.lock", "*.lock",
        "packages.lock.json", "eslint.config.*", ".eslintrc*", "tsconfig*.json", "vitest.config.*", "jest.config.*",
        "playwright.config.*", ".editorconfig", ".npmrc", "nuget.config", ".env*", ".github/*", ".gitlab-ci.yml",
        "azure-pipelines.yml", ".husky/*", ".git*",
    ];

    private static readonly string[] SecretNames =
    [
        ".env", ".env.*", "*.pem", "*.key", "*.pfx", "*.p12", "*.jks", "*.keystore", "*.kdbx", "id_rsa*", "id_ed25519*",
        "secrets.json", "credentials.json", ".npmrc", ".netrc", "*.tfstate", "*.tfvars",
    ];

    private static readonly string[] Examples = [".env.example", ".env.sample", ".env.template"];

    // Built or downloaded. They stay in the archive, but nobody edits them.
    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "dist", "obj", ".next", ".nuxt", ".venv", "__pycache__", "coverage", ".vs", ".idea", "target",
    };

    private static readonly HashSet<string> TestFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "tests", "__tests__", "spec", "specs", "e2e", "cypress", "__snapshots__",
    };

    public static bool IsIgnored(string path) => path.Split('/')[..^1].Any(IgnoredFolders.Contains);

    public static bool HasSecretName(string path)
    {
        var name = Name(path);
        return !Examples.Contains(name, StringComparer.OrdinalIgnoreCase) && Matches(SecretNames, path, name);
    }

    public static bool HasSecret(string path, string content) =>
        GeneratedFileRules.FindSecrets([new GeneratedFile(path, content)]).Count > 0;

    public static bool IsProtected(string path) => Matches(Protected, path, Name(path));

    public static bool IsTest(string path) =>
        path.Split('/')[..^1].Any(TestFolders.Contains) || TestName().IsMatch(Name(path));

    public static bool IsSafePath(string path) =>
        path.Length is > 0 and <= 400
        && !path.StartsWith('/')
        && !path.Any(character => char.IsControl(character) || character is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
        && path.Split('/').All(part => part is not ("" or "." or ".."));

    /// <summary>Finds new lines that switch a check off. People should see them at a glance.</summary>
    public static IReadOnlyList<string> FindSuppressions(IEnumerable<string> addedLines) =>
        [.. addedLines.Select(line => line.Trim()).Where(line => Suppression().IsMatch(line)).Distinct().Take(10)];

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static bool Matches(IEnumerable<string> patterns, string path, string name) => patterns.Any(pattern =>
        FileSystemName.MatchesSimpleExpression(pattern, pattern.Contains('/') ? path : name));

    [GeneratedRegex(@"(\.(test|spec|stories)\.[a-z]+$)|(^test_.+\.py$)|(_test\.[a-z]+$)|(Tests?\.(cs|java|kt)$)|(\.snap$)", RegexOptions.IgnoreCase)]
    private static partial Regex TestName();

    [GeneratedRegex(@"@ts-(ignore|nocheck|expect-error)|eslint-disable|\b(it|test|describe)\.(skip|only)\b|\bxit\(|#\s*(noqa|type:\s*ignore)|#pragma\s+warning\s+disable|\bSuppressMessage\b|\bas any\b|\[Fact\(Skip")]
    private static partial Regex Suppression();
}
