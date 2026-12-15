using Dashboard.Metrics;
using Xunit;

namespace Dashboard.Tests;

public sealed class DoraDeploymentsTests
{
    [Fact]
    public void AggregatesFailuresAndFrequencyAndCorrelatesRecoveryAcrossPeriodBoundary()
    {
        var start = new DateTimeOffset(2025, 3, 3, 0, 0, 0, TimeSpan.Zero);
        var query = new MetricsQuery(new(2025, 3, 3), new(2025, 3, 4), Granularity.Week, new HashSet<string> { "api" });
        Deployment Deploy(int hour, int pipeline, bool success = true, string? branch = null, int environment = 1, bool rejected = false) =>
            new("api", start.AddHours(hour), branch, Succeeded: success, PipelineId: pipeline, EnvironmentId: environment, PostDeploymentRejected: rejected);
        SourceData data = new([new("api", "API"), new("other", "Other")], [], [], [],
        [
            Deploy(1, 1), Deploy(2, 1, branch: "refs/heads/hotfix/recover"),
            Deploy(45, 1, false), Deploy(46, 1, false, rejected: true), Deploy(47, 2), Deploy(49, 1, environment: 2), Deploy(50, 1),
            new("other", start.AddHours(42), Succeeded: false, PipelineId: 1, EnvironmentId: 1)
        ]);

        var metrics = MetricsCalculator.Calculate(data, query);

        Assert.Equal(3, metrics.Totals.Deployments);
        Assert.Equal(1.5, metrics.Totals.DeploymentsPerDay);
        Assert.Equal(25, metrics.Totals.ChangeFailureRate);
        Assert.Equal(4, metrics.Totals.RecoveryHours);
        Assert.Equal(1, metrics.Totals.RecoverySamples);
        Assert.Equal(metrics.Totals, Assert.Single(metrics.Repositories).Values);
        Assert.Equal(metrics.Totals, Assert.Single(metrics.Trend).Values);
    }

    [Fact]
    public void DoesNotReportFailureOrRecoveryWithoutObservations()
    {
        var query = new MetricsQuery(new(2025, 3, 3), new(2025, 3, 3), Granularity.Day, new HashSet<string>());
        SourceData data = new([], [], [], [], [], ProductionEnvironmentFound: false);

        var totals = MetricsCalculator.Calculate(data, query).Totals;

        Assert.Null(totals.DeploymentsPerDay);
        Assert.Null(totals.ChangeFailureRate);
        Assert.Null(totals.RecoveryHours);
        Assert.Equal("Sem dados", DoraDeployments.RecoveryLevel(totals.RecoveryHours));
    }
}
