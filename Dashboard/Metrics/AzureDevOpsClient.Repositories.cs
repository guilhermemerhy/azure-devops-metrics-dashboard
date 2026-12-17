using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private async Task<bool?[]> DetectFrontend(GitRepository[] repositories, CancellationToken cancellationToken)
    {
        var result = new bool?[repositories.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, repositories.Length), Parallelism(cancellationToken),
            async (index, token) => result[index] = await HasFrontendFolder(repositories[index], token));
        return result;
    }

    private async Task<bool?> HasFrontendFolder(GitRepository repository, CancellationToken token)
    {
        if (repository.DefaultBranch is not { Length: > 0 } branch)
            return null;
        var key = ("frontend-folder", OrganizationUrl, repository.Id, branch);
        if (cache is not null && cache.TryGetValue<bool>(key, out var cached))
            return cached;

        if (await LoadRepositoryItems(repository, token) is not { } files)
            return null;
        var found = files.Any(item => item.Folder
            && item.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is { } name
            && _settings.FrontendFolders.Contains(name, StringComparer.OrdinalIgnoreCase));
        cache?.Set(key, found, TimeSpan.FromHours(6));
        return found;
    }

    private async Task<RepositoryItem[]?> LoadRepositoryItems(GitRepository repository, CancellationToken token)
    {
        if (repository.DefaultBranch is not { Length: > 0 } branch)
            return null;
        var key = ("repository-items", OrganizationUrl, repository.Id, branch);
        if (cache?.TryGetValue<RepositoryItem[]>(key, out var cached) == true)
            return cached;

        var parameters = ItemVersion(branch);
        parameters["scopePath"] = "/";
        parameters["recursionLevel"] = "Full";
        parameters["includeContentMetadata"] = "false";
        try
        {
            using var response = await http.GetAsync(ApiUrl($"{RepositoryPath(repository)}/items", parameters), token);
            if (!response.IsSuccessStatusCode)
                return null;
            var listing = await response.Content.ReadFromJsonAsync<Envelope<GitItem>>(cancellationToken: token);
            if (listing?.Value is not { } files)
                return null;
            var entries = files.Where(item => !string.IsNullOrEmpty(item.Path))
                .Select(item => new RepositoryItem(item.Path!, item.IsFolder || SameId(item.GitObjectType, "tree"))).ToArray();
            cache?.Set(key, entries, TimeSpan.FromMinutes(10));
            return entries;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private static string RepositoryPath(GitRepository repo) => $"git/repositories/{Uri.EscapeDataString(repo.Id)}";

    private static Dictionary<string, string?> ItemVersion(string branch) => new()
    {
        ["versionDescriptor.versionType"] = "branch",
        ["versionDescriptor.version"] = TechnologyAnalysis.BranchName(branch)
    };

    private sealed record RepositoryItem(string Path, bool Folder);
    private sealed record GitItem(string? Path, string? GitObjectType, bool IsFolder);
}
