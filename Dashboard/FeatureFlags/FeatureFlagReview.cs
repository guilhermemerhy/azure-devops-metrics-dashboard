namespace Dashboard.FeatureFlags;

public sealed class FeatureFlagsOptions
{
    public string WorkItemType { get; set; } = "Demand";
    public string[] ClosedStates { get; set; } = [];
    public int DaysThreshold { get; set; } = 15;
}

public sealed record FlagWorkItem(int Id, string Type, string Title, string State, int? ParentId,
    DateTimeOffset? ClosedDate, DateTimeOffset? StateChangeDate, string? Url);

public sealed record FlagCandidate(FlagWorkItem Demand, FlagWorkItem Parent, DateTimeOffset ParentClosedAt, int DaysSinceClosed);

public interface IFeatureFlagSource
{
    Task<IReadOnlyList<FlagWorkItem>> LoadReviewItemsAsync(string workItemType, CancellationToken cancellationToken);
}

public static class FeatureFlagReview
{
    public static IReadOnlyList<FlagCandidate> Select(IEnumerable<FlagWorkItem> items, FeatureFlagsOptions options, DateTimeOffset now)
    {
        var byId = items.DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        var closedStates = options.ClosedStates.Select(state => state.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<FlagCandidate>();
        foreach (var demand in byId.Values)
        {
            if (!string.Equals(demand.Type, options.WorkItemType.Trim(), StringComparison.OrdinalIgnoreCase)
                || demand.ParentId is not { } parentId || parentId == demand.Id
                || !byId.TryGetValue(parentId, out var parent) || !closedStates.Contains(parent.State)
                || (parent.ClosedDate ?? parent.StateChangeDate) is not { } closedAt)
                continue;
            var age = now - closedAt;
            if (age > TimeSpan.FromDays(options.DaysThreshold))
                candidates.Add(new(demand, parent, closedAt, (int)age.TotalDays));
        }
        return candidates.OrderBy(candidate => candidate.ParentClosedAt).ThenBy(candidate => candidate.Demand.Id).ToArray();
    }
}
