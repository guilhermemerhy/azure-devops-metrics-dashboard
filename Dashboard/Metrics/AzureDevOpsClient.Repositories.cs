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

        const string prefix = "refs/heads/";
        var url = ApiUrl($"git/repositories/{Uri.EscapeDataString(repository.Id)}/items", new()
        {
            ["scopePath"] = "/",
            ["recursionLevel"] = "Full",
            ["includeContentMetadata"] = "false",
            ["versionDescriptor.versionType"] = "branch",
            ["versionDescriptor.version"] = branch.StartsWith(prefix, StringComparison.Ordinal) ? branch[prefix.Length..] : branch
        });
        try
        {
            using var response = await http.GetAsync(url, token);
            if (!response.IsSuccessStatusCode)
                return null;
            var listing = await response.Content.ReadFromJsonAsync<Envelope<GitItem>>(cancellationToken: token);
            if (listing?.Value is not { } files)
                return null;
            var found = files.Any(item => (item.IsFolder || SameId(item.GitObjectType, "tree"))
                && item.Path?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is { } name
                && _settings.FrontendFolders.Contains(name, StringComparer.OrdinalIgnoreCase));
            cache?.Set(key, found, TimeSpan.FromHours(6));
            return found;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private sealed record GitItem(string? Path, string? GitObjectType, bool IsFolder);
}
