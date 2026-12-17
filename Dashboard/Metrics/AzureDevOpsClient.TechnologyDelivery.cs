using System.Globalization;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private async Task<DeliveryDefinitions> LoadTechnologyDeliveryDefinitions(HashSet<string> repositoryIds, CancellationToken token)
    {
        var builds = await TryTechnologyRead(() => ReadPages<TechnologyBuildDefinition>("build/definitions",
            new() { ["includeAllProperties"] = "true" }, PageKind.Token, token), token);
        var releases = await TryTechnologyRead(() => ReadPages<TechnologyReleaseDefinition>("release/definitions",
            new() { ["$expand"] = "artifacts" }, PageKind.Token, token, ReleaseScope), token);

        var buildDefinitions = (builds ?? []).Where(build => build.Repository is { Id: { } id } repo
            && (repo.Type is null || SameId(repo.Type, "TfsGit")) && repositoryIds.Contains(id)).ToArray();
        var byBuild = buildDefinitions.ToLookup(build => build.Id);
        var byRepo = buildDefinitions.ToLookup(build => build.Repository!.Id, StringComparer.OrdinalIgnoreCase);
        var releaseLinks = (releases ?? []).Where(release => release.Id > 0).DistinctBy(release => release.Id)
            .Select(release => (release.Id, release.Name, Repositories: (release.Artifacts ?? []).SelectMany(RepositoriesForArtifact)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray())).Where(release => release.Repositories.Length > 0).ToArray();
        var releaseSignals = new TechnologyReleaseSignals[releaseLinks.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, releaseLinks.Length), Parallelism(token), async (index, ct) =>
        {
            var link = releaseLinks[index];
            var details = await TryTechnologyRead(() => http.GetFromJsonAsync<TechnologyReleaseDefinition>(
                ApiUrl($"release/definitions/{link.Id.ToString(CultureInfo.InvariantCulture)}", [], scope: ReleaseScope), ct), ct);
            var taskNames = (details?.Environments ?? []).SelectMany(environment => environment.DeployPhases ?? [])
                .SelectMany(phase => phase.WorkflowTasks ?? []).Where(task => task.Enabled is not false)
                .Select(task => TechnologyAnalysis.KubernetesReleaseTask(task.TaskId, task.Name)).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(task => $"Release {link.Name ?? link.Id.ToString(CultureInfo.InvariantCulture)}: {task}").ToArray();
            releaseSignals[index] = new(link.Repositories, taskNames, details is null);
        });

        return new(byRepo, releaseSignals.SelectMany(release => release.Repositories.Select(id => (id, release)))
            .ToLookup(entry => entry.id, entry => entry.release, StringComparer.OrdinalIgnoreCase), builds is null || releases is null);

        IEnumerable<string> RepositoriesForArtifact(ClassicArtifact artifact)
        {
            if (!SameId(artifact.Type, "Build") || artifact.DefinitionReference is not { } reference
                || !int.TryParse(reference.GetValueOrDefault("definition")?.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return [];

            var artifactProject = reference.GetValueOrDefault("project");
            return byBuild[id].Where(build => artifactProject is null
                    || SameId(artifactProject.Id, build.Project?.Id) && !string.IsNullOrEmpty(artifactProject.Id)
                    || SameId(artifactProject.Name, build.Project?.Name) && !string.IsNullOrEmpty(artifactProject.Name)
                    || SameId(artifactProject.Id, _settings.Project.Trim()) || SameId(artifactProject.Name, _settings.Project.Trim()))
                .Select(build => build.Repository!.Id);
        }
    }

    private sealed record DeliveryDefinitions(ILookup<string, TechnologyBuildDefinition> Builds,
        ILookup<string, TechnologyReleaseSignals> Releases, bool Incomplete);
    private sealed record TechnologyBuildDefinition(int Id, BuildRepository? Repository, ClassicReference? Project, TechnologyBuildProcess? Process);
    private sealed record TechnologyBuildProcess(int Type, string? YamlFilename);
    private sealed record TechnologyReleaseDefinition(int Id, string? Name, ClassicArtifact[]? Artifacts, TechnologyEnvironment[]? Environments);
    private sealed record TechnologyEnvironment(TechnologyDeployPhase[]? DeployPhases);
    private sealed record TechnologyDeployPhase(TechnologyWorkflowTask[]? WorkflowTasks);
    private sealed record TechnologyWorkflowTask(Guid? TaskId, string? Name, bool? Enabled);
    private sealed record TechnologyReleaseSignals(string[] Repositories, string[] KubernetesSignals, bool Incomplete);
}
