using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Vilco.Application.Generation;
using Vilco.Infrastructure.Generation;

namespace Vilco.IntegrationTests;

public sealed class OsvScannerTests
{
    private static readonly PackageInfo[] Packages =
        [new("npm", "@scope/bad", "1.0.0", false), new("NuGet", "Good", "2.0.0", true)];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Findings_are_explained_and_only_package_versions_are_sent()
    {
        var server = new FakeDatabase("""{"results":[{"vulns":[{"id":"GHSA-1"}]},{}]}""");
        var scanner = Create(server);

        var advisory = Assert.Single((await scanner.ScanAsync(Packages, Token))!);

        Assert.Equal((Packages[0], "GHSA-1", "high", "Prototype pollution"), (advisory.Package, advisory.Id, advisory.Severity, advisory.Summary));
        Assert.Equal(
            """{"queries":[{"package":{"name":"@scope/bad","ecosystem":"npm"},"version":"1.0.0"},{"package":{"name":"Good","ecosystem":"NuGet"},"version":"2.0.0"}]}""",
            server.Requests[0]);

        // The next project with the same packages needs no request.
        await scanner.ScanAsync(Packages, Token);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task Incomplete_answers_never_count_as_clean()
    {
        await Assert.ThrowsAsync<InvalidDataException>(
            () => Create(new FakeDatabase("""{"results":[{}]}""")).ScanAsync(Packages, Token));
        await Assert.ThrowsAsync<HttpRequestException>(
            () => Create(new FakeDatabase("{}", HttpStatusCode.BadGateway)).ScanAsync(Packages, Token));
    }

    [Fact]
    public async Task Turned_off_scanner_sends_nothing()
    {
        var server = new FakeDatabase("{}");
        Assert.Null(await Create(server, isEnabled: false).ScanAsync(Packages, Token));
        Assert.Empty(server.Requests);
    }

    private static OsvScanner Create(FakeDatabase server, bool isEnabled = true) => new(
        new HttpClient(server) { BaseAddress = new Uri("https://osv.invalid/") },
        new MemoryCache(new MemoryCacheOptions()),
        new DependencyScanOptions { Enabled = isEnabled });

    private sealed class FakeDatabase(string answer, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var isDetail = request.Method == HttpMethod.Get;
            Requests.Add(isDetail ? request.RequestUri!.AbsolutePath : await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(
                    isDetail ? """{"summary":"Prototype pollution","database_specific":{"severity":"HIGH"}}""" : answer,
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }
}
