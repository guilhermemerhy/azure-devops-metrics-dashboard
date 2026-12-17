using Microsoft.Extensions.Options;

namespace Dashboard.Metrics;

public sealed class DemoMetricsSource(TimeProvider clock, IOptions<AzureDevOpsOptions> options) : IMetricsSource
{
    private static readonly Repository[] Repositories =
    [
        new("commerce", "commerce", HasFrontend: true), new("catalogo", "catalogo", HasFrontend: true),
        new("portal", "portal", HasFrontend: true), new("infra-platform", "infra-platform"),
        new("shared-libs", "shared-libs"), new("data-pipelines", "data-pipelines")
    ];
    private static readonly string[] OpenTitles =
    [
        "Validar cupons no checkout", "Melhorar a busca no catálogo", "Ajustar a navegação do portal",
        "Revisar limites da infraestrutura", "Atualizar bibliotecas de autenticação", "Corrigir carga incremental"
    ];
    private static readonly string[] Authors = ["Ana Ribeiro", "Bruno Costa", "Camila Alves", "Diego Santos"];
    private readonly HashSet<string> excluded = options.Value.RepositoryExclusions();

    public Task<IReadOnlyList<Repository>> GetRepositoriesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Repository>>(Repositories.Where(IsMonitored).ToArray());

    private bool IsMonitored(Repository repo) => !excluded.Contains(repo.Id) && !excluded.Contains(repo.Name);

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
                if (!IsMonitored(Repositories[index])) continue;
                var hasFrontend = Repositories[index].HasFrontend;
                string Pipeline(int sequence) => hasFrontend && sequence % 2 == 0 ? "Angular" : "API";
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
                    if (created <= now && (open || outcome != 1))
                    {
                        var detail = new Random(ordinal * 127 + index * 11 + i);
                        var branch = detail.Next(10) switch { 0 => "refs/heads/develop", 1 => "refs/heads/master", _ => "refs/heads/main" };
                        var leadTime = detail.Next(2, 54);
                        var review = Math.Min((closed - created).TotalHours, detail.Next(2, 40));
                        var completed = !open;
                        var author = (ordinal + index + i) % Authors.Length;
                        var reviewer = (author + 1 + (ordinal + i) % (Authors.Length - 1)) % Authors.Length;
                        var pr = new PullRequest(repo, created, open ? null : closed, open ? "active" : "completed",
                            detail.Next(8, 520), branch, LeadTimeHours: completed && DoraLeadTime.IsProductionBranch(branch)
                                && closed.AddHours(leadTime) <= now ? leadTime : null, ReviewHours: completed ? review : null,
                            PickupHours: completed ? Math.Min((closed - created).TotalHours, detail.Next(1, 31)) : null,
                            OpenDetails: open ? new(ordinal * 100 + index * 10 + i, OpenTitles[index],
                                Authors[author],
                                i % 3 == 0 ? [] : [Authors[reviewer]], null) : null,
                            CompletedDetails: completed ? new(ordinal * 100 + index * 10 + i, OpenTitles[index], Authors[author],
                                null, [new(Authors[reviewer], Authors[reviewer])]) : null,
                            Layer: hasFrontend && (ordinal + i) % 2 == 0 ? MetricLayer.Frontend : MetricLayer.Backend);
                        if (hasFrontend && (ordinal + i) % 5 == 0)
                        {
                            prs.Add(pr with { Layer = MetricLayer.Frontend });
                            prs.Add(pr with { Layer = MetricLayer.Backend, LinesChanged = pr.LinesChanged / 2 });
                        }
                        else
                            prs.Add(pr);
                    }
                }
                for (var i = 0; i < (activity + 1) / 2; i++)
                {
                    var start = day.AddHours(8 + i);
                    var finish = start.AddMinutes(random.Next(4 + index, 14 + index * 2));
                    if (finish <= now)
                        builds.Add(new(repo, start, finish, MetricLayers.ForBuild(Pipeline(ordinal + i))));
                }
                if (weekday && activity > 0 && random.Next(7) < 2 && day.AddHours(15) <= now)
                {
                    var release = new DeploymentDetails($"Release-{ordinal % 1000}-{index + 1}", $"Entrega {repo} {Pipeline(ordinal)}", "PRD", null);
                    var layer = MetricLayers.ForDeploy(release);
                    var pipeline = index * 2 + (int)layer + 1;
                    if ((ordinal + index) % 5 == 0)
                        deployments.Add(new(repo, day.AddHours(11), Succeeded: false, PipelineId: pipeline, EnvironmentId: 1,
                            Details: release, Layer: layer, PostDeploymentRejected: true));
                    deployments.Add(new(repo, day.AddHours(15), PipelineId: pipeline, EnvironmentId: 1, Details: release, Layer: layer));
                }
            }
        }
        PendingProduction[] pending =
        [
            new("commerce", "main", 7, now.AddDays(-5), now.AddDays(-8), null),
            new("portal", "master", 3, now.AddDays(-2), now.AddDays(-4), null, WaitingSinceMerge: true),
            new("infra-platform", "main", 4, now.AddDays(-12), null, null)
        ];
        var monitored = Repositories.Where(IsMonitored).ToArray();
        PendingPostDeployApproval[] approvals =
        [
            new("commerce", MetricLayer.Backend, new("Release-142", "Entrega API", "PRD", null),
                ["Ana Ribeiro", "Diego Santos"], now.AddHours(-31)),
            new("portal", MetricLayer.Frontend, new("Release-213", "Entrega Web", "PRD", null),
                ["Bruno Costa"], now.AddHours(-3))
        ];
        return Task.FromResult(new SourceData(monitored, prs, pushes, builds, deployments,
            ProductionEnvironmentFound: monitored.Length > 0,
            PendingProduction: pending.Where(row => monitored.Any(repo => repo.Id == row.RepositoryId)).ToArray(),
            PendingPostDeployApprovals: approvals.Where(row => monitored.Any(repo => repo.Id == row.RepositoryId)).ToArray()));
    }
}
