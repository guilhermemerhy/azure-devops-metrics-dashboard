using System.Text;
using System.Text.Json;
using System.Xml;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    internal async Task<RepositoryTechnology[]> LoadTechnology(TechnologyOptions settings, DateTimeOffset now, CancellationToken token)
    {
        var repositories = (await LoadRepositoryCatalog(token)).Where(IsMonitored).ToArray();
        if (repositories.Length == 0)
            return [];

        var since = now.AddDays(-settings.LookbackDays);
        var pullRequests = await TryTechnologyRead(() => ReadPages<PullRequestDto>("git/pullrequests", new()
        {
            ["searchCriteria.status"] = "completed",
            ["searchCriteria.queryTimeRangeType"] = "closed",
            ["searchCriteria.minTime"] = FormatTime(since),
            ["searchCriteria.maxTime"] = FormatTime(now)
        }, PageKind.Offset, token), token);
        var merges = pullRequests?.Where(pr => pr.Repository is not null && SameId(pr.Status, "completed")
                && pr.ClosedDate >= since && pr.ClosedDate <= now && !string.IsNullOrEmpty(pr.TargetRefName))
            .GroupBy(pr => pr.Repository.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.DistinctBy(pr => pr.PullRequestId)
                .Select(pr => new TechnologyAnalysis.Merge(pr.SourceRefName, pr.TargetRefName, pr.CreationDate, pr.ClosedDate!.Value))
                .ToArray(), StringComparer.OrdinalIgnoreCase);

        var definitions = await LoadTechnologyDeliveryDefinitions(repositories.Select(repo => repo.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase), token);
        var catalog = new TechnologyCatalog(settings);
        var rows = new RepositoryTechnology[repositories.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, repositories.Length), Parallelism(token), async (index, ct) =>
        {
            var repo = repositories[index];
            var refs = await TryTechnologyRead(() => ReadPages<TechnologyRef>($"{RepositoryPath(repo)}/refs",
                new() { ["filter"] = "heads/" }, PageKind.Token, ct), ct);
            var branching = TechnologyAnalysis.Branching(repo.DefaultBranch, refs?.Select(row => row.Name).OfType<string>(),
                merges is null ? null : merges.GetValueOrDefault(repo.Id) ?? []);
            rows[index] = await LoadTechnologyManifests(repo, branching, definitions, catalog, settings, DateOnly.FromDateTime(now.UtcDateTime), ct);
        });
        return rows;
    }

    private async Task<RepositoryTechnology> LoadTechnologyManifests(GitRepository repo, BranchingSignals branching,
        DeliveryDefinitions definitions, TechnologyCatalog catalog, TechnologyOptions settings, DateOnly today, CancellationToken token)
    {
        var frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sdks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var angular = new HashSet<TechnologyVersion>();
        var packages = new List<TechnologyPackage>();
        var builds = definitions.Builds[repo.Id];
        var releases = definitions.Releases[repo.Id].ToArray();
        var pipelineType = (builds.Any(build => build.Process?.Type == 2) ? PipelineType.Yaml : PipelineType.None)
            | (releases.Length > 0 || builds.Any(build => build.Process?.Type == 1) ? PipelineType.Classic : PipelineType.None);
        var kubernetes = releases.SelectMany(release => release.KubernetesSignals).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = await LoadRepositoryItems(repo, token);
        var incomplete = files is null;
        if (files is not null)
        {
            var paths = files.Where(item => !item.Folder).Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
            var ordered = paths.OrderBy(path => path.Count(character => character == '/')).ThenBy(path => path, StringComparer.Ordinal).ToArray();
            var projects = ordered.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
            var manifests = ordered.Where(path => Path.GetFileName(path) is var name
                && (SameId(name, "global.json") || SameId(name, "Directory.Build.props") || SameId(name, "Directory.Packages.props")
                    || name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase)
                    || SameId(name, "package.json") && IsAngularManifest(path))).ToArray();
            incomplete = projects.Length > settings.MaxProjectsPerRepository || manifests.Length > settings.MaxOtherManifestsPerRepository;
            foreach (var path in projects.Take(settings.MaxProjectsPerRepository).Concat(manifests.Take(settings.MaxOtherManifestsPerRepository)))
            {
                if (await ReadManifest(repo, path, settings.MaxManifestBytes, token) is not { } content)
                {
                    incomplete = true;
                    continue;
                }
                var name = Path.GetFileName(path);
                try
                {
                    if (SameId(name, "global.json"))
                    {
                        if (TechnologyAnalysis.Sdk(content) is { } sdk)
                            sdks.Add(sdk);
                    }
                    else if (name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase))
                        images.UnionWith(TechnologyAnalysis.Images(content));
                    else if (SameId(name, "package.json"))
                    {
                        using var manifest = JsonDocument.Parse(content);
                        packages.AddRange(TechnologyAnalysis.NpmPackages(manifest.RootElement, path));
                        if (TechnologyAnalysis.AngularRange(manifest.RootElement) is not { } range)
                            continue;
                        var lockPath = path[..^"package.json".Length] + "package-lock.json";
                        string? resolved = null;
                        if (paths.Contains(lockPath))
                        {
                            if (await ReadManifest(repo, lockPath, settings.MaxManifestBytes, token) is { } lockContent)
                            {
                                try { resolved = TechnologyAnalysis.AngularResolved(lockContent); }
                                catch (JsonException) { incomplete = true; }
                            }
                            else
                                incomplete = true;
                        }
                        angular.Add(TechnologyAnalysis.AngularVersion(range, resolved, settings, today));
                    }
                    else
                    {
                        var project = TechnologyAnalysis.ProjectXml(content);
                        if (SameId(name, "Directory.Packages.props"))
                            packages.AddRange(TechnologyAnalysis.NugetPackages(project, path, central: true));
                        else
                        {
                            frameworks.UnionWith(TechnologyAnalysis.Frameworks(project));
                            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                                packages.AddRange(TechnologyAnalysis.NugetPackages(project, path, central: false));
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or XmlException)
                {
                    incomplete = true;
                }
            }

            var configuredPipelines = builds.Where(build => build.Process is { Type: 2, YamlFilename: not null })
                .Select(build => "/" + build.Process!.YamlFilename!.TrimStart('/')).ToHashSet(StringComparer.Ordinal);
            bool IsPipeline(string path) => configuredPipelines.Contains(path) || TechnologyAnalysis.IsPipelineYaml(path);
            if (ordered.Any(IsPipeline))
                pipelineType |= PipelineType.Yaml;
            kubernetes.UnionWith(ordered.Where(TechnologyAnalysis.IsKubernetesConfig));
            var deploymentFiles = ordered.Where(path => IsPipeline(path)
                || TechnologyAnalysis.IsKubernetesManifestCandidate(path) && !TechnologyAnalysis.IsKubernetesConfig(path)).ToArray();
            incomplete |= deploymentFiles.Length > settings.MaxOtherManifestsPerRepository;
            foreach (var path in deploymentFiles.Take(settings.MaxOtherManifestsPerRepository))
            {
                if (await ReadManifest(repo, path, settings.MaxManifestBytes, token) is not { } content)
                {
                    incomplete = true;
                    continue;
                }
                if (TechnologyAnalysis.IsKubernetesManifestCandidate(path) && TechnologyAnalysis.IsKubernetesManifest(content))
                    kubernetes.Add(path);
                if (IsPipeline(path))
                    foreach (var task in TechnologyAnalysis.KubernetesPipelineTasks(content))
                        kubernetes.Add($"{path}: {task}");
            }
        }
        var url = $"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}/_git/{Uri.EscapeDataString(repo.Name)}";
        return new(repo.Id, repo.Name, url, branching,
            frameworks.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value, settings, today)).ToArray(),
            sdks.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value, settings, today)).ToArray(),
            images.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value[(value.IndexOf(':') + 1)..], settings, today)).ToArray(),
            angular.OrderBy(version => version.Value).ToArray(), incomplete,
            new(pipelineType, kubernetes.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                definitions.Incomplete || releases.Any(release => release.Incomplete)))
        {
            Technologies = catalog.Match(packages)
        };
    }

    private bool IsAngularManifest(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries) is var segments
        && (segments.Length == 1 || segments.SkipLast(1).Any(segment => _settings.FrontendFolders.Contains(segment, StringComparer.OrdinalIgnoreCase)));

    private async Task<string?> ReadManifest(GitRepository repo, string path, int bytes, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(http.Timeout);
        var parameters = ItemVersion(repo.DefaultBranch!);
        parameters["path"] = path;
        parameters["download"] = "true";
        return await TryTechnologyRead(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl($"{RepositoryPath(repo)}/items", parameters));
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > bytes)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var content = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, bytes + 1 - (int)content.Length)),
                timeout.Token)) != 0)
            {
                content.Write(buffer, 0, read);
                if (content.Length > bytes)
                    return null;
            }
            content.Position = 0;
            using var reader = new StreamReader(content, Encoding.UTF8);
            return await reader.ReadToEndAsync(timeout.Token);
        }, token);
    }

    private static async Task<T?> TryTechnologyRead<T>(Func<Task<T>> read, CancellationToken token)
    {
        try { return await read(); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException
            || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return default;
        }
    }

    private sealed record TechnologyRef(string? Name);
}
