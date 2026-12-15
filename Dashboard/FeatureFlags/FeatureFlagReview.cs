using System.Globalization;
using System.Text.RegularExpressions;

namespace Dashboard.FeatureFlags;

public sealed class FeatureFlagsOptions
{
    public string WorkItemType { get; set; } = "Demand";
    public string[] ClosedStates { get; set; } = [];
    public int DaysThreshold { get; set; } = 15;
    public string[] Teams { get; set; } = [];
}

public sealed record FlagWorkItem(int Id, string Type, string Title, string State, int? ParentId,
    DateTimeOffset? ClosedDate, DateTimeOffset? StateChangeDate, string? Url, string? AssignedTo = null,
    bool HasParentLink = false, string? Tags = null, DateTimeOffset? CreatedAt = null, string? AreaPath = null);

public sealed record FlagCandidate(FlagWorkItem Demand, FlagWorkItem Parent, DateTimeOffset ParentClosedAt, int DaysSinceClosed);

public sealed record FlagReviewItems(IReadOnlyList<FlagWorkItem> Demands, IReadOnlyList<FlagWorkItem> Parents,
    IReadOnlyList<FlagBoard>? Boards = null);

public sealed record FlagBoard(string Id, string Name, IReadOnlyList<FlagBoardArea> AreaPaths)
{
    public bool Matches(string? areaPath) => areaPath is not null && AreaPaths.Any(area =>
        string.Equals(area.Path, areaPath, StringComparison.OrdinalIgnoreCase)
        || (area.IncludeChildren && areaPath.StartsWith(area.Path + "\\", StringComparison.OrdinalIgnoreCase)));
}

public sealed record FlagBoardArea(string Path, bool IncludeChildren);

public interface IFeatureFlagSource
{
    Task<FlagReviewItems> LoadReviewItemsAsync(string workItemType, CancellationToken cancellationToken);
}

public static class FeatureFlagReview
{
    public static IEnumerable<FlagWorkItem> FilterDemands(IEnumerable<FlagWorkItem> demands, IReadOnlyList<FlagBoard>? boards,
        IReadOnlyCollection<string> selectedBoardIds, string? responsible)
    {
        var selected = (boards ?? []).Where(board => selectedBoardIds.Contains(board.Id, StringComparer.Ordinal)).ToArray();
        var term = responsible?.Trim();
        var comparison = CultureInfo.GetCultureInfo("pt-BR").CompareInfo;
        return demands.Where(item => (selected.Length == 0 || selected.Any(board => board.Matches(item.AreaPath)))
            && (string.IsNullOrEmpty(term) || comparison.IndexOf(Assignee(item), term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0));
    }

    public static string Assignee(FlagWorkItem demand) =>
        string.IsNullOrWhiteSpace(demand.AssignedTo) ? "Não atribuído" : demand.AssignedTo;

    private static readonly Regex FlagTitle = new(@"\b(?:feature[\s_-]*flags?|ff)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsFeatureFlag(FlagWorkItem item) => FlagTitle.IsMatch(item.Title)
        || (item.Tags ?? "").Split(';', StringSplitOptions.TrimEntries).Any(tag =>
            FlagTitle.Match(tag) is { Success: true, Index: 0 } match && match.Length == tag.Length);

    private static bool IsOpenFlagDemand(FlagWorkItem demand, FeatureFlagsOptions options, HashSet<string> closedStates) =>
        string.Equals(demand.Type, options.WorkItemType.Trim(), StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(demand.State) && !closedStates.Contains(demand.State.Trim())
        && IsFeatureFlag(demand);

    internal static HashSet<string> ClosedDemandStates(FeatureFlagsOptions options) =>
        options.ClosedStates.Select(state => state.Trim()).Concat(["Closed", "Removed"]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<FlagCandidate> Select(IEnumerable<FlagWorkItem> items, FeatureFlagsOptions options, DateTimeOffset now)
    {
        var byId = items.DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        var closedStates = options.ClosedStates.Select(state => state.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var closedDemandStates = ClosedDemandStates(options);
        var candidates = new List<FlagCandidate>();
        foreach (var demand in byId.Values)
        {
            if (!IsOpenFlagDemand(demand, options, closedDemandStates)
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

    public static IReadOnlyList<FlagWorkItem> SelectOpenWithoutParent(IEnumerable<FlagWorkItem> demands, FeatureFlagsOptions options)
    {
        var closedStates = ClosedDemandStates(options);
        return demands.Where(demand => IsOpenFlagDemand(demand, options, closedStates)
                && demand.ParentId is null && !demand.HasParentLink)
            .DistinctBy(demand => demand.Id)
            .OrderBy(demand => demand.Id)
            .ToArray();
    }
}
