using Dashboard.Metrics;

namespace Dashboard.FeatureFlags;

public sealed record FlagDebtPeriod(DateOnly Start, int Created, int Removed, int Balance);

public sealed record FlagDebt(int Active, double? AverageAge, FlagWorkItem? Oldest, int? OldestAge, int Queued,
    IReadOnlyList<FlagDebtPeriod> Trend)
{
    public static int? Age(FlagWorkItem item, DateTimeOffset now) =>
        item.CreatedAt is { } created && created <= now ? (int)(now - created).TotalDays : null;

    public static FlagDebt Calculate(IEnumerable<FlagWorkItem> demands, FeatureFlagsOptions rules, int queued, DateTimeOffset now)
    {
        var closed = FeatureFlagReview.ClosedDemandStates(rules);
        var flags = demands.Where(flag => string.Equals(flag.Type, rules.WorkItemType.Trim(), StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(flag.State) && FeatureFlagReview.IsFeatureFlag(flag)).DistinctBy(flag => flag.Id).ToArray();
        var active = flags.Where(flag => !closed.Contains(flag.State.Trim())).ToArray();
        var dated = active.Where(flag => Age(flag, now).HasValue).OrderBy(flag => flag.CreatedAt).ThenBy(flag => flag.Id).ToArray();
        var oldest = dated.FirstOrDefault();
        var week = MetricsCalculator.Bucket(Day(now), Granularity.Week);
        var first = week.AddDays(-77);
        var creation = new Dictionary<DateOnly, int>();
        var removal = new Dictionary<DateOnly, int>();
        var balance = 0;
        foreach (var flag in flags)
        {
            if (flag.CreatedAt is not { } created || created > now)
                continue;
            Record(created, creation, 1);
            var state = flag.State.Trim();
            var removed = state.Equals("Removed", StringComparison.OrdinalIgnoreCase)
                ? flag.StateChangeDate ?? flag.ClosedDate : flag.ClosedDate ?? flag.StateChangeDate;
            if (closed.Contains(state) && removed is { } at && at >= created && at <= now)
                Record(at, removal, -1);
        }
        var trend = new List<FlagDebtPeriod>();
        for (var start = first; start <= week; start = start.AddDays(7))
        {
            var created = creation.GetValueOrDefault(start);
            var removed = removal.GetValueOrDefault(start);
            balance += created - removed;
            trend.Add(new(start, created, removed, balance));
        }
        return new(active.Length, dated.Length == 0 ? null : dated.Average(flag => (now - flag.CreatedAt!.Value).TotalDays),
            oldest, oldest is null ? null : Age(oldest, now), queued, trend);

        void Record(DateTimeOffset date, Dictionary<DateOnly, int> counts, int direction)
        {
            var bucket = MetricsCalculator.Bucket(Day(date), Granularity.Week);
            if (bucket < first)
                balance += direction;
            else
                counts[bucket] = counts.GetValueOrDefault(bucket) + 1;
        }
        static DateOnly Day(DateTimeOffset date) => DateOnly.FromDateTime(date.UtcDateTime);
    }
}
