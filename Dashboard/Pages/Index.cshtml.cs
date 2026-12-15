using System.Globalization;
using System.Text.Json;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed record LayerMetrics(MetricLayer Layer, DashboardMetrics Metrics);
public sealed record ProjectLayerMetrics(MetricLayer Layer, IReadOnlyList<RepositoryMetrics> Rows, MetricValues Subtotal);
public sealed record ProjectMetrics(string Name, IReadOnlyList<ProjectLayerMetrics> Layers);

public sealed class IndexModel(IMetricsSource source, TimeProvider clock, IOptions<AzureDevOpsOptions> options,
    IOptions<PullRequestGoalOptions> goalOptions, IOptions<PullRequestFlowOptions> flowOptions, ILogger<IndexModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Inicio { get; set; }
    [BindProperty(SupportsGet = true)] public string? Fim { get; set; }
    [BindProperty(SupportsGet = true)] public string? Agrupamento { get; set; }
    [BindProperty(SupportsGet = true)] public string[] Repositorio { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string? Projeto { get; set; }
    [BindProperty(SupportsGet = true)] public string? Camada { get; set; }

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    public bool DemoMode => options.Value.DemoMode;
    public bool ProductionAvailable { get; private set; }
    public IReadOnlyList<LayerMetrics> Comparison { get; private set; } = [];
    public IReadOnlyList<ProjectMetrics> Projects { get; private set; } = [];
    public IReadOnlyDictionary<string, RepositoryScope> RepositoryScopes { get; private set; } =
        new Dictionary<string, RepositoryScope>();
    public IEnumerable<string> ProjectOptions => RepositoryScopes.Values.Select(scope => scope.Project)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
    public bool Comparing => Camada is null;
    public DeliveryActivity? Delivery { get; private set; }
    public IReadOnlyList<PullRequestGoal> Goals { get; private set; } = [];
    public IReadOnlyList<StalePullRequest> StaleRequests { get; private set; } = [];
    public int StaleDays => flowOptions.Value.StaleDays;
    public IReadOnlyList<Repository> Repositories { get; private set; } = [];
    public string? Error { get; private set; }
    public string? Notice { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var today = Today;
        Inicio ??= InputDate(today.AddDays(-29));
        Fim ??= InputDate(today);
        Agrupamento ??= "semana";
        MetricLayer? layer = Camada?.ToLowerInvariant() switch
        {
            "frontend" => MetricLayer.Frontend, "backend" => MetricLayer.Backend, "outros" => MetricLayer.Outros, _ => null
        };
        Camada = layer?.ToString();
        Projeto = string.IsNullOrWhiteSpace(Projeto) ? null : Projeto.Trim();

        if (!DateOnly.TryParseExact(Inicio, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            || !DateOnly.TryParseExact(Fim, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
            || from < new DateOnly(1900, 1, 1) || to > today || from > to)
        {
            Error = "Selecione um intervalo válido, com datas entre 01/01/1900 e hoje.";
            await LoadRepositoryOptionsAsync(cancellationToken);
            return;
        }

        if (to.DayNumber - from.DayNumber >= 366)
        {
            Error = "Selecione um intervalo de até 366 dias.";
            await LoadRepositoryOptionsAsync(cancellationToken);
            return;
        }

        var granularity = Agrupamento switch
        {
            "dia" => Granularity.Day,
            "mes" => Granularity.Month,
            _ => Granularity.Week
        };
        if (granularity == Granularity.Week)
            Agrupamento = "semana";

        var selected = Repositorio.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var query = new MetricsQuery(from, to, granularity, selected);
        try
        {
            var data = await source.LoadAsync(query, cancellationToken);
            SetRepositories(data.Repositories);
            if (!selected.IsSubsetOf(Repositories.Select(r => r.Id)))
            {
                Error = "Um ou mais repositórios selecionados não estão disponíveis no projeto.";
                return;
            }

            if (Projeto is not null && !ProjectOptions.Contains(Projeto, StringComparer.OrdinalIgnoreCase))
            {
                Error = "O projeto selecionado não está disponível.";
                return;
            }

            SetMetrics(data, query, layer);
            ProductionAvailable = data.ProductionEnvironmentFound;
            if (!data.ProductionEnvironmentFound)
                Notice = "Nenhum deploy clássico concluído foi encontrado nos ambientes de produção configurados a partir do início do período.";
            else if (Comparison.Sum(group => group.Metrics.UnmappedDeployments) is > 0 and var unmapped)
                Notice = $"Deploys em PRD sem repositório identificado: {unmapped:N0}. Aparecem em Outros, sem filtro de projeto ou repositório.";
        }
        catch (Exception ex) when (IsSourceError(ex, cancellationToken))
        {
            ReportSourceError(ex);
        }
    }

    private void SetMetrics(SourceData data, MetricsQuery query, MetricLayer? layer)
    {
        var ids = Repositories.Where(repo => query.IncludesRepository(repo.Id)
            && (Projeto is null || string.Equals(RepositoryScopes[repo.Id].Project, Projeto, StringComparison.OrdinalIgnoreCase)))
            .Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var eligible = Projeto is null && query.IncludesAllRepositories;
        var slices = (layer is { } selected ? [selected] : Enum.GetValues<MetricLayer>())
            .Select(value => (Layer: value, Data: MetricLayers.Select(data, RepositoryScopes, ids, value, eligible)))
            .Where(slice => layer is not null || slice.Data.Repositories.Count > 0 || slice.Data.Deployments.Count > 0).ToArray();
        Comparison = slices.Select(slice => new LayerMetrics(slice.Layer, Calculate(slice.Data, query))).ToArray();
        Projects = Comparison.SelectMany(group => group.Metrics.Repositories.Select(row => (group.Layer, Row: row)))
            .GroupBy(entry => RepositoryScopes[entry.Row.Repository.Id].Project, StringComparer.OrdinalIgnoreCase)
            .OrderBy(project => project.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(project => new ProjectMetrics(project.Key, project.GroupBy(entry => entry.Layer)
                .Select(group =>
                {
                    var rows = group.Select(entry => entry.Row).ToArray();
                    var projectQuery = query with { RepositoryIds = rows.Select(row => row.Repository.Id)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase) };
                    var subtotal = rows.Length == 1 ? rows[0].Values
                        : Calculate(slices.First(slice => slice.Layer == group.Key).Data, projectQuery).Totals;
                    return new ProjectLayerMetrics(group.Key, rows, subtotal);
                }).ToArray())).ToArray();
        if (slices.Length == 1)
        {
            var scoped = slices[0].Data;
            Delivery = DeliveryActivity.Select(scoped, query);
            Goals = PullRequestGoals.Calculate(scoped, query, goalOptions.Value);
            StaleRequests = StalePullRequests.Select(scoped, query, clock.GetUtcNow(), StaleDays);
        }

        DashboardMetrics Calculate(SourceData slice, MetricsQuery range) =>
            MetricsCalculator.Calculate(slice, range, options.Value.RemediationBranchPrefixes);
    }

    private void SetRepositories(IReadOnlyList<Repository> repositories)
    {
        Repositories = repositories.OrderBy(repo => repo.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        RepositoryScopes = Repositories.ToDictionary(repo => repo.Id, repo => MetricLayers.Resolve(repo, options.Value),
            StringComparer.OrdinalIgnoreCase);
    }

    private async Task LoadRepositoryOptionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            SetRepositories(await source.GetRepositoriesAsync(cancellationToken));
        }
        catch (Exception ex) when (IsSourceError(ex, cancellationToken))
        {
            LogSourceError(ex);
        }
    }

    private void ReportSourceError(Exception exception)
    {
        LogSourceError(exception);
        Error = "Não foi possível carregar os dados. Verifique a organização, o projeto, as permissões do PAT e tente novamente.";
    }

    private void LogSourceError(Exception exception) =>
        logger.LogWarning("Falha ao consultar o Azure DevOps: {Type} (status {Status}).",
            exception.GetType().Name, (exception as HttpRequestException)?.StatusCode);

    private static bool IsSourceError(Exception exception, CancellationToken token) =>
        exception is HttpRequestException or JsonException or NotSupportedException
        || (exception is OperationCanceledException && !token.IsCancellationRequested);

    public static string InputDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Count(int number) => number.ToString("N0");
    public static string Duration(double? number, string unit) => number is { } value ? $"{value:N1} {unit}" : "—";
    public static string DeployFrequency(double? number) => number is { } value ? $"{value:N2} /dia" : "—";
}
