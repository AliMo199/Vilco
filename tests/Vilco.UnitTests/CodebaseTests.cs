using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Vilco.Application.Codebases;
using Vilco.Application.Jobs;

namespace Vilco.UnitTests;

public sealed class CodebaseTests
{
    private static readonly CodeLimits Limits = new();

    [Theory]
    [InlineData("a\nb\nc\n", "a\nx\nc\n")]
    [InlineData("a\nb\nc\n", "b\nc\nd\n")]
    [InlineData("a\nb\nc", "a\nb\nc\n")]
    [InlineData("a\nb\nc\n", "a\nb\nc")]
    [InlineData("a", "b")]
    [InlineData("a\r\nb\r\n", "a\r\nc\r\n")]
    [InlineData("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n", "1\n2x\n3\n4\n5\n6\n7\n8\n9\n10\n11x\n12\n13\n")]
    [InlineData("a\nb\n", null)]
    [InlineData(null, "a\nb")]
    [InlineData("\n\n\n", "\n")]
    public void Git_applies_the_patches(string? before, string? after) => AssertPatch("src/some file.txt", before, after);

    [Fact]
    public void Git_applies_patches_of_random_changes()
    {
        var random = new Random(7);
        for (var round = 0; round < 25; round++)
        {
            string Create() => string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => $"line {random.Next(12)}\n"));
            AssertPatch("a.txt", Create(), Create());
        }
    }

    [Fact]
    public void Diff_is_small_and_fast_for_long_files()
    {
        var before = string.Concat(Enumerable.Range(0, 20_000).Select(number => $"{number}\n"));
        var after = before.Replace("\n10000\n", "\nchanged\n", StringComparison.Ordinal);
        var hunk = Assert.Single(LineDiff.Group(LineDiff.Compare(before, after)));
        Assert.Equal((9998, 8), (hunk.OldStart, hunk.Lines.Count));
        var other = string.Concat(Enumerable.Range(0, 20_000).Select(number => $"x{number}\n"));
        Assert.Equal(40_000, LineDiff.Compare(before, other).Count);
    }

    [Fact]
    public void Archive_keeps_everything_that_was_not_edited()
    {
        byte[] picture = [0x89, 0x50, 0, 1, 2, 255];
        var content = Zip(
            ("repo-main/src/a.ts", "one\r\ntwo\r\nthree\r\n"u8.ToArray()),
            ("repo-main/src/marked.cs", [0xEF, 0xBB, 0xBF, .. "x\n"u8]),
            ("repo-main/logo.png", picture),
            ("repo-main/.env", "PASSWORD=x\n"u8.ToArray()),
            ("repo-main/node_modules/a/index.js", "x"u8.ToArray()),
            ("repo-main/old.ts", "x\n"u8.ToArray()));
        var archive = CodeArchive.Read(content, Limits);
        Assert.Equal("repo-main/", archive.Root);
        Assert.Equal(
            [
                (".env", CodeFileKind.Withheld), ("logo.png", CodeFileKind.Data), ("node_modules/a/index.js", CodeFileKind.Ignored),
                ("old.ts", CodeFileKind.Text), ("src/a.ts", CodeFileKind.Text), ("src/marked.cs", CodeFileKind.Text),
            ],
            archive.Files.Select(file => (file.Path, file.Kind)));

        var changed = CodeArchive.RestoreLineEndings("one\r\ntwo\r\nthree\r\n", "one\n2\nthree\nfour\n");
        Assert.Equal("one\r\n2\r\nthree\r\nfour\r\n", changed);
        using var result = new ZipArchive(new MemoryStream(archive.Write(
            [new("src/a.ts", changed), new("src/marked.cs", "y\n"), new("old.ts", null), new("new/b.ts", "b\n")])));
        var files = result.Entries.ToDictionary(entry => entry.FullName, Content);
        Assert.Equal(6, files.Count);
        Assert.Equal(picture, files["repo-main/logo.png"]);
        Assert.Equal("PASSWORD=x\n"u8.ToArray(), files["repo-main/.env"]);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "y\n"u8], files["repo-main/src/marked.cs"]);
        Assert.Equal(changed, Encoding.UTF8.GetString(files["repo-main/src/a.ts"]));
        Assert.Equal("b\n"u8.ToArray(), files["repo-main/new/b.ts"]);
        Assert.All(result.Entries.Where(entry => entry.Name == "logo.png"), entry => Assert.Equal(2001, entry.LastWriteTime.Year));
    }

    [Fact]
    public void Mixed_line_endings_stay_as_they_are() => Assert.Equal(
        "a\r\nb\nX\nd\r\n",
        CodeArchive.RestoreLineEndings("a\r\nb\nc\nd\r\n", "a\nb\nX\nd\n"));

    [Theory]
    [InlineData("../escape.ts")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/x.ts")]
    [InlineData("..\\..\\x.ts")]
    [InlineData("a/../../x.ts")]
    [InlineData("a\nb.ts")]
    public void Archives_with_unsafe_names_are_refused(string name) =>
        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read(Zip(("ok.ts", [1]), (name, [1])), Limits));

    [Fact]
    public void Other_dangerous_archives_are_refused()
    {
        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read("PK nonsense"u8.ToArray(), Limits));
        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read(Zip(("a.ts", [65]), ("A.ts", [65])), Limits));
        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read(Zip(("logo.png", [0])), Limits));

        // 20 MB of zeros become a few kilobytes.
        var bomb = Zip(("a.ts", new byte[20_000_000]));
        Assert.True(bomb.Length < 100_000);
        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read(bomb, Limits with { MaxUncompressedBytes = 1_000_000 }));

        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var link = archive.CreateEntry("link.ts");
            link.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var output = link.Open();
            output.Write("/etc/passwd"u8);
        }

        Assert.Throws<CodeRejectedException>(() => CodeArchive.Read(buffer.ToArray(), Limits));
    }

    [Theory]
    [InlineData(".env", true)]
    [InlineData("web/.env.production", true)]
    [InlineData(".env.example", false)]
    [InlineData("certs/server.key", true)]
    [InlineData("src/key.ts", false)]
    public void Files_that_can_hold_secrets_are_withheld(string path, bool withheld) =>
        Assert.Equal(withheld, CodeRules.HasSecretName(path));

    [Theory]
    [InlineData("src/cart.test.ts", true)]
    [InlineData("tests/helper.ts", true)]
    [InlineData("App.Tests/CartTests.cs", true)]
    [InlineData("test_cart.py", true)]
    [InlineData("src/latest.ts", false)]
    [InlineData("src/contest/index.ts", false)]
    public void Tests_are_recognized(string path, bool isTest) => Assert.Equal(isTest, CodeRules.IsTest(path));

    [Fact]
    public void Answers_of_the_model_are_checked_again()
    {
        var archive = CodeArchive.Read(
            Zip(("src/a.ts", "a\n"u8.ToArray()), ("src/a.test.ts", "t\n"u8.ToArray()), ("package.json", "{}"u8.ToArray()), (".env", "x"u8.ToArray())),
            Limits);
        Assert.Equal(
            [new CodeEdit("src/a.ts", "b\n"), new CodeEdit("src/new.test.ts", "n\n")],
            Merge(archive, new("src/a.ts", "modified", "b\n"), new("src/new.test.ts", "added", "n\n")));
        Assert.Equal([new CodeEdit("src/a.test.ts", null)], WriteCodeHandler.Merge(archive, [], [new("src/a.test.ts", "deleted", null)], true));

        EditorChange[] forbidden =
        [
            new("../x.ts", "added", "x"), new("package.json", "modified", "{ }"), new("sub/package-lock.json", "added", "{}"),
            new(".env", "modified", "y"), new("SRC/a.ts", "added", "x"), new("src/a.test.ts", "modified", "x"),
            new(".github/workflows/x.yml", "added", "x"), new("node_modules/a.js", "added", "x"), new("src/a.ts", "modified", "a\n"),
            new("src/k.ts", "added", "const key = 'AKIAIOSFODNN7EXAMPLE';"),
        ];
        Assert.All(forbidden, change => Assert.Throws<PermanentJobException>(() => Merge(archive, change)));

        static IReadOnlyList<CodeEdit> Merge(CodeArchive archive, params EditorChange[] changes) =>
            WriteCodeHandler.Merge(archive, [], changes, mayChangeTests: false);
    }

    [Fact]
    public void Suppressed_checks_are_pointed_out() => Assert.Equal(
        ["// @ts-ignore", "it.skip(\"works\", () => {"],
        CodeRules.FindSuppressions(["const a = 1;", "  // @ts-ignore", "it.skip(\"works\", () => {", "skip();"]));

    [Fact]
    public void Checks_are_compared_with_the_state_before()
    {
        static CodeCheck Check(string name, string status) => new("", name, status, 1, "log");
        var before = new CodeCheckResult([Check("lint", "failed"), Check("test", "passed"), Check("build", "passed")], null, null);
        var after = new CodeCheckResult([Check("lint", "failed"), Check("test", "failed"), Check("build", "passed")], null, null);
        Assert.Equal("test", Assert.Single(CheckComparison.FindRegressions(before, after)).Name);
        Assert.False(CheckComparison.IsWorse(before, before));
        Assert.True(CheckComparison.IsWorse(before, new CodeCheckResult([], "sandbox_timeout", "Stopped.")));
        Assert.Null(CheckComparison.IsWorse(null, after));
    }

    private static void AssertPatch(string path, string? before, string? after)
    {
        if (before == after)
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("vilco-patch-");
        try
        {
            var file = Path.Combine(folder.FullName, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (before is not null)
            {
                File.WriteAllText(file, before);
            }

            File.WriteAllText(Path.Combine(folder.FullName, "change.patch"), LineDiff.WritePatch(path, before, after));
            Git(folder.FullName, "init", "-q");
            Git(folder.FullName, "-c", "core.autocrlf=false", "apply", "--whitespace=nowarn", "change.patch");
            Assert.Equal(after, File.Exists(file) ? File.ReadAllText(file) : null);
        }
        finally
        {
            foreach (var item in folder.GetFiles("*", SearchOption.AllDirectories))
            {
                item.Attributes = FileAttributes.Normal;
            }

            folder.Delete(recursive: true);
        }
    }

    private static void Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
    }

    private static byte[] Content(ZipArchiveEntry entry)
    {
        var buffer = new MemoryStream();
        using var input = entry.Open();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] Zip(params (string Name, byte[] Content)[] files)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = archive.CreateEntry(name);
                entry.LastWriteTime = new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
                using var output = entry.Open();
                output.Write(content);
            }
        }

        return buffer.ToArray();
    }
}
