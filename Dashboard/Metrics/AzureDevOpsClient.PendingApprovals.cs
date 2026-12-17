using System.Text.Json;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private async Task<PendingPostDeployApproval[]?> LoadPendingPostDeployApprovals(List<BuildDto> builds,
        HashSet<string> inactiveIds, HashSet<string> backendOnly, bool hasFrontend, CancellationToken token)
    {
        try
        {
            var approvals = await ReadPages<ReleaseApproval>("release/approvals", new()
            {
                ["statusFilter"] = "pending",
                ["typeFilter"] = "postDeploy"
            }, PageKind.Token, token, ReleaseScope, pageSizeParameter: "top");
            var groups = approvals.Where(row => !row.IsAutomated && SameId(row.Status, "pending")
                    && SameId(row.ApprovalType, "postDeploy") && row.Release is { Id: > 0 }
                    && !SameId(row.Release.Status, "abandoned")
                    && _settings.ProductionEnvironments.Any(name => SameId(name.Trim(), row.ReleaseEnvironment?.Name)))
                .GroupBy(row => (ReleaseId: row.Release!.Id, EnvironmentId: row.ReleaseEnvironment!.Id, row.Attempt)).ToArray();
            var releaseBuilds = await ResolveClassicBuilds(groups.Select(group => group.Key.ReleaseId), builds, token);
            var result = new List<PendingPostDeployApproval>();
            foreach (var group in groups)
            {
                var first = group.First();
                var git = GitBuildRepository(releaseBuilds.GetValueOrDefault(first.Release!.Id));
                if (IsExcludedBuildRepository(git, inactiveIds))
                    continue;
                var details = ClassicDetails(first.Release, first.ReleaseDefinition, first.ReleaseEnvironment!.Name);
                var layer = (git is { } repo ? backendOnly.Contains(repo.Id) : !hasFrontend)
                    ? MetricLayer.Backend : MetricLayers.ForDeploy(details);
                var approvers = group.Select(row => row.Approver?.DisplayName).OfType<string>()
                    .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
                var oldest = group.Select(row => row.CreatedOn).Where(date => date.HasValue && date.Value != default).Min();
                result.Add(new(git?.Id, layer, details, approvers, oldest));
            }
            return result.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private sealed record ReleaseApproval(string? Status, string? ApprovalType, bool IsAutomated, int Attempt,
        DateTimeOffset? CreatedOn, IdentityDto? Approver, ClassicReleaseReference? Release,
        ClassicReleaseReference? ReleaseDefinition, ClassicReleaseEnvironment? ReleaseEnvironment);
    private sealed record ClassicReleaseEnvironment(int Id, string? Name);
}
