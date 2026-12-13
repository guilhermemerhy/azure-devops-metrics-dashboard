using System.Globalization;

namespace Dashboard.Metrics;

public sealed record MetricValues(int Opened, double? AverageOpenHours, int Pushes, double? AverageBuildMinutes,
    int Completed, int Deployments, double? AverageLinesChanged = null, int MeasuredPullRequests = 0,
    double? MedianLeadTimeHours = null, double? AverageLeadTimeHours = null, int DeployedPullRequests = 0,
    double? DeploymentsPerDay = null, double? ChangeFailureRate = null, double? RecoveryHours = null,
    double? AveragePickupHours = null, int RecoverySamples = 0);
public sealed record RepositoryMetrics(Repository Repository, MetricValues Values);
public sealed record TrendPoint(DateOnly StartsOn, string Label, MetricValues Values);
public sealed record DashboardMetrics(MetricValues Totals, IReadOnlyList<RepositoryMetrics> Repositories,
    IReadOnlyList<RepositoryMetrics> ActivityRanking, IReadOnlyList<TrendPoint> Trend, int UnmappedDeployments);

public static class MetricsCalculator
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    public static DashboardMetrics Calculate(SourceData data, MetricsQuery query, IEnumerable<string>? remediationBranchPrefixes = null)
    {
        var totals = new Accumulator();
        var repositories = data.Repositories
            .Where(r => query.IncludesRepository(r.Id))
            .OrderBy(r => r.Name, Portuguese.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase)).ToArray();
        var byRepository = repositories.ToDictionary(r => r.Id, _ => new Accumulator(), StringComparer.OrdinalIgnoreCase);
        var byPeriod = new SortedDictionary<DateOnly, Accumulator>();
        for (var start = Bucket(query.From, query.Granularity); start <= query.To; start = Next(start, query.Granularity))
            byPeriod.Add(start, new Accumulator());

        var unmappedDeployments = 0;

        void Record(string? repositoryId, DateTimeOffset at, Action<Accumulator> add, bool allowUnmapped = false)
        {
            byRepository.TryGetValue(repositoryId ?? "", out var repo);
            if ((repo is null && (!allowUnmapped || !query.IncludesAllRepositories)) || !query.Contains(at))
                return;

            var start = Bucket(DateOnly.FromDateTime(at.UtcDateTime), query.Granularity);
            add(totals);
            add(byPeriod[start]);
            if (repo is not null)
                add(repo);
        }

        foreach (var pr in data.PullRequests)
        {
            Record(pr.RepositoryId, pr.Created, set => set.Open(pr.LinesChanged));
            if (pr.Closed is not { } closed || closed < pr.Created)
                continue;
            var completed = pr.IsCompleted;
            var abandoned = string.Equals(pr.Status, "abandoned", StringComparison.OrdinalIgnoreCase);
            if (completed || abandoned)
                Record(pr.RepositoryId, closed, set => set.Close((closed - pr.Created).TotalHours, completed));
            if (completed && DoraLeadTime.IsProductionBranch(pr.TargetBranch) && pr.LeadTimeHours is >= 0 and var hours)
                Record(pr.RepositoryId, closed, set => set.LeadTime(hours));
            if (completed && pr.PickupHours is >= 0 and var pickup)
                Record(pr.RepositoryId, closed, set => set.Pickup(pickup));
        }

        foreach (var push in data.Pushes)
            Record(push.RepositoryId, push.At, set => set.Pushes++);
        foreach (var build in data.Builds)
            if (build.Finished >= build.Started)
                Record(build.RepositoryId, build.Finished, set => set.Build((build.Finished - build.Started).TotalMinutes));
        foreach (var sample in DoraDeployments.Measure(data.Deployments, remediationBranchPrefixes ?? []))
        {
            var deploy = sample.Deployment;
            if (data.ProductionEnvironmentFound && deploy.Succeeded && query.IncludesAllRepositories && query.Contains(deploy.Finished)
                && (deploy.RepositoryId is null || !byRepository.ContainsKey(deploy.RepositoryId)))
                unmappedDeployments++;
            Record(deploy.RepositoryId, deploy.Finished, set => set.Deploy(sample), allowUnmapped: true);
        }

        var days = query.To.DayNumber - query.From.DayNumber + 1;
        MetricValues Values(Accumulator set, int periodDays) => set.Values(periodDays, data.ProductionEnvironmentFound);
        var rows = repositories.Select(r => new RepositoryMetrics(r, Values(byRepository[r.Id], days))).ToArray();
        return new DashboardMetrics(Values(totals, days), rows,
            rows.Where(r => r.Values.Pushes > 0).OrderByDescending(r => r.Values.Pushes).ToArray(),
            byPeriod.Select(p => new TrendPoint(p.Key, Format(p.Key, query.Granularity), Values(p.Value,
                Math.Min(Next(p.Key, query.Granularity).DayNumber, query.To.DayNumber + 1)
                - Math.Max(p.Key.DayNumber, query.From.DayNumber)))).ToArray(),
            unmappedDeployments);
    }

    internal static DateOnly Bucket(DateOnly date, Granularity granularity) => granularity switch
    {
        Granularity.Week => date.AddDays(-((int)date.DayOfWeek + 6) % 7),
        Granularity.Month => new DateOnly(date.Year, date.Month, 1),
        _ => date
    };

    internal static DateOnly Next(DateOnly date, Granularity granularity) => granularity switch
    {
        Granularity.Week => date.AddDays(7),
        Granularity.Month => date.AddMonths(1),
        _ => date.AddDays(1)
    };

    private static string Format(DateOnly date, Granularity granularity) =>
        date.ToString(granularity == Granularity.Month ? "MMM/yy" : "dd MMM", Portuguese).Replace(".", "");

    private sealed class Accumulator
    {
        private double _openHours, _buildMinutes;
        private int _closed, _builds;
        private long _changedLines;
        private int _opened, _measured;
        private readonly List<double> _leadTimes = [];
        private int _deploymentAttempts, _failedChanges, _recoverySamples, _pickupSamples;
        private double _recoveryHours, _pickupHours;
        public int Pushes, Completed, Deployments;

        public void Deploy(DoraDeployments.Sample sample)
        {
            _deploymentAttempts++;
            if (sample.Deployment.Succeeded)
                Deployments++;
            if (sample.CausedFailure)
                _failedChanges++;
            if (sample.RecoveryHours is { } hours)
            {
                _recoveryHours += hours;
                _recoverySamples++;
            }
        }

        public void Open(int? changedLines)
        {
            _opened++;
            if (changedLines is { } count)
            {
                _changedLines += count;
                _measured++;
            }
        }

        public void Close(double hours, bool completed)
        {
            _openHours += hours;
            _closed++;
            if (completed)
                Completed++;
        }

        public void Build(double minutes)
        {
            _buildMinutes += minutes;
            _builds++;
        }

        public void LeadTime(double hours) => _leadTimes.Add(hours);

        public void Pickup(double hours)
        {
            _pickupHours += hours;
            _pickupSamples++;
        }

        public MetricValues Values(int days, bool productionAvailable)
        {
            _leadTimes.Sort();
            var count = _leadTimes.Count;
            double? median = count == 0 ? null : (_leadTimes[(count - 1) / 2] + _leadTimes[count / 2]) / 2;
            return new(_opened, _closed == 0 ? null : _openHours / _closed,
                Pushes, _builds == 0 ? null : _buildMinutes / _builds, Completed, Deployments,
                _measured == 0 ? null : (double)_changedLines / _measured, _measured, median,
                count == 0 ? null : _leadTimes.Average(), count,
                productionAvailable ? Deployments / (double)days : null,
                !productionAvailable || _deploymentAttempts == 0 ? null : 100d * _failedChanges / _deploymentAttempts,
                !productionAvailable || _recoverySamples == 0 ? null : _recoveryHours / _recoverySamples,
                _pickupSamples == 0 ? null : _pickupHours / _pickupSamples, _recoverySamples);
        }
    }
}
