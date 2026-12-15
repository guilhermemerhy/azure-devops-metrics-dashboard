using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private const int MaxBlobBytes = 1024 * 1024;
    private const int MaxChangedFiles = 500;

    private async Task<MeasuredPull[]> ReadPullChanges(PullRequestDto[] pulls, MetricsQuery query, CancellationToken token)
    {
        var results = new MeasuredPull[pulls.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, pulls.Length),
            Parallelism(token), async (index, ct) =>
            {
                var pr = pulls[index];
                var mergedInPeriod = SameId(pr.Status, "completed") && pr.ClosedDate is { } closed && query.Contains(closed);
                var immutable = SameId(pr.Status, "completed") && pr.LastMergeCommit?.CommitId is { Length: > 0 };
                var changes = (query.Contains(pr.CreationDate) || mergedInPeriod) && pr.SupportsIterations != false
                    ? immutable ? await CacheImmutable(PullKey("paths", pr), () => GetChanges(pr, ct), result => result is not null)
                        : await GetChanges(pr, ct)
                    : null;
                var basic = new PullRequest(pr.Repository.Id, pr.CreationDate, pr.ClosedDate, pr.Status,
                    null,
                    pr.TargetRefName, pr.LastMergeCommit?.CommitId,
                    OpenDetails: SameId(pr.Status, "active") ? GetOpenPullRequestDetails(pr) : null,
                    CompletedDetails: mergedInPeriod ? GetCompletedPullRequestDetails(pr) : null);
                var layers = changes?.Select(change => LayerFor(change)).Distinct().ToArray();
                results[index] = new(pr, basic, changes, layers is { Length: > 0 } ? layers : [MetricLayer.Backend],
                    immutable, mergedInPeriod);
            });
        return results;
    }

    private async Task<int?[]> MeasurePullLines(MeasuredPull[] pulls, CancellationToken token)
    {
        var results = new int?[pulls.Length][];
        await Parallel.ForEachAsync(Enumerable.Range(0, pulls.Length), Parallelism(token), async (index, ct) =>
        {
            var pull = pulls[index];
            var pr = pull.Dto;
            var lines = pull.Changes is not { } changes ? null
                : pull.Immutable ? await CacheImmutable(PullKey("lines", pr), () => MeasureChanges(pr, changes, ct),
                    result => result.Values.All(lines => lines.HasValue))
                : await MeasureChanges(pr, changes, ct);
            results[index] = pull.Layers.Select(layer => lines?.GetValueOrDefault(layer)).ToArray();
        });
        return results.SelectMany(result => result).ToArray();
    }

    private async Task<(double? Review, double? Pickup)?[]> MeasurePullReviews(MeasuredPull[] pulls, CancellationToken token)
    {
        var results = new (double? Review, double? Pickup)?[pulls.Length][];
        await Parallel.ForEachAsync(Enumerable.Range(0, pulls.Length), Parallelism(token), async (index, ct) =>
        {
            var pull = pulls[index];
            var pr = pull.Dto;
            var reviewTimes = !pull.MergedInPeriod ? null
                : pull.Immutable ? await CacheImmutable(PullKey("review", pr), () => GetReviewTimes(pr, ct),
                    result => result.HasValue)
                : await GetReviewTimes(pr, ct);
            results[index] = pull.Layers.Select(_ => reviewTimes).ToArray();
        });
        return results.SelectMany(result => result).ToArray();
    }

    private object PullKey(string kind, PullRequestDto pr) =>
        (kind, OrganizationUrl, pr.Repository.Id, pr.PullRequestId, pr.LastMergeCommit?.CommitId);

    private MetricLayer LayerFor(ChangeDto change) => MetricLayers.ForPath(change.Item?.Path, _settings.FrontendFolders);

    private sealed record MeasuredPull(PullRequestDto Dto, PullRequest Basic, ChangeDto[]? Changes,
        MetricLayer[] Layers, bool Immutable, bool MergedInPeriod);

    private OpenPullRequestDetails GetOpenPullRequestDetails(PullRequestDto pr)
    {
        var reviewers = (pr.Reviewers ?? []).Select(reviewer => reviewer.DisplayName).OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(pr.PullRequestId, pr.Title, pr.CreatedBy?.DisplayName, reviewers, PullRequestUrl(pr));
    }

    private CompletedPullRequestDetails GetCompletedPullRequestDetails(PullRequestDto pr)
    {
        var approvers = (pr.Reviewers ?? []).Where(r => r.Vote is 5 or 10 && r.IsContainer != true
                && !string.IsNullOrWhiteSpace(pr.CreatedBy?.Id) && !string.IsNullOrWhiteSpace(r.Id)
                && !string.IsNullOrWhiteSpace(r.DisplayName) && !SameId(r.Id, pr.CreatedBy.Id))
            .Select(r => new PullRequestApprover(r.Id!, r.DisplayName!)).ToArray();
        return new(pr.PullRequestId, pr.Title, pr.CreatedBy?.DisplayName, PullRequestUrl(pr), approvers);
    }

    private string PullRequestUrl(PullRequestDto pr) =>
        FormattableString.Invariant($"{OrganizationUrl}/{Uri.EscapeDataString(_settings.Project.Trim())}/_git/{Uri.EscapeDataString(pr.Repository.Name)}/pullrequest/{pr.PullRequestId}");

    private async Task<ChangeDto[]?> GetChanges(PullRequestDto pr, CancellationToken token)
    {
        var repositoryPath = $"git/repositories/{Uri.EscapeDataString(pr.Repository.Id)}";
        var iterationsPath = $"{repositoryPath}/pullRequests/{pr.PullRequestId}/iterations";
        try
        {
            var iterations = await http.GetFromJsonAsync<Envelope<IterationDto>>(ApiUrl(iterationsPath, []), token);
            if (iterations?.Value.MaxBy(iteration => iteration.Id) is not { } latest)
                return null;

            var changes = new List<ChangeDto>();
            var skip = 0;
            var top = PageSize;
            while (true)
            {
                var page = await http.GetFromJsonAsync<IterationChangesDto>(ApiUrl($"{iterationsPath}/{latest.Id}/changes", new()
                {
                    ["$compareTo"] = "0",
                    ["$skip"] = skip.ToString(CultureInfo.InvariantCulture),
                    ["$top"] = top.ToString(CultureInfo.InvariantCulture)
                }), token) ?? throw new JsonException("Resposta sem alterações do pull request.");

                foreach (var change in page.ChangeEntries)
                {
                    if (change.Item is not { } item)
                        return null;
                    if (item.IsFolder || item.IsSymLink || item.GitObjectType is "tree" or "commit")
                        continue;
                    if (changes.Count == MaxChangedFiles)
                        return null;
                    changes.Add(change);
                }

                if (page.NextSkip == 0)
                    return changes.ToArray();
                if (page.NextSkip <= skip)
                    throw new JsonException("O Azure DevOps repetiu uma página de alterações.");
                skip = page.NextSkip;
                top = page.NextTop > 0 ? page.NextTop : PageSize;
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            return null;
        }
    }

    private async Task<Dictionary<MetricLayer, int?>> MeasureChanges(PullRequestDto pr, ChangeDto[] changes, CancellationToken token)
    {
        var repositoryPath = $"git/repositories/{Uri.EscapeDataString(pr.Repository.Id)}";
        var totals = new Dictionary<MetricLayer, int?>();
        foreach (var change in changes)
        {
            var layer = LayerFor(change);
            var current = totals.GetValueOrDefault(layer, 0);
            if (current is not null)
                totals[layer] = current + await MeasureFile(change, change.Item!);
        }
        if (changes.Length == 0)
            totals[MetricLayer.Backend] = 0;
        return totals;

        async Task<int?> MeasureFile(ChangeDto change, ChangeItemDto item)
        {
            var changeTypes = change.ChangeType.Split(',', StringSplitOptions.TrimEntries);
            var isAdd = changeTypes.Contains("add", StringComparer.OrdinalIgnoreCase);
            var isDelete = changeTypes.Contains("delete", StringComparer.OrdinalIgnoreCase);
            var oldId = isAdd ? null : item.OriginalObjectId ?? (isDelete ? item.ObjectId : null);
            var newId = isDelete ? null : item.ObjectId;
            if ((!isAdd && string.IsNullOrEmpty(oldId)) || (!isDelete && string.IsNullOrEmpty(newId)))
                return null;
            if (oldId == newId)
                return 0;

            try
            {
                var oldBlob = await GetBlob(repositoryPath, oldId, null, token);
                var newBlob = await GetBlob(repositoryPath, newId, pr.ForkSource?.Repository?.Id, token);
                if (oldBlob.Kind == BlobKind.Binary || newBlob.Kind == BlobKind.Binary)
                    return 0;
                return oldBlob.Kind == BlobKind.TooLarge || newBlob.Kind == BlobKind.TooLarge
                    ? null : LineDiff.Count(oldBlob.Lines, newBlob.Lines);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                return null;
            }
        }
    }

    private async Task<BlobContents> GetBlob(string repositoryPath, string? objectId, string? forkId, CancellationToken token)
    {
        if (objectId is null)
            return new(BlobKind.Text, []);
        var suffix = $"/blobs/{Uri.EscapeDataString(objectId)}";
        using var primary = await ReadBlobResponse(repositoryPath + suffix, token);
        if (primary.StatusCode == HttpStatusCode.NotFound && forkId is not null)
        {
            using var fork = await ReadBlobResponse($"git/repositories/{Uri.EscapeDataString(forkId)}" + suffix, token);
            return await Decode(fork, token);
        }
        return await Decode(primary, token);
    }

    private async Task<HttpResponseMessage> ReadBlobResponse(string path, CancellationToken token) =>
        await http.GetAsync(ApiUrl(path, new() { ["$format"] = "octetstream" }), HttpCompletionOption.ResponseHeadersRead, token);

    private static async Task<BlobContents> Decode(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxBlobBytes)
            return new(BlobKind.TooLarge, []);
        var bytes = new byte[MaxBlobBytes + 1];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: timeout.Token);
        if (length > MaxBlobBytes)
            return new(BlobKind.TooLarge, []);

        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes, 0, length),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            if (text.Contains('\0') || text.StartsWith("version https://git-lfs.github.com/spec/v1\n", StringComparison.Ordinal))
                return new(BlobKind.Binary, []);
            var lines = new List<string>();
            using var lineReader = new StringReader(text);
            while (lineReader.ReadLine() is { } line)
                lines.Add(line);
            return new(BlobKind.Text, lines.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return new(BlobKind.Binary, []);
        }
    }

    private enum BlobKind { Text, Binary, TooLarge }
    private sealed record BlobContents(BlobKind Kind, string[] Lines);
    private sealed record IterationDto(int Id);
    private sealed record IterationChangesDto(ChangeDto[] ChangeEntries, int NextSkip, int NextTop);
    private sealed record ChangeDto(ChangeItemDto? Item, string ChangeType);
    private sealed record ChangeItemDto(string? ObjectId, string? OriginalObjectId, string? GitObjectType, bool IsFolder, bool IsSymLink, string? Path);
}
