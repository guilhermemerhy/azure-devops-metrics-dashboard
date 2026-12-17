namespace Dashboard.Metrics;

public enum Granularity { Day, Week, Month }

public sealed record MetricsQuery(DateOnly From, DateOnly To, Granularity Granularity, IReadOnlySet<string> RepositoryIds)
{
    public DateTimeOffset Start => AtMidnight(From);
    public DateTimeOffset End => AtMidnight(To.AddDays(1));
    public bool Contains(DateTimeOffset time) => time >= Start && time < End;
    public bool IncludesAllRepositories => RepositoryIds.Count == 0;
    public bool IncludesRepository(string id) => IncludesAllRepositories || RepositoryIds.Contains(id);
    private static DateTimeOffset AtMidnight(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

public sealed record Repository(string Id, string Name, bool HasFrontend = false, bool FrontendDetectionUnknown = false)
{
    public bool FrontendSelectable => HasFrontend || FrontendDetectionUnknown;
}
public sealed record PullRequest(string RepositoryId, DateTimeOffset Created, DateTimeOffset? Closed, string Status,
    int? LinesChanged = null, string? TargetBranch = null, string? MergeCommit = null, double? LeadTimeHours = null,
    double? ReviewHours = null, double? PickupHours = null, OpenPullRequestDetails? OpenDetails = null,
    CompletedPullRequestDetails? CompletedDetails = null, MetricLayer? Layer = null)
{
    public bool IsCompleted => string.Equals(Status, "completed", StringComparison.OrdinalIgnoreCase);
}
public sealed record OpenPullRequestDetails(int Id, string? Title, string? Author, IReadOnlyList<string> Reviewers, string? Url);
public sealed record PullRequestApprover(string Id, string Name);
public sealed record CompletedPullRequestDetails(int Id, string? Title, string? Author, string? Url, IReadOnlyList<PullRequestApprover> Approvers);
public sealed record Push(string RepositoryId, DateTimeOffset At);
public sealed record BuildRun(string RepositoryId, DateTimeOffset Started, DateTimeOffset Finished, MetricLayer? Layer = null);
public sealed record Deployment(string? RepositoryId, DateTimeOffset Finished, string? SourceBranch = null, string? SourceCommit = null,
    bool Succeeded = true, int? PipelineId = null, int? EnvironmentId = null, DeploymentDetails? Details = null, MetricLayer? Layer = null,
    bool PostDeploymentRejected = false);
public sealed record DeploymentDetails(string? Release, string? Definition, string? Environment, string? Url);

public sealed record SourceData(
    IReadOnlyList<Repository> Repositories,
    IReadOnlyList<PullRequest> PullRequests,
    IReadOnlyList<Push> Pushes,
    IReadOnlyList<BuildRun> Builds,
    IReadOnlyList<Deployment> Deployments,
    bool ProductionEnvironmentFound = true,
    IReadOnlyList<PendingProduction>? PendingProduction = null,
    IReadOnlyList<PendingPostDeployApproval>? PendingPostDeployApprovals = null);

public sealed record PendingPostDeployApproval(string? RepositoryId, MetricLayer Layer, DeploymentDetails Details,
    IReadOnlyList<string> Approvers, DateTimeOffset? WaitingSince)
{
    public TimeSpan? WaitAt(DateTimeOffset now) => WaitingSince is { } since ? (since > now ? TimeSpan.Zero : now - since) : null;
}

public sealed record PendingProduction(string RepositoryId, string Branch, int? CommitCount,
    DateTimeOffset? WaitingSince, DateTimeOffset? LastDeployAt, string? WaitingCommitUrl, bool WaitingSinceMerge = false)
{
    public int? DaysWaiting(DateOnly today) => WaitingSince is { } first
        ? Math.Max(0, today.DayNumber - DateOnly.FromDateTime(first.UtcDateTime).DayNumber) : null;
}

public interface IMetricsSource
{
    Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken);
    Task<SourceData> LoadAsync(MetricsQuery query, CancellationToken cancellationToken);
}

public sealed class AzureDevOpsOptions
{
    public bool DemoMode { get; set; } = true;
    public string Organization { get; set; } = "";
    public string Project { get; set; } = "";
    public string[] ProductionEnvironments { get; set; } = [];
    public string[] ExcludedRepositories { get; set; } = [];
    public int CacheMinutes { get; set; } = 5;
    public int MaxConcurrency { get; set; } = 8;
    public int RefreshMinutes { get; set; } = 5;
    public int PendingPostDeployWarningHours { get; set; } = 24;
    public string[] FrontendFolders { get; set; } = ["Angular"];

    internal HashSet<string> RepositoryExclusions() => ExcludedRepositories
        .Select(value => value.Trim()).Where(value => value.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal void AddRepositoryExclusions(string? values)
    {
        if (values is not null)
            ExcludedRepositories = ExcludedRepositories.Concat(values.Split([',', ';'],
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToArray();
    }
}
