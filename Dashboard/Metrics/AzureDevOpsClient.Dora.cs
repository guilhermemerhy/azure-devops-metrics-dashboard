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
        var diff = await ReadCommitDiff(repositoryId, mergeCommit, sourceCommit, token);
        return string.IsNullOrEmpty(diff?.CommonCommit) ? null : SameId(diff.CommonCommit, mergeCommit);
    }

    private async Task<CommitDiffDto?> ReadCommitDiff(string repositoryId, string baseCommit, string targetCommit, CancellationToken token)
    {
        var path = $"git/repositories/{Uri.EscapeDataString(repositoryId)}/diffs/commits";
        using var response = await http.GetAsync(ApiUrl(path, new()
        {
            ["baseVersion"] = baseCommit,
            ["baseVersionType"] = "commit",
            ["targetVersion"] = targetCommit,
            ["targetVersionType"] = "commit",
            ["diffCommonCommit"] = "false",
            ["$top"] = "1"
        }), token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CommitDiffDto>(cancellationToken: token);
    }

    private sealed record CommitDiffDto(string? CommonCommit, int? AheadCount);
}
