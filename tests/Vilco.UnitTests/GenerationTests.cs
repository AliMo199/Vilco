using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Vilco.Application.Blueprints;
using Vilco.Application.Generation;
using Vilco.Domain.Generation;

namespace Vilco.UnitTests;

public sealed class GenerationTests
{
    [Theory]
    [InlineData("src/app/App.tsx", true)]
    [InlineData(".env.example", true)]
    [InlineData("../secrets.txt", false)]
    [InlineData("src/../../x", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("C:/x", false)]
    [InlineData("src\\x.ts", false)]
    [InlineData(".git/hooks/pre-commit", false)]
    [InlineData("node_modules/react/index.js", false)]
    [InlineData("src//x.ts", false)]
    [InlineData("", false)]
    public void File_paths_must_stay_inside_the_project(string path, bool allowed) =>
        Assert.Equal(allowed, GeneratedFileRules.AreSafe([new GeneratedFile(path, "x")]));

    [Fact]
    public void Paths_that_collide_on_some_systems_are_refused() =>
        Assert.False(GeneratedFileRules.AreSafe([new("a.ts", ""), new("A.ts", "")]));

    [Theory]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("sk-abcdefghijklmnopqrstuvwxyz0123")]
    public void Credentials_are_found(string secret) =>
        Assert.Equal(["a.ts"], GeneratedFileRules.FindSecrets([new("a.ts", $"const x = \"{secret}\";"), new("b.ts", "ok")]));

    [Fact]
    public void Build_results_can_only_add_migrations_and_the_api_description()
    {
        var backend = CreateProject(new GeneratedFile("backend/App.slnx", "x"));
        const string folder = "backend/src/App.Infrastructure/Migrations/";
        GeneratedFile[] expected =
        [
            new(folder + "20260101000000_Initial.cs", "a"),
            new(folder + "20260101000000_Initial.Designer.cs", "b"),
            new(folder + "AppDbContextModelSnapshot.cs", "c"),
            new("backend/openapi.json", "{}"),
        ];
        Assert.Equal(5, GeneratedFileRules.AddArtifacts(backend, expected)!.Files.Count);
        Assert.Null(GeneratedFileRules.AddArtifacts(backend, expected[..3]));
        Assert.Null(GeneratedFileRules.AddArtifacts(backend, [.. expected, new("backend/App.slnx", "changed")]));
        Assert.Null(GeneratedFileRules.AddArtifacts(backend, [.. expected, new("web/src/main.tsx", "added")]));
        Assert.Null(GeneratedFileRules.AddArtifacts(backend, [.. expected[..3], new(folder + "../../x.cs", "x")]));
        var web = CreateProject(new GeneratedFile("src/main.tsx", "x"));
        Assert.NotNull(GeneratedFileRules.AddArtifacts(web, []));
        Assert.Null(GeneratedFileRules.AddArtifacts(web, expected));
    }

    [Fact]
    public void Packages_come_from_every_lock_file()
    {
        var packages = PackageList.Read(
        [
            new("web/package-lock.json", """
                {"packages":{"":{"version":"0.0.0"},"node_modules/a":{"version":"1.0.0"},
                "node_modules/a/node_modules/@scope/b":{"version":"2.0.0","dev":true}}}
                """),
            new("backend/src/App.Api/packages.lock.json", """
                {"dependencies":{"net11.0":{"Core":{"type":"Direct","resolved":"3.0.0"},"app.domain":{"type":"Project"}}}}
                """),
            new("backend/tests/App.Tests/packages.lock.json", """
                {"dependencies":{"net11.0":{"Core":{"resolved":"3.0.0"},"Testing":{"resolved":"4.0.0"}}}}
                """),
            new("web/package.json", "{}"),
        ]);
        Assert.Equal(
            [
                new("NuGet", "Core", "3.0.0", false),
                new("NuGet", "Testing", "4.0.0", true),
                new("npm", "@scope/b", "2.0.0", true),
                new("npm", "a", "1.0.0", false),
            ],
            packages);
    }

    [Fact]
    public void Repairs_add_up_and_ignore_noise()
    {
        var first = VisualRepair.ProposeShifts(
            new Dictionary<string, int>(),
            [new("title", 0, -36, 1), new("button", 5, 2, 1)])!;
        Assert.Equal((36, 0), (first["title"], first["button"]));
        var second = VisualRepair.ProposeShifts(first, [new("title", 0, 8, 1), new("button", 0, 0, 1)])!;
        Assert.Equal((28, 0), (second["title"], second["button"]));

        // Sideways offsets and a few pixels are not worth another build.
        Assert.Null(VisualRepair.ProposeShifts(first, [new("title", 90, 5, 1)]));
    }

    [Theory]
    [InlineData(0.70, 0.70, CheckStatus.Passed, RepairOutcome.Improved)]
    [InlineData(0.505, 0.505, CheckStatus.Passed, RepairOutcome.NotImproved)]
    [InlineData(0.90, 0.40, CheckStatus.Passed, RepairOutcome.NotImproved)]
    [InlineData(0.90, 0.90, CheckStatus.Warning, RepairOutcome.NotImproved)]
    public void Repairs_only_count_when_nothing_gets_worse(
        double first,
        double second,
        CheckStatus accessibility,
        RepairOutcome expected)
    {
        var before = new Dictionary<int, double> { [0] = 0.5, [1] = 0.5 };
        var after = new Dictionary<int, double> { [0] = first, [1] = second };
        Assert.Equal(
            expected,
            VisualRepair.Judge(before, after, [Check(CheckStatus.Passed)], [Check(accessibility)]));

        static GenerationCheck Check(CheckStatus status) => new()
        {
            GenerationId = Guid.Empty,
            Position = 1,
            Name = "accessibility",
            Status = status,
            DurationMs = 0,
            Log = "",
        };
    }

    private static GeneratedProject CreateProject(params GeneratedFile[] files) =>
        new("adapter", "1.0.0", files, [], [], null, ["build"]);

    [Fact]
    public void Archive_is_repeatable_and_its_manifest_matches_every_file()
    {
        var project = CreateProject(new("README.md", "# Größe\n"), new("src/a.ts", "x"));
        var document = new BlueprintDocument(
            "1.0.0", "b", 4, new("Shop", "", "website", null), BlueprintAssembler.CreateTarget("ui"), [],
            new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>()),
            [], [], [], [], [], new([]), new([]), new([]), new([]), []);
        var report = new QualityReport("1.0", "now", "adapter 1.0.0", 4, "hash", "env", [], [], null, []);

        var content = ProjectArchive.Create(project, document, "hash", report);

        Assert.Equal(content, ProjectArchive.Create(project, document, "hash", report));
        using var archive = new ZipArchive(new MemoryStream(content));
        var manifest = JsonNode.Parse(archive.GetEntry("vilco/manifest.json")!.Open())!;
        var files = manifest["files"]!.AsArray();
        Assert.Equal(archive.Entries.Count - 1, files.Count);
        foreach (var file in files)
        {
            using var stream = archive.GetEntry(file!["path"]!.ToString())!.Open();
            Assert.Equal(file["sha256"]!.ToString(), Convert.ToHexStringLower(SHA256.HashData(stream)));
        }
    }
}
