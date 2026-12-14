using System.Collections.Concurrent;
using System.Globalization;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private string ReleaseScope => $"https://vsrm.dev.azure.com/{Uri.EscapeDataString(_settings.Organization.Trim())}/{Uri.EscapeDataString(_settings.Project.Trim())}";

    private async Task<ClassicAttempt[]> LoadClassicAttempts(MetricsQuery query, CancellationToken token)
    {
        var records = await ReadPages<ClassicAttempt>("release/deployments", new()
        {
            ["minModifiedTime"] = FormatTime(query.Start),
            ["latestAttemptsOnly"] = "false"
        }, PageKind.Token, token, ReleaseScope);

        return records.Where(record => record.Finished >= query.Start
                && (SameId(record.DeploymentStatus, "succeeded") || SameId(record.DeploymentStatus, "failed"))
                && _settings.ProductionEnvironments.Any(name => SameId(name.Trim(), record.ReleaseEnvironment?.Name)))
            .DistinctBy(record => record.Id).ToArray();
    }

    private async Task<Deployment[]> MapClassicAttempts(ClassicAttempt[] attempts, List<BuildDto> builds,
        HashSet<string> inactiveIds, CancellationToken token)
    {
        var releaseIds = attempts.Select(attempt => attempt.Release?.Id).OfType<int>().Where(id => id > 0).Distinct();
        var releaseArtifacts = new ConcurrentDictionary<int, BuildArtifact>();
        await Parallel.ForEachAsync(releaseIds.Chunk(PageSize), Parallelism(token), async (ids, ct) =>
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

        var deployments = new List<Deployment>();
        foreach (var attempt in attempts)
        {
            BuildDto? build = null;
            if (releaseArtifacts.TryGetValue(attempt.Release?.Id ?? 0, out var artifact))
                byId.TryGetValue(artifact.BuildId, out build);
            var repository = build?.Repository is { Type: "TfsGit" } git ? git.Id : null;
            if (repository is not null && inactiveIds.Contains(repository))
                continue;
            deployments.Add(new(repository, attempt.Finished, build?.SourceBranch, build?.SourceVersion,
                SameId(attempt.DeploymentStatus, "succeeded"), attempt.ReleaseDefinition?.Id, attempt.DefinitionEnvironmentId));
        }
        return deployments.ToArray();
    }

    private sealed record ClassicAttempt(int Id, string? DeploymentStatus, DateTimeOffset? CompletedOn, DateTimeOffset? LastModifiedOn,
        OwnerDto? Release, OwnerDto? ReleaseDefinition, ClassicEnvironment? ReleaseEnvironment, int? DefinitionEnvironmentId)
    {
        public DateTimeOffset Finished => CompletedOn is { } date && date != default ? date : LastModifiedOn ?? default;
    }

    private sealed record ClassicEnvironment(string? Name);
    private sealed record ClassicRelease(int Id, ClassicArtifact[]? Artifacts);
    private sealed record ClassicArtifact(string? Type, bool IsPrimary, Dictionary<string, ClassicReference?>? DefinitionReference);
    private sealed record ClassicReference(string? Id);
    private sealed record BuildArtifact(string Project, int BuildId);
}
