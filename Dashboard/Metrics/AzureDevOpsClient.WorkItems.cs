using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Dashboard.FeatureFlags;
using Microsoft.Extensions.Caching.Memory;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient : IFeatureFlagSource
{
    private const int WorkItemPageSize = 2000;
    private const int WorkItemBatchSize = 200;

    public async Task<FlagReviewItems> LoadReviewItemsAsync(string workItemType, CancellationToken cancellationToken)
    {
        var escapedType = workItemType.Trim().Replace("'", "''", StringComparison.Ordinal);
        var demands = new List<FlagWorkItem>();
        var rules = flagOptions?.Value ?? new FeatureFlagsOptions { WorkItemType = workItemType };
        var boards = LoadFlagBoards(rules, cancellationToken);
        var wiql = ApiUrl("wit/wiql", new() { ["$top"] = WorkItemPageSize.ToString(CultureInfo.InvariantCulture) });
        var lastId = 0;

        while (true)
        {
            var statement = FormattableString.Invariant($"SELECT [System.Id] FROM WorkItems WHERE [System.TeamProject] = @project AND [System.WorkItemType] = '{escapedType}' AND [System.Id] > {lastId} ORDER BY [System.Id] ASC");
            var page = await PostJson<WorkItemQueryDto>(wiql, new { query = statement }, cancellationToken);
            var references = page.WorkItems ?? [];
            var ids = references.OfType<WorkItemReference>().Select(item => item.Id).ToArray();
            if (ids.Length == 0)
                break;
            var next = ids.Max();
            if (next <= lastId)
                throw new JsonException("O Azure DevOps repetiu uma página de work items.");
            demands.AddRange((await ReadWorkItems(ids, cancellationToken)).Where(FeatureFlagReview.IsFeatureFlag));
            if (references.Length < WorkItemPageSize)
                break;
            lastId = next;
        }

        var knownIds = demands.Select(item => item.Id).ToHashSet();
        var closed = FeatureFlagReview.ClosedDemandStates(rules);
        var linkedIds = demands.Where(item => !string.IsNullOrWhiteSpace(item.State) && !closed.Contains(item.State.Trim()))
            .SelectMany(item => item.ReferenceIds).OfType<int>()
            .Where(id => !knownIds.Contains(id)).Distinct();
        var linkedItems = new System.Collections.Concurrent.ConcurrentBag<FlagWorkItem>();
        object LinkedKey(int id) => ("flag-linked-item", OrganizationUrl, id);
        var missing = new List<int>();
        foreach (var id in linkedIds)
        {
            if (cache is not null && cache.TryGetValue<FlagWorkItem>(LinkedKey(id), out var cached) && cached is not null)
                linkedItems.Add(cached);
            else
                missing.Add(id);
        }
        await Parallel.ForEachAsync(missing.Chunk(WorkItemBatchSize), Parallelism(cancellationToken), async (batch, token) =>
        {
            foreach (var linked in await ReadWorkItems(batch, token))
            {
                if (_settings.CacheMinutes > 0)
                    cache?.Set(LinkedKey(linked.Id), linked, TimeSpan.FromMinutes(_settings.CacheMinutes));
                linkedItems.Add(linked);
            }
        });
        return new(demands, linkedItems.ToArray(), await boards);
    }

    private async Task<List<FlagWorkItem>> ReadWorkItems(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        var result = new List<FlagWorkItem>();
        var url = ApiUrl("wit/workitemsbatch", [], includeProject: false);
        foreach (var batch in ids.Chunk(WorkItemBatchSize))
        {
            var payload = new Dictionary<string, object>
            {
                ["ids"] = batch,
                ["$expand"] = "Relations",
                ["errorPolicy"] = "omit"
            };
            var response = await PostJson<Envelope<WorkItemDto>>(url, payload, cancellationToken);
            result.AddRange((response.Value ?? []).OfType<WorkItemDto>().Where(item => item.Fields is not null).Select(ToWorkItem));
        }
        return result;
    }

    private async Task<T> PostJson<T>(string url, object payload, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(url, payload, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken)
            ?? throw new JsonException("O Azure DevOps não retornou os work items.");
    }

    private FlagWorkItem ToWorkItem(WorkItemDto dto)
    {
        var fields = dto.Fields ?? [];
        string? Text(string name) => fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        DateTimeOffset? Date(string name) => fields.TryGetValue(name, out var value)
            && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var date) ? date : null;
        int? parent = fields.TryGetValue("System.Parent", out var item) && item.ValueKind == JsonValueKind.Number
            && item.TryGetInt32(out var id) ? id : null;
        var parentLink = dto.Relations?.FirstOrDefault(relation => relation?.Rel == "System.LinkTypes.Hierarchy-Reverse");
        parent ??= RelationId(parentLink);
        var related = dto.Relations?.Where(relation => relation?.Rel == "System.LinkTypes.Related")
            .Select(RelationId).Distinct().ToArray();
        string? assignedTo = null;
        if (fields.TryGetValue("System.AssignedTo", out var identity) && identity.ValueKind == JsonValueKind.Object
            && identity.TryGetProperty("displayName", out var displayName) && displayName.ValueKind == JsonValueKind.String)
            assignedTo = displayName.GetString();
        var project = Uri.EscapeDataString(Text("System.TeamProject") ?? _settings.Project.Trim());
        return new(dto.Id, Text("System.WorkItemType") ?? "", Text("System.Title") ?? "", Text("System.State") ?? "",
            parent, Date("Microsoft.VSTS.Common.ClosedDate"), Date("Microsoft.VSTS.Common.StateChangeDate"),
            $"{OrganizationUrl}/{project}/_workitems/edit/{dto.Id}", assignedTo, parentLink is not null, Text("System.Tags"),
            Date("System.CreatedDate"), Text("System.AreaPath"), Text("System.Description"), related);

        static int? RelationId(WorkItemRelation? relation) =>
            Uri.TryCreate(relation?.Url, UriKind.Absolute, out var url)
            && int.TryParse(url.Segments.LastOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && id > 0 ? id : null;
    }

    private sealed record WorkItemReference(int Id);
    private sealed record WorkItemQueryDto(WorkItemReference?[]? WorkItems);
    private sealed record WorkItemRelation(string Rel, string? Url);
    private sealed record WorkItemDto(int Id, Dictionary<string, JsonElement>? Fields, WorkItemRelation?[]? Relations);
}
