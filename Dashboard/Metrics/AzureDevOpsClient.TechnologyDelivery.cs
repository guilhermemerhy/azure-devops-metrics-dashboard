using System.Collections.Concurrent;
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
        var taskGroups = new ConcurrentDictionary<Guid, Lazy<Task<List<TechnologyTaskGroup>?>>>();
        await Parallel.ForEachAsync(Enumerable.Range(0, releaseLinks.Length), Parallelism(token), async (index, ct) =>
        {
            var link = releaseLinks[index];
            var details = await TryTechnologyRead(() => http.GetFromJsonAsync<TechnologyReleaseDefinition>(
                ApiUrl($"release/definitions/{link.Id.ToString(CultureInfo.InvariantCulture)}", [], scope: ReleaseScope), ct), ct);
            var releaseName = link.Name ?? link.Id.ToString(CultureInfo.InvariantCulture);
            var tasks = (details?.Environments ?? []).SelectMany(environment => environment.DeployPhases ?? [])
                .SelectMany(phase => phase.WorkflowTasks ?? []);
            var (signals, notes) = await InspectTechnologyReleaseTasks(releaseName, tasks, ReadTaskGroup);
            releaseSignals[index] = new(link.Repositories, signals, notes, details is null || notes.Length > 0);
        });

        return new(byRepo, releaseSignals.SelectMany(release => release.Repositories.Select(id => (id, release)))
            .ToLookup(entry => entry.id, entry => entry.release, StringComparer.OrdinalIgnoreCase), builds is null || releases is null);

        Task<List<TechnologyTaskGroup>?> ReadTaskGroup(Guid id) =>
            taskGroups.GetOrAdd(id, key => new Lazy<Task<List<TechnologyTaskGroup>?>>(() =>
                TryTechnologyRead(() => ReadPages<TechnologyTaskGroup>(
                    $"distributedtask/taskgroups/{key:D}", [], PageKind.Token, token), token))).Value;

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

    private static async Task<(string[] Signals, string[] Notes)> InspectTechnologyReleaseTasks(
        string release, IEnumerable<TechnologyWorkflowTask> tasks, Func<Guid, Task<List<TechnologyTaskGroup>?>> readTaskGroup)
    {
        var pending = new Stack<(TechnologyWorkflowTask Task, string? Group)>(tasks.Select(task => (task, (string?)null)));
        var visited = new HashSet<(Guid, TechnologyTaskVersion)>();
        var signals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var notes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryPop(out var entry))
        {
            var (task, parent) = entry;
            if (task.Enabled is false)
                continue;
            if (!SameId(task.DefinitionType, "metaTask"))
            {
                if (TechnologyAnalysis.KubernetesReleaseTask(task.TaskId, task.Name) is { } name)
                    signals.Add(parent is null ? $"Release {release}: {name}" : $"Release {release}: {name} (Task Group {parent})");
                continue;
            }

            var versions = task.TaskId is { } id ? await readTaskGroup(id) : null;
            var group = versions?.Where(group => group.Version is { } version && MatchesTaskGroupVersion(version, task.Version))
                .OrderByDescending(group => group.Version!.Major).ThenByDescending(group => group.Version!.Minor)
                .ThenByDescending(group => group.Version!.Patch).ThenByDescending(group => group.Revision).FirstOrDefault();
            var groupName = group?.Name ?? task.Name ?? task.TaskId?.ToString("D") ?? "sem ID";
            if (group?.Version is not { } selected || group.Tasks is null)
            {
                notes.Add($"Release {release}: Task Group {groupName} ({task.Version ?? "versão não informada"}) não lido; verifique a versão e a permissão Task Groups (Read).");
                continue;
            }

            if (!visited.Add((task.TaskId!.Value, selected)))
                continue;
            foreach (var child in group.Tasks)
                if (child.Task is { } reference)
                    pending.Push((new(reference.Id, child.DisplayName, child.Enabled, reference.DefinitionType, reference.VersionSpec), groupName));
        }
        return (signals.ToArray(), notes.ToArray());
    }

    private static bool MatchesTaskGroupVersion(TechnologyTaskVersion version, string? specification)
    {
        var parts = specification?.Trim().Split('.');
        if (parts is not { Length: >= 1 and <= 3 })
            return false;
        int[] actual = [version.Major, version.Minor, version.Patch];
        for (var index = 0; index < parts.Length; index++)
        {
            if (parts[index] == "*")
                return index == parts.Length - 1;
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var expected) || actual[index] != expected)
                return false;
        }
        return true;
    }

    private sealed record DeliveryDefinitions(ILookup<string, TechnologyBuildDefinition> Builds,
        ILookup<string, TechnologyReleaseSignals> Releases, bool Incomplete);
    private sealed record TechnologyBuildDefinition(int Id, BuildRepository? Repository, ClassicReference? Project, TechnologyBuildProcess? Process);
    private sealed record TechnologyBuildProcess(int Type, string? YamlFilename);
    private sealed record TechnologyReleaseDefinition(int Id, string? Name, ClassicArtifact[]? Artifacts, TechnologyEnvironment[]? Environments);
    private sealed record TechnologyEnvironment(TechnologyDeployPhase[]? DeployPhases);
    private sealed record TechnologyDeployPhase(TechnologyWorkflowTask[]? WorkflowTasks);
    private sealed record TechnologyWorkflowTask(Guid? TaskId, string? Name, bool? Enabled, string? DefinitionType, string? Version);
    private sealed record TechnologyTaskGroup(string? Name, TechnologyTaskVersion? Version, int Revision, TechnologyTaskGroupStep[]? Tasks);
    private sealed record TechnologyTaskVersion(int Major, int Minor, int Patch);
    private sealed record TechnologyTaskGroupStep(string? DisplayName, bool? Enabled, TechnologyTaskReference? Task);
    private sealed record TechnologyTaskReference(Guid? Id, string? DefinitionType, string? VersionSpec);
    private sealed record TechnologyReleaseSignals(string[] Repositories, string[] KubernetesSignals, string[] ReadNotes, bool Incomplete);
}
