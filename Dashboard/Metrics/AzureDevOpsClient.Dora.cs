using System.Net;
using System.Net.Http.Json;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private Task<bool?> BuildContainsCommit(string repositoryId, string mergeCommit, string sourceCommit, CancellationToken token) =>
        CacheImmutable(("contains-commit", OrganizationUrl, repositoryId, mergeCommit, sourceCommit),
            () => CompareCommits(repositoryId, mergeCommit, sourceCommit, token), value => value.HasValue);

    private async Task<bool?> CompareCommits(string repositoryId, string mergeCommit, string sourceCommit, CancellationToken token)
    {
        var path = $"git/repositories/{Uri.EscapeDataString(repositoryId)}/diffs/commits";
        using var response = await http.GetAsync(ApiUrl(path, new()
        {
            ["baseVersion"] = mergeCommit,
            ["baseVersionType"] = "commit",
            ["targetVersion"] = sourceCommit,
            ["targetVersionType"] = "commit",
            ["diffCommonCommit"] = "false",
            ["$top"] = "1"
        }), token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        var diff = await response.Content.ReadFromJsonAsync<CommitDiffDto>(cancellationToken: token);
        return string.IsNullOrEmpty(diff?.CommonCommit) ? null : SameId(diff.CommonCommit, mergeCommit);
    }

    private sealed record CommitDiffDto(string? CommonCommit);
}
