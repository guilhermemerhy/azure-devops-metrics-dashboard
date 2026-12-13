using System.Globalization;

namespace Dashboard.Metrics;

public sealed class PullRequestGoalOptions
{
    public int SizeLines { get; set; } = 400;
    public double ReviewHours { get; set; } = 24;
    public double LifecycleHours { get; set; } = 48;
    public double PickupHours { get; set; } = 12;
}

public sealed record GoalPeriod(string Label, string Period, int Merged, int Met, int Missed, int Unknown, double? Average);
public sealed record PullRequestGoal(string Key, string Title, string Target, string Unit, double? PercentMet, int Measured,
    int Merged, IReadOnlyList<GoalPeriod> Periods);

public static class PullRequestGoals
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    public static IReadOnlyList<PullRequestGoal> Calculate(SourceData data, MetricsQuery query, PullRequestGoalOptions options)
    {
        var buckets = data.PullRequests.Where(pr => pr.IsCompleted && query.IncludesRepository(pr.RepositoryId)
                && pr.Closed is { } closed && closed >= pr.Created && query.Contains(closed))
            .ToLookup(pr => MetricsCalculator.Bucket(DateOnly.FromDateTime(pr.Closed!.Value.UtcDateTime), query.Granularity));

        PullRequestGoal Goal(string key, string title, string target, string unit, Func<PullRequest, double?> measure, Func<double, bool> met)
        {
            var periods = new List<GoalPeriod>();
            for (var start = MetricsCalculator.Bucket(query.From, query.Granularity);
                start <= query.To; start = MetricsCalculator.Next(start, query.Granularity))
            {
                var end = MetricsCalculator.Next(start, query.Granularity).AddDays(-1);
                var rows = buckets[start];
                var values = rows.Select(measure).OfType<double>().ToArray();
                var success = values.Count(met);
                var merged = rows.Count();
                periods.Add(new(Label(start, query.Granularity),
                    Range(start < query.From ? query.From : start, end > query.To ? query.To : end),
                    merged, success, values.Length - success, merged - values.Length,
                    values.Length == 0 ? null : values.Average()));
            }
            var measured = periods.Sum(p => p.Met + p.Missed);
            return new(key, title, target, unit, measured == 0 ? null : 100d * periods.Sum(p => p.Met) / measured,
                measured, periods.Sum(p => p.Merged), periods);
        }

        return
        [
            Goal("size", "PR Size", $"Mesclar com até {options.SizeLines:N0} linhas alteradas.", "linhas",
                pr => pr.LinesChanged, lines => lines <= options.SizeLines),
            Goal("review", "PR Review Time", $"Concluir a revisão em menos de {options.ReviewHours:0.##} horas.", "h",
                pr => pr.ReviewHours, hours => hours < options.ReviewHours),
            Goal("lifecycle", "PR Lifecycle", $"Mesclar em menos de {options.LifecycleHours:0.##} horas após a criação.", "h",
                pr => (pr.Closed!.Value - pr.Created).TotalHours, hours => hours < options.LifecycleHours),
            Goal("pickup", "PR Pickup Time", $"Receber a primeira interação em menos de {options.PickupHours:0.##} horas.", "h",
                pr => pr.PickupHours, hours => hours < options.PickupHours)
        ];
    }

    private static string Label(DateOnly start, Granularity grouping) => grouping switch
    {
        Granularity.Week => $"Sem. {ISOWeek.GetWeekOfYear(start.ToDateTime(TimeOnly.MinValue))}",
        Granularity.Month => start.ToString("MMM/yy", Portuguese).Replace(".", ""),
        _ => start.ToString("dd/MM", Portuguese)
    };

    private static string Range(DateOnly start, DateOnly end)
    {
        var last = end.ToString("dd/MM/yyyy", Portuguese);
        return start == end ? last : $"{start.ToString("dd/MM/yyyy", Portuguese)} – {last}";
    }
}
