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

        var rows = new RepositoryTechnology[repositories.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, repositories.Length), Parallelism(token), async (index, ct) =>
        {
            var repo = repositories[index];
            var refs = await TryTechnologyRead(() => ReadPages<TechnologyRef>($"{RepositoryPath(repo)}/refs",
                new() { ["filter"] = "heads/" }, PageKind.Token, ct), ct);
            var branching = TechnologyAnalysis.Branching(repo.DefaultBranch, refs?.Select(row => row.Name).OfType<string>(),
                merges is null ? null : merges.GetValueOrDefault(repo.Id) ?? [], settings);
            rows[index] = await LoadTechnologyManifests(repo, branching, settings, DateOnly.FromDateTime(now.UtcDateTime), ct);
        });
        return rows;
    }

    private async Task<RepositoryTechnology> LoadTechnologyManifests(GitRepository repo, BranchingSignals branching,
        TechnologyOptions settings, DateOnly today, CancellationToken token)
    {
        var frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sdks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var angular = new HashSet<TechnologyVersion>();
        var files = await LoadRepositoryItems(repo, token);
        var incomplete = files is null;
        if (files is not null)
        {
            var paths = files.Where(item => !item.Folder).Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
            var ordered = paths.OrderBy(path => path.Count(character => character == '/')).ThenBy(path => path, StringComparer.Ordinal).ToArray();
            var projects = ordered.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();
            var manifests = ordered.Where(path => Path.GetFileName(path) is var name
                && (SameId(name, "global.json") || SameId(name, "Directory.Build.props")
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
                        if (TechnologyAnalysis.AngularRange(content) is not { } range)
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
                        frameworks.UnionWith(TechnologyAnalysis.Frameworks(content));
                }
                catch (Exception ex) when (ex is JsonException or XmlException)
                {
                    incomplete = true;
                }
            }
        }
        var url = $"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}/_git/{Uri.EscapeDataString(repo.Name)}";
        return new(repo.Id, repo.Name, url, branching,
            frameworks.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value, settings, today)).ToArray(),
            sdks.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value, settings, today)).ToArray(),
            images.Order().Select(value => TechnologyAnalysis.DotNetVersion(value, value[(value.IndexOf(':') + 1)..], settings, today)).ToArray(),
            angular.OrderBy(version => version.Value).ToArray(), incomplete);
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
