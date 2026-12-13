namespace Dashboard.Metrics;

public sealed class DemoMetricsSource(TimeProvider clock) : IMetricsSource
{
    private static readonly Repository[] Repositories =
    [
        new("commerce-api", "commerce-api"), new("web-storefront", "web-storefront"),
        new("payments-service", "payments-service"), new("infra-platform", "infra-platform"),
        new("shared-libs", "shared-libs"), new("data-pipelines", "data-pipelines")
    ];

    public Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Repository>>(Repositories);

    public Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var prs = new List<PullRequest>();
        var pushes = new List<Push>();
        var builds = new List<BuildRun>();
        var deployments = new List<Deployment>();

        for (var day = query.Start.AddDays(-5); day < query.End && day <= today; day = day.AddDays(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ordinal = DateOnly.FromDateTime(day.UtcDateTime).DayNumber;
            var random = new Random(ordinal);
            var weekday = day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            for (var index = 0; index < Repositories.Length; index++)
            {
                var repo = Repositories[index].Id;
                var intensity = weekday ? random.Next(3, 10) : random.Next(0, 4);
                var activity = Math.Max(0, intensity - index);
                for (var i = 0; i < activity && day.AddHours(8 + i) <= now; i++)
                    pushes.Add(new(repo, day.AddHours(8 + i)));
                var prCount = (activity + random.Next(0, 3)) / 3;
                for (var i = 0; i < prCount; i++)
                {
                    var created = day.AddHours(9 + i);
                    var closed = created.AddHours(random.Next(4, 95));
                    var outcome = random.Next(10);
                    var open = outcome == 0 || closed > now;
                    if (created <= now)
                    {
                        var detail = new Random(ordinal * 127 + index * 11 + i);
                        var branch = detail.Next(10) switch { 0 => "refs/heads/develop", 1 => "refs/heads/master", _ => "refs/heads/main" };
                        var leadTime = detail.Next(2, 54);
                        var review = Math.Min((closed - created).TotalHours, detail.Next(2, 40));
                        var completed = !open && outcome != 1;
                        prs.Add(new(repo, created, open ? null : closed, open ? "active" : completed ? "completed" : "abandoned",
                            detail.Next(8, 520), branch, LeadTimeHours: completed && DoraLeadTime.IsProductionBranch(branch)
                                && closed.AddHours(leadTime) <= now ? leadTime : null, ReviewHours: completed ? review : null));
                    }
                }
                for (var i = 0; i < (activity + 1) / 2; i++)
                {
                    var start = day.AddHours(8 + i);
                    var finish = start.AddMinutes(random.Next(4 + index, 14 + index * 2));
                    if (finish <= now)
                        builds.Add(new(repo, start, finish));
                }
                if (weekday && activity > 0 && random.Next(7) < 2 && day.AddHours(15) <= now)
                    deployments.Add(new(repo, day.AddHours(15)));
            }
        }
        return Task.FromResult(new SourceData(Repositories, prs, pushes, builds, deployments));
    }
}
