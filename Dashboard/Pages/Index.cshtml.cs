using System.Globalization;
using System.Text.Json;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed class IndexModel(IMetricsSource source, TimeProvider clock, IOptions<AzureDevOpsOptions> options,
    IOptions<PullRequestGoalOptions> goalOptions, IOptions<PullRequestFlowOptions> flowOptions, ILogger<IndexModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Inicio { get; set; }
    [BindProperty(SupportsGet = true)] public string? Fim { get; set; }
    [BindProperty(SupportsGet = true)] public string? Agrupamento { get; set; }
    [BindProperty(SupportsGet = true)] public string[] Repositorio { get; set; } = [];

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    public bool DemoMode => options.Value.DemoMode;
    public bool ProductionAvailable { get; private set; }
    public DashboardMetrics? Metrics { get; private set; }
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
            Repositories = data.Repositories.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (!selected.IsSubsetOf(Repositories.Select(r => r.Id)))
            {
                Error = "Um ou mais repositórios selecionados não estão disponíveis no projeto.";
                return;
            }

            Metrics = MetricsCalculator.Calculate(data, query, options.Value.RemediationBranchPrefixes);
            Delivery = DeliveryActivity.Select(data, query);
            Goals = PullRequestGoals.Calculate(data, query, goalOptions.Value);
            StaleRequests = StalePullRequests.Select(data, query, clock.GetUtcNow(), StaleDays);
            ProductionAvailable = data.ProductionEnvironmentFound;
            if (!data.ProductionEnvironmentFound)
                Notice = "Nenhum deploy clássico concluído foi encontrado nos ambientes de produção configurados a partir do início do período.";
            else if (Metrics.UnmappedDeployments > 0)
                Notice = $"Deploys em PRD sem repositório identificado: {Metrics.UnmappedDeployments:N0}. Eles aparecem apenas na visão de todos os repositórios.";
        }
        catch (Exception ex) when (IsSourceError(ex, cancellationToken))
        {
            ReportSourceError(ex);
        }
    }

    private async Task LoadRepositoryOptionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            Repositories = (await source.GetRepositoriesAsync(cancellationToken)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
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
