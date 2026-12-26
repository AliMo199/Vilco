using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.Blueprints;
using Vilco.Application.Codebases;
using Vilco.Application.Generation;

namespace Vilco.IntegrationTests;

/// <summary>
/// Stands in for the Python services. Every screen has a card with a button. The screen name is the
/// image's width, and a button leads to the screen that is one pixel wider.
/// </summary>
public sealed class FakeAnalysisServices : IDesignProcessor, IAiOrchestrator, IAiConnectionTester, IGenerationEngine, IExecutionService, IDependencyScanner,
    ICodeEditor, ICodeChecker
{
    private int _buildCalls;

    private int _observeCalls;
    private int _aiCalls;

    /// <summary>Everything that would have been sent to an AI service, with the key.</summary>
    public List<AiConnectionData> AiConnections { get; } = [];

    public string? AiProblem { get; set; }

    /// <summary>Orders to change code, as the AI service would get them.</summary>
    public List<CodeChangeOrder> CodeOrders { get; } = [];

    public Func<CodeChangeOrder, CodeChangeAnswer>? ChangeCode { get; set; }

    public Func<IReadOnlyList<CheckFile>, CodeCheckResult>? CheckCode { get; set; }

    public IReadOnlyList<CheckFile> CheckedFiles { get; private set; } = [];

    public Func<int, AiScreenResult>? AiAnswer { get; set; }

    public Func<Observation, Observation>? ChangeObservation { get; set; }

    public bool RejectImages { get; set; }

    public bool FailComparison { get; set; }

    public Func<IReadOnlyList<GeneratedFile>, IReadOnlyList<GeneratedFile>>? ChangeFiles { get; set; }

    public Func<BuildResult, BuildResult>? ChangeBuild { get; set; }

    /// <summary>Receives the corrections that the current files were generated with.</summary>
    public Func<IReadOnlyDictionary<string, int>, PageComparison>? Compare { get; set; }

    public Func<IReadOnlyList<PackageAdvisory>?>? Scan { get; set; }

    public IReadOnlyDictionary<string, int> Shifts { get; private set; } = new Dictionary<string, int>();

    public int BuildCalls => _buildCalls;

    public int ObserveCalls => _observeCalls;

    public int AiCalls => _aiCalls;

    public void Reset()
    {
        AiConnections.Clear();
        AiProblem = null;
        CodeOrders.Clear();
        ChangeCode = null;
        CheckCode = null;
        CheckedFiles = [];
        AiAnswer = null;
        ChangeObservation = null;
        RejectImages = false;
        FailComparison = false;
        ChangeFiles = null;
        ChangeBuild = null;
        Compare = null;
        Scan = null;
        _buildCalls = 0;
        _observeCalls = 0;
        _aiCalls = 0;
    }

    public static ScreenAnalysis CreateAnalysis(int width) => new(
        "1.0",
        $"Screen {width}",
        "",
        [
            new ElementData("card", "card", "Card", null, new(0.1, 0.1, 0.8, 0.8), null, ["r1"], "observed", "low"),
            new ElementData("go", "button", "Go", "Go", new(0.2, 0.2, 0.2, 0.1), "card", ["r2"], "inferred", "medium"),
        ],
        ["Check the types."]);

    public static ModelExecutionData Execution(string outcome, decimal cost) =>
        new("fake-ai", "fake-model", "screen_analysis.v1", outcome, 1000, 200, cost, 1200, "req_1");

    public async Task<NormalizedImage> NormalizeAsync(Stream image, CancellationToken cancellationToken)
    {
        if (RejectImages)
        {
            throw new UndecodableImageException();
        }

        var content = await ReadAsync(image, cancellationToken);
        return new NormalizedImage(Width(content), 900, content, content);
    }

    public async Task<Observation> ObserveAsync(Stream image, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _observeCalls);
        var width = Width(await ReadAsync(image, cancellationToken));
        var observation = new Observation(
            new ScreenObservations("1.0", width, 900, [], [], [new ColorShare("#ffffff", 0.9)]),
            CreateAnalysis(width));
        return ChangeObservation?.Invoke(observation) ?? observation;
    }

    public Task<CrossScreenAnalysis> CompareAsync(
        IReadOnlyList<CrossScreenInput> screens,
        CancellationToken cancellationToken)
    {
        if (FailComparison)
        {
            throw new HttpRequestException("processor stopped");
        }

        var links =
            from source in screens
            from target in screens
            where target.Observations.Width == source.Observations.Width + 1
            select new NavigationData(source.ScreenId, "go", target.ScreenId, "Similar names.");
        return Task.FromResult(new CrossScreenAnalysis(
            "1.0",
            [new TokenData("color", "accent", "#1f4fd8", 3)],
            screens.Count > 1 ? [new SharedPatternData("card", "secret", [.. screens.Select(s => s.ScreenId)])] : [],
            [.. links]));
    }

    public static PageComparison Comparison(double similarity, params PageDifference[] differences) =>
        new(similarity, 0.1, 2, 2, differences, [], Samples.Png(1000));

    public Task<PageComparison> ComparePageAsync(
        byte[] designPng,
        byte[] pagePng,
        int pageWidth,
        IReadOnlyList<ExpectedElement> elements,
        CancellationToken cancellationToken)
    {
        // The button is 40 pixels too high until a repair moves it down.
        var button = elements.Single(element => element.Type == "button");
        var offset = Shifts.GetValueOrDefault(button.Id) - 40;
        return Task.FromResult(Compare?.Invoke(Shifts) ?? Comparison(
            offset == 0 ? 0.9 : 0.6,
            offset == 0 ? [] : [new("position", "medium", button.Id, button.Name, $"{-offset} px too high")]) with
        {
            Measurements = [new(button.Id, 0, offset, 1)],
        });
    }

    public Task<IReadOnlyList<PackageAdvisory>?> ScanAsync(
        IReadOnlyList<PackageInfo> packages,
        CancellationToken cancellationToken) =>
        Task.FromResult(Scan is null ? [] : Scan());

    public static CodeChangeAnswer CodeAnswer(params EditorChange[] changes) =>
        new("Says hello.", changes, null, null, false, [Execution("succeeded", 0.25m)]);

    public Task<CodeChangeAnswer> ChangeAsync(CodeChangeOrder order, CancellationToken cancellationToken)
    {
        CodeOrders.Add(order);
        return Task.FromResult(ChangeCode?.Invoke(order)
            ?? CodeAnswer(new EditorChange("src/index.ts", "modified", "export const hello = \"hello\";\n")));
    }

    /// <summary>The test script fails as long as a file contains the word "broken".</summary>
    public Task<CodeCheckResult> CheckAsync(
        IReadOnlyList<CheckFile> files,
        IReadOnlyList<string> directories,
        CancellationToken cancellationToken)
    {
        CheckedFiles = files;
        var isBroken = files.Any(file => file.Content.Contains("broken", StringComparison.Ordinal));
        return Task.FromResult(CheckCode?.Invoke(files) ?? new CodeCheckResult(
            [
                new(directories[0], "install", "passed", 5, ""),
                new(directories[0], "lint", "failed", 5, "old problem"),
                new(directories[0], "test", isBroken ? "failed" : "passed", 5, isBroken ? "expected hello" : ""),
            ],
            null,
            null));
    }

    public Task<AiModels> ListModelsAsync(AiConnectionData connection, CancellationToken cancellationToken)
    {
        AiConnections.Add(connection);
        return Task.FromResult(new AiModels(AiProblem is null ? ["model-a", "model-b"] : [], AiProblem));
    }

    public Task<AiTestResult> TestAsync(AiConnectionData connection, CancellationToken cancellationToken)
    {
        AiConnections.Add(connection);
        return Task.FromResult(new AiTestResult(AiProblem, 5));
    }

    public Task<AiScreenResult> AnalyzeScreenAsync(
        AiConnectionData connection,
        byte[] imagePng,
        ScreenObservations observations,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _aiCalls);
        lock (AiConnections)
        {
            AiConnections.Add(connection);
        }

        return Task.FromResult(AiAnswer?.Invoke(observations.Width) ?? new AiScreenResult(
            CreateAnalysis(observations.Width) with { Name = "Named by AI" },
            null,
            false,
            [Execution("succeeded", 0.01m)]));
    }

    public Task<GeneratedProject> GenerateAsync(
        BlueprintDocument document,
        IReadOnlyDictionary<string, int> shifts,
        CancellationToken cancellationToken)
    {
        Shifts = shifts;
        IReadOnlyList<GeneratedFile> files =
        [
            new("README.md", $"# {document.Application.Name}\n"),
            new("package-lock.json", """{"packages":{"":{},"node_modules/left-pad":{"version":"1.0.0"}}}"""),
            new("src/main.tsx", "export {};\n"),
        ];
        return Task.FromResult(new GeneratedProject(
            "fake-adapter",
            "1.0.0",
            ChangeFiles?.Invoke(files) ?? files,
            [.. document.Screens.Select(screen => new GeneratedPage(screen.Id, screen.Name, screen.Route!, 1000, 900))],
            [],
            null,
            ["typecheck", "lint", "test", "build", "pages"]));
    }

    public Task<BuildResult> BuildAsync(GeneratedProject project, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _buildCalls);
        var result = new BuildResult(
            [.. new[] { "typecheck", "lint", "test", "build", "pages", "accessibility" }
                .Select(name => new CheckData(name, "passed", 5, ""))],
            [.. project.Pages.Select(page => new CaptureData(page.ScreenId, Samples.Png(page.Width)))],
            [],
            null,
            null);
        return Task.FromResult(ChangeBuild?.Invoke(result) ?? result);
    }

    private static int Width(byte[] png) => (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];

    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}
