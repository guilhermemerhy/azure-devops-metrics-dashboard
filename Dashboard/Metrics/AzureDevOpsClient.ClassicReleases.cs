using System.Collections.Concurrent;
using System.Globalization;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private string ReleaseScope => $"https://vsrm.dev.azure.com/{Uri.EscapeDataString(_settings.Organization.Trim())}/{Uri.EscapeDataString(_settings.Project.Trim())}";

    private async Task<ClassicOutcome[]> LoadClassicAttempts(MetricsQuery query, CancellationToken token, bool incremental = false)
    {
        Task<List<ClassicAttempt>> Fetch(DateTimeOffset start) => ReadPages<ClassicAttempt>("release/deployments", new()
        {
            ["minModifiedTime"] = FormatTime(start),
            ["latestAttemptsOnly"] = "false"
        }, PageKind.Token, token, ReleaseScope);
        var records = incremental
            ? await ReadIncremental(("incremental-attempts", ReleaseScope, query.From, query.To), query.Start, Fetch, attempt => attempt.Id)
            : await Fetch(query.Start);

        return records.Where(record => _settings.ProductionEnvironments.Any(name => SameId(name.Trim(), record.ReleaseEnvironment?.Name)))
            .Select(record => record.GetOutcome()).OfType<ClassicOutcome>()
            .Where(outcome => outcome.Finished >= query.Start).DistinctBy(outcome => outcome.Attempt.Id).ToArray();
    }

    private async Task<(int AttemptId, Deployment Deployment)[]> MapClassicAttempts(ClassicOutcome[] outcomes, List<BuildDto> builds,
        HashSet<string> inactiveIds, CancellationToken token)
    {
        var releaseBuilds = await ResolveClassicBuilds(outcomes.Select(row => row.Attempt.Release?.Id).OfType<int>(), builds, token);
        var deployments = new List<(int, Deployment)>();
        foreach (var (attempt, finished, succeeded, rejected) in outcomes)
        {
            var build = releaseBuilds.GetValueOrDefault(attempt.Release?.Id ?? 0);
            var git = GitBuildRepository(build);
            if (IsExcludedBuildRepository(git, inactiveIds))
                continue;
            deployments.Add((attempt.Id, new(git?.Id, finished, build?.SourceBranch, build?.SourceVersion,
                succeeded, attempt.ReleaseDefinition?.Id, attempt.DefinitionEnvironmentId,
                ClassicDetails(attempt.Release, attempt.ReleaseDefinition, attempt.ReleaseEnvironment?.Name), PostDeploymentRejected: rejected)));
        }
        return deployments.ToArray();
    }

    private async Task<Dictionary<int, BuildDto>> ResolveClassicBuilds(IEnumerable<int> releaseIds, List<BuildDto> builds, CancellationToken token)
    {
        var releaseArtifacts = new ConcurrentDictionary<int, BuildArtifact>();
        await Parallel.ForEachAsync(releaseIds.Where(id => id > 0).Distinct().Chunk(PageSize), Parallelism(token), async (ids, ct) =>
        {
            var releases = await ReadPages<ClassicRelease>("release/releases", new()
            {
                ["releaseIdFilter"] = string.Join(",", ids),
                ["$expand"] = "artifacts"
            }, PageKind.Token, ct, ReleaseScope);
            foreach (var release in releases)
            {
                var artifacts = release.Artifacts ?? [];
                var primary = artifacts.FirstOrDefault(a => a.IsPrimary);
                var artifact = primary ?? (artifacts.Length == 1 ? artifacts[0] : null);
                if (artifact is not null && SameId(artifact.Type, "Build") && artifact.DefinitionReference is { } reference
                    && int.TryParse(reference.GetValueOrDefault("version")?.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    && id > 0)
                    releaseArtifacts.TryAdd(release.Id, new(reference.GetValueOrDefault("project")?.Id ?? "", id));
            }
        });

        var byId = new ConcurrentDictionary<int, BuildDto>(builds.DistinctBy(build => build.Id)
            .ToDictionary(build => build.Id));
        // Build IDs are collection-wide; the build endpoint still needs the artifact's project scope.
        var missing = releaseArtifacts.Values.Distinct().Where(artifact => !byId.ContainsKey(artifact.BuildId))
            .GroupBy(artifact => artifact.Project, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select(artifact => artifact.BuildId).Distinct().Order().Chunk(PageSize)
                .Select(ids => (Project: group.Key, Ids: ids)));
        await Parallel.ForEachAsync(missing.ToArray(), Parallelism(token), async (batch, ct) =>
        {
            var project = string.IsNullOrWhiteSpace(batch.Project) ? _settings.Project.Trim() : batch.Project;
            var found = await ReadPages<BuildDto>("build/builds", new() { ["buildIds"] = string.Join(",", batch.Ids) },
                PageKind.Token, ct, $"{OrganizationUrl}/{Uri.EscapeDataString(project)}");
            foreach (var build in found)
                byId.TryAdd(build.Id, build);
        });

        return releaseArtifacts.Where(entry => byId.ContainsKey(entry.Value.BuildId))
            .ToDictionary(entry => entry.Key, entry => byId[entry.Value.BuildId]);
    }

    private static BuildRepository? GitBuildRepository(BuildDto? build) =>
        build?.Repository is { Type: "TfsGit" } repo ? repo : null;

    private bool IsExcludedBuildRepository(BuildRepository? git, HashSet<string> inactiveIds) =>
        git is not null && (inactiveIds.Contains(git.Id) || (git.Name is not null && _excludedRepositories.Contains(git.Name)));

    private DeploymentDetails ClassicDetails(ClassicReleaseReference? release, ClassicReleaseReference? definition, string? environment) =>
        new(release?.Name, definition?.Name, environment, release?.Id is > 0 and var id
            ? FormattableString.Invariant($"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}/_releaseProgress?_a=release-pipeline-progress&releaseId={id}")
            : null);

    private sealed record ClassicAttempt(int Id, string? DeploymentStatus, DateTimeOffset? CompletedOn, DateTimeOffset? LastModifiedOn,
        ClassicReleaseReference? Release, ClassicReleaseReference? ReleaseDefinition, ClassicEnvironment? ReleaseEnvironment, int? DefinitionEnvironmentId,
        ClassicApproval?[]? PostDeployApprovals, string? OperationStatus, ClassicApproval?[]? PreDeployApprovals)
    {
        public ClassicOutcome? GetOutcome()
        {
            if (WasCanceled(DeploymentStatus) || WasCanceled(OperationStatus) || SameId(Release?.Status, "abandoned")
                || (PreDeployApprovals ?? []).Any(approval => SameId(approval?.Status, "rejected")))
                return null;

            var finished = CompletedOn is { } date && date != default ? date : LastModifiedOn ?? default;
            var manual = (PostDeployApprovals ?? []).OfType<ClassicApproval>().Where(approval => !approval.IsAutomated).ToArray();
            DateTimeOffset? DecisionTime(ClassicApproval approval) =>
                approval.ModifiedOn is { } modified && modified != default ? modified : null;

            var rejected = manual.Where(approval => SameId(approval.Status, "rejected")).ToArray();
            if (rejected.Length > 0)
                return new(this, rejected.Min(DecisionTime) ?? LastModifiedOn ?? finished, false, true);
            if (SameId(DeploymentStatus, "failed"))
                return new(this, finished, false);
            if (!SameId(DeploymentStatus, "succeeded") || manual.Any(approval => !SameId(approval.Status, "approved")))
                return null;

            var approvedAt = manual.Select(approval => DecisionTime(approval) ?? LastModifiedOn).Max();
            return new(this, approvedAt ?? finished, true);
        }

        private static bool WasCanceled(string? status) => status?.Trim().ToLowerInvariant() is
            "canceled" or "cancelled" or "phasecanceled" or "phasecancelled" or "abandoned";
    }

    private sealed record ClassicOutcome(ClassicAttempt Attempt, DateTimeOffset Finished, bool Succeeded, bool Rejected = false);
    private sealed record ClassicApproval(string? Status, bool IsAutomated, DateTimeOffset? ModifiedOn);
    private sealed record ClassicEnvironment(string? Name);
    private sealed record ClassicReleaseReference(int Id, string? Name, string? Status);
    private sealed record ClassicRelease(int Id, ClassicArtifact[]? Artifacts);
    private sealed record ClassicArtifact(string? Type, bool IsPrimary, Dictionary<string, ClassicReference?>? DefinitionReference);
    private sealed record ClassicReference(string? Id, string? Name = null);
    private sealed record BuildArtifact(string Project, int BuildId);
}
