using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Vilco.Application.Generation;

namespace Vilco.Infrastructure.Generation;

public sealed class DependencyScanOptions
{
    public bool Enabled { get; init; } = true;

    public Uri Url { get; init; } = new("https://api.osv.dev/");
}

/// <summary>
/// Asks OSV.dev, a free public database, about package versions. It receives package names and versions only. No key,
/// project or user is involved.
/// </summary>
public sealed class OsvScanner(HttpClient client, IMemoryCache cache, DependencyScanOptions options) : IDependencyScanner
{
    private const int BatchSize = 500;
    private const int MaxAdvisories = 30;
    private static readonly TimeSpan CacheTime = TimeSpan.FromHours(6);

    public async Task<IReadOnlyList<PackageAdvisory>?> ScanAsync(
        IReadOnlyList<PackageInfo> packages,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return null;
        }

        // Projects from the same template use the same packages.
        var key = "osv:" + string.Join('|', packages.Select(package => $"{package.Ecosystem}/{package.Name}@{package.Version}"));
        return await cache.GetOrCreateAsync(key, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTime;
            return QueryAsync(packages, cancellationToken);
        });
    }

    private async Task<IReadOnlyList<PackageAdvisory>> QueryAsync(
        IReadOnlyList<PackageInfo> packages,
        CancellationToken cancellationToken)
    {
        List<(PackageInfo Package, string Id)> found = [];
        foreach (var batch in packages.Chunk(BatchSize))
        {
            var answer = await SendAsync(batch, cancellationToken);
            if (answer.Results?.Count != batch.Length)
            {
                throw new InvalidDataException("The vulnerability database returned an incomplete answer.");
            }

            for (var index = 0; index < batch.Length; index++)
            {
                found.AddRange((answer.Results[index]?.Vulns ?? []).Select(item => (batch[index], item.Id)));
            }
        }

        List<PackageAdvisory> advisories = [];
        foreach (var (package, id) in found)
        {
            // Details are only explanation. The finding itself counts without them.
            var detail = advisories.Count < MaxAdvisories
                ? await client.GetFromJsonAsync<Vulnerability>($"v1/vulns/{Uri.EscapeDataString(id)}", cancellationToken)
                : null;
            var summary = detail?.Summary is { Length: > 0 } text ? text : "Known security problem";
            advisories.Add(new PackageAdvisory(
                package,
                id,
                detail?.Details?.Severity?.ToLowerInvariant() ?? "unknown severity",
                summary.Length > 200 ? summary[..200] : summary));
        }

        return advisories;
    }

    private async Task<BatchAnswer> SendAsync(PackageInfo[] batch, CancellationToken cancellationToken)
    {
        var query = new
        {
            queries = batch.Select(package => new
            {
                package = new { name = package.Name, ecosystem = package.Ecosystem },
                version = package.Version,
            }),
        };
        using var response = await client.PostAsJsonAsync("v1/querybatch", query, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<BatchAnswer>(cancellationToken)
            ?? throw new JsonException("The vulnerability database returned nothing.");
    }

    private sealed record BatchAnswer(IReadOnlyList<BatchResult?>? Results);

    private sealed record BatchResult(IReadOnlyList<VulnerabilityId>? Vulns);

    private sealed record VulnerabilityId(string Id);

    private sealed record Vulnerability(
        string? Summary,
        [property: System.Text.Json.Serialization.JsonPropertyName("database_specific")] VulnerabilityDetails? Details);

    private sealed record VulnerabilityDetails(string? Severity);
}
