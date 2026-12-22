using System.Globalization;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Dashboard.Pages;

public sealed record LayerMetrics(MetricLayer Layer, DashboardMetrics Metrics);

public sealed record DeliveryPage(int Number, int Size, int Total)
{
    public static IReadOnlyList<int> Sizes { get; } = [20, 50, 100];
    public int PageCount => CountPages(Total, Size);
    public int Offset => (Number - 1) * Size;
    public int LastItem => Offset + Math.Min(Size, Total - Offset);

    public static DeliveryPage Create(int? number, int? size, int total)
    {
        var pageSize = size is { } requested && Sizes.Contains(requested) ? requested : Sizes[0];
        return new(Math.Clamp(number ?? 1, 1, CountPages(total, pageSize)), pageSize, total);
    }

    private static int CountPages(int total, int size) => Math.Max(1, (total - 1) / size + 1);
}

public sealed record DeliveryPager(DeliveryPage Page, string Label, Func<int, int, string> Url);

[IgnoreAntiforgeryToken]
public sealed class IndexModel(BackgroundMetrics source, TimeProvider clock, IOptions<AzureDevOpsOptions> options,
    IOptions<PullRequestGoalOptions> goalOptions, IOptions<PullRequestFlowOptions> flowOptions) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Inicio { get; set; }
    [BindProperty(SupportsGet = true)] public string? Fim { get; set; }
    [BindProperty(SupportsGet = true)] public string? Agrupamento { get; set; }
    [BindProperty(SupportsGet = true)] public string[] Repositorio { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string? Camada { get; set; }
    [BindProperty(SupportsGet = true)] public int? PaginaDeploys { get; set; }
    [BindProperty(SupportsGet = true)] public int? PaginaPrs { get; set; }
    [BindProperty(SupportsGet = true)] public int? TamanhoDeploys { get; set; }
    [BindProperty(SupportsGet = true)] public int? TamanhoPrs { get; set; }

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    public bool DemoMode => options.Value.DemoMode;
    public bool ProductionAvailable { get; private set; }
    public IReadOnlyList<LayerMetrics> Comparison { get; private set; } = [];
    public bool Comparing => Camada is null;
    public bool FrontendAvailable => Loading || Repositories.Any(repo => repo.FrontendSelectable
        && (Repositorio.Length == 0 || Repositorio.Contains(repo.Id, StringComparer.OrdinalIgnoreCase)));
    public DeliveryActivity? Delivery { get; private set; }
    public DeliveryPage DeploysPage => DeliveryPage.Create(PaginaDeploys, TamanhoDeploys, Delivery?.Deployments.Count ?? 0);
    public DeliveryPage CompletedPage => DeliveryPage.Create(PaginaPrs, TamanhoPrs, Delivery?.Completed.Count ?? 0);
    public IReadOnlyList<PendingProduction>? PendingProduction { get; private set; }
    public IReadOnlyList<PendingPostDeployApproval>? PendingPostDeployApprovals { get; private set; }
    public int PendingApprovalWarningHours => options.Value.PendingPostDeployWarningHours;
    public DateTimeOffset ApprovalSnapshotAt { get; private set; }
    public IReadOnlyList<PullRequestGoal> Goals { get; private set; } = [];
    public IReadOnlyList<StalePullRequest> StaleRequests { get; private set; } = [];
    public int StaleDays => flowOptions.Value.StaleDays;
    public IReadOnlyList<Repository> Repositories { get; private set; } = [];
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public bool Loading { get; private set; }

    public void OnGet() => Initialize(out _, out _);

    public Task<IActionResult> OnPostDataAsync(string? version, [FromBody] RepositoryFilterPayload? payload)
    {
        if (payload?.Repositories is { } repositories)
            Repositorio = repositories;
        return OnGetDataAsync(version);
    }

    public async Task<IActionResult> OnGetDataAsync(string? version)
    {
        Response.Headers.CacheControl = "no-store";
        if (!Initialize(out var query, out var layer))
            return await SnapshotResponse.RenderAsync(this, "_IndexContent");
        var snapshot = source.Dashboard(query!);
        if (SnapshotResponse.Status(this, snapshot, version) is { } status)
            return status;
        var data = snapshot.Data!;
        Loading = false;
        SetRepositories(data.Repositories);
        var available = Repositories.Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ignoredRepositories = !query!.RepositoryIds.IsSubsetOf(available);
        Repositorio = Repositorio.Where(available.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (available.Count > 1 && Repositorio.Length == available.Count)
            Repositorio = [];
        query = query with { RepositoryIds = Repositorio.ToHashSet(StringComparer.OrdinalIgnoreCase) };
        SetMetrics(data, query, layer);
        ProductionAvailable = data.ProductionEnvironmentFound;
        if (!data.ProductionEnvironmentFound)
            Notice = "Nenhum deploy clássico concluído foi encontrado nos ambientes de produção configurados a partir do início do período.";
        else if (Comparison.Sum(group => group.Metrics.UnmappedDeployments) is > 0 and var unmapped)
            Notice = $"Deploys em PRD sem repositório identificado: {unmapped:N0}. Entram nos indicadores da camada, mas não na tabela por repositório.";
        if (ignoredRepositories)
            Notice = $"Repositórios selecionados que não estão mais disponíveis foram ignorados. {Notice}".TrimEnd();
        return await SnapshotResponse.RenderAsync(this, "_IndexContent");
    }

    private bool Initialize(out MetricsQuery? query, out MetricLayer? layer)
    {
        query = null;
        var today = Today;
        Inicio ??= InputDate(today.AddDays(-29));
        Fim ??= InputDate(today);
        Agrupamento ??= "semana";
        layer = Camada?.ToLowerInvariant() switch
        {
            "frontend" => MetricLayer.Frontend, "backend" => MetricLayer.Backend, _ => null
        };
        Camada = layer?.ToString();

        if (!DateOnly.TryParseExact(Inicio, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            || !DateOnly.TryParseExact(Fim, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to)
            || from < new DateOnly(1900, 1, 1) || to > today || from > to)
        {
            Error = "Selecione um intervalo válido, com datas entre 01/01/1900 e hoje.";
            return false;
        }

        if (to.DayNumber - from.DayNumber >= 366)
        {
            Error = "Selecione um intervalo de até 366 dias.";
            return false;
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
        query = new MetricsQuery(from, to, granularity, selected);
        Loading = true;
        return true;
    }

    private void SetMetrics(SourceData data, MetricsQuery query, MetricLayer? layer)
    {
        var ids = Repositories.Where(repo => query.IncludesRepository(repo.Id))
            .Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        PendingProduction = data.PendingProduction?.Where(row => ids.Contains(row.RepositoryId) && row.CommitCount is not 0).ToArray();
        if (!FrontendAvailable)
        {
            layer = MetricLayer.Backend;
            Camada = nameof(MetricLayer.Backend);
        }
        var layers = layer is { } selected ? [selected] : Repositories.Any(repo => ids.Contains(repo.Id) && repo.HasFrontend)
            ? Enum.GetValues<MetricLayer>() : [MetricLayer.Backend];
        ApprovalSnapshotAt = clock.GetUtcNow();
        PendingPostDeployApprovals = data.PendingPostDeployApprovals?
            .Where(row => (layer is null || row.Layer == layer)
                && (query.IncludesAllRepositories || row.RepositoryId is { } repoId && ids.Contains(repoId)))
            .OrderBy(row => row.WaitingSince is null).ThenBy(row => row.WaitingSince).ToArray();
        var slices = layers
            .Select(value => (Layer: value, Data: MetricLayers.Select(data, ids, value, query.IncludesAllRepositories))).ToArray();
        Comparison = slices.Select(slice => new LayerMetrics(slice.Layer,
            MetricsCalculator.Calculate(slice.Data, query))).ToArray();
        if (slices.Length == 1)
        {
            var scoped = slices[0].Data;
            Delivery = DeliveryActivity.Select(scoped, query);
            Goals = PullRequestGoals.Calculate(scoped, query, goalOptions.Value);
            StaleRequests = StalePullRequests.Select(scoped, query, clock.GetUtcNow(), StaleDays);
        }
    }

    private void SetRepositories(IReadOnlyList<Repository> repositories)
    {
        Repositories = repositories.OrderBy(repo => repo.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public string DeliveryPageUrl(bool deploys, int page, int size)
    {
        var parameters = new List<KeyValuePair<string, StringValues>>();
        foreach (var filter in new[] { nameof(Inicio), nameof(Fim), nameof(Agrupamento), nameof(Repositorio), nameof(Camada) })
            if (Request.Query.TryGetValue(filter, out var value))
                parameters.Add(new(filter, value));

        var deployment = DeploysPage;
        var completed = CompletedPage;
        parameters.Add(new(nameof(PaginaDeploys), (deploys ? page : deployment.Number).ToString(CultureInfo.InvariantCulture)));
        parameters.Add(new(nameof(PaginaPrs), (deploys ? completed.Number : page).ToString(CultureInfo.InvariantCulture)));
        parameters.Add(new(nameof(TamanhoDeploys), (deploys ? size : deployment.Size).ToString(CultureInfo.InvariantCulture)));
        parameters.Add(new(nameof(TamanhoPrs), (deploys ? completed.Size : size).ToString(CultureInfo.InvariantCulture)));
        return Url.Page("/Index") + QueryString.Create(parameters) + (deploys ? "#deployment-list-title" : "#completed-list-title");
    }

    public static string InputDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Count(int number) => number.ToString("N0");
    public static string Duration(double? number, string unit) => number is { } value ? $"{value:N1} {unit}" : "—";
    public static string DeployFrequency(double? number) => number is { } value ? $"{value:N2} /dia" : "—";
}
