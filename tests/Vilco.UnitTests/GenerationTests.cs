using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Vilco.Application.Blueprints;
using Vilco.Application.Generation;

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
    public void Archive_is_repeatable_and_its_manifest_matches_every_file()
    {
        var project = new GeneratedProject("adapter", "1.0.0", [new("README.md", "# Größe\n"), new("src/a.ts", "x")], []);
        var document = new BlueprintDocument(
            "1.0.0", "b", 4, new("Shop", "", "website", null), BlueprintAssembler.CreateTarget("ui"), [],
            new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>()),
            [], [], [], [], [], new([]), new([]), new([]), new([]), []);
        var report = new QualityReport("1.0", "now", "adapter 1.0.0", 4, "hash", "env", [], []);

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
