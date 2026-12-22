using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed record TechnologyBar(string Label, int Count, string Url, bool Active);
public sealed record TechnologyDistribution(string Name, string Title, TechnologyBar[] Values, int Total, string? Help)
{
    public TechnologyBar? Active => Values.FirstOrDefault(bar => bar.Active);
}

[IgnoreAntiforgeryToken]
public sealed class TechnologyModel(BackgroundMetrics source, IOptions<AzureDevOpsOptions> azure,
    IOptions<TechnologyOptions> options) : PageModel
{
    private sealed record Facet(string Name, string Title, Func<RepositoryTechnology, IEnumerable<string>> Labels,
        string[]? Categories = null, string? Help = null);

    private static readonly Facet[] Facets =
    [
        new("ModeloBranch", "Modelos de branch", repo => [BranchLabel(repo.Branching.Model)],
            [BranchLabel(BranchingModel.GitFlow), BranchLabel(BranchingModel.TrunkBased), BranchLabel(BranchingModel.Undefined)], "technologyBranching"),
        new("TipoPipeline", "Tipos de pipeline", repo => [PipelineLabel(repo.Delivery.Pipelines)],
            Enum.GetValues<PipelineType>().Select(PipelineLabel).ToArray(), "technologyPipelines"),
        new("Hospedagem", "Hospedagem", repo => [HostingLabel(repo.Delivery.Kubernetes)], [HostingLabel(true), HostingLabel(false)], "technologyHosting"),
        new("VersaoDotNet", "Versões .NET", repo => repo.Frameworks.Select(version => version.Value)),
        new("VersaoAngular", "Versões do Angular", repo => repo.Angular.Select(version => version.Value))
    ];
    private static readonly StringComparer LabelsComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, string> chartFilters = new();
    private readonly string[] catalog = new TechnologyCatalog(options.Value).Names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    [BindProperty(SupportsGet = true)] public string[] Repositorio { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string[] Tecnologia { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string? OrdemTecnologia { get; set; }
    public bool DemoMode => azure.Value.DemoMode;
    public int LookbackDays => options.Value.LookbackDays;
    public IReadOnlyList<RepositoryTechnology>? Repositories { get; private set; }
    public IReadOnlyList<string> Catalog => catalog;
    public IReadOnlyList<RepositoryTechnology> Selected { get; private set; } = [];
    public IReadOnlyList<TechnologyDistribution> Charts { get; private set; } = [];

    public void OnGet()
    {
        ValidateTechnologyFilter();
        source.Technology();
    }

    public Task<IActionResult> OnPostDataAsync(string? version, [FromBody] RepositoryFilterPayload? payload)
    {
        if (payload?.Repositories is { } repositories)
            Repositorio = repositories;
        return OnGetDataAsync(version);
    }

    public async Task<IActionResult> OnGetDataAsync(string? version)
    {
        Response.Headers.CacheControl = "no-store";
        var snapshot = source.Technology();
        if (SnapshotResponse.Status(this, snapshot, version) is { } status)
            return status;
        Repositories = snapshot.Data!.OrderBy(repo => repo.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var available = Repositories.Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Repositorio = Repositorio.Where(available.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (available.Count > 1 && Repositorio.Length == available.Count)
            Repositorio = [];
        ValidateTechnologyFilter();
        SetCharts(Repositories);
        return await SnapshotResponse.RenderAsync(this, "_TechnologyContent");
    }

    private void SetCharts(IReadOnlyList<RepositoryTechnology> repositories)
    {
        foreach (var facet in Facets)
        {
            var requested = Request.Query[facet.Name].FirstOrDefault();
            if (string.IsNullOrEmpty(requested))
                continue;
            var value = repositories.SelectMany(facet.Labels).FirstOrDefault(label => LabelsComparer.Equals(label, requested));
            if (value is not null)
                chartFilters.Add(facet.Name, value);
        }

        var candidates = repositories.Where(repo =>
            (Repositorio.Length == 0 || Repositorio.Contains(repo.Id, LabelsComparer))
            && (Tecnologia.Length == 0 || repo.Technologies.Any(match => Tecnologia.Contains(match.Name, LabelsComparer))))
            .ToArray();
        Selected = candidates.Where(repo => Matches(repo)).ToArray();
        Charts = Facets.Select(facet =>
        {
            var rows = candidates.Where(repo => Matches(repo, facet)).ToArray();
            var counts = rows.SelectMany(repo => facet.Labels(repo).Distinct(LabelsComparer))
                .GroupBy(label => label, LabelsComparer).ToDictionary(group => group.Key, group => group.Count(), LabelsComparer);
            var active = chartFilters.GetValueOrDefault(facet.Name);
            var labels = facet.Categories?.Where(label => label != BranchLabel(BranchingModel.Undefined)
                    || counts.ContainsKey(label) || LabelsComparer.Equals(label, active))
                ?? counts.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key).Select(entry => entry.Key);
            if (active is not null && !labels.Contains(active, LabelsComparer))
                labels = labels.Append(active);
            var bars = labels.Select(label =>
            {
                var isActive = LabelsComparer.Equals(label, active);
                return new TechnologyBar(label, counts.GetValueOrDefault(label), ChartUrl(facet.Name, isActive ? null : label), isActive);
            }).ToArray();
            return new TechnologyDistribution(facet.Name, facet.Title, bars, Math.Max(1, rows.Length), facet.Help);
        }).ToArray();
    }

    private bool Matches(RepositoryTechnology repo, Facet? except = null) => Facets.All(facet =>
        facet == except || !chartFilters.TryGetValue(facet.Name, out var value) || facet.Labels(repo).Contains(value, LabelsComparer));

    private string ChartUrl(string name, string? value)
    {
        var parameters = new List<KeyValuePair<string, string?>> { new("ordemTecnologia", OrdemTecnologia ?? "") };
        if (Request.Query.ContainsKey(nameof(Repositorio)))
            parameters.AddRange(Repositorio.Select(id => new KeyValuePair<string, string?>("Repositorio", id)));
        parameters.AddRange(Tecnologia.Select(technology => new KeyValuePair<string, string?>("Tecnologia", technology)));
        parameters.AddRange(chartFilters.Where(filter => filter.Key != name)
            .Select(filter => new KeyValuePair<string, string?>(filter.Key, filter.Value)));
        if (value is not null)
            parameters.Add(new(name, value));
        return Url.Page("/Technology") + QueryString.Create(parameters);
    }

    private void ValidateTechnologyFilter() =>
        Tecnologia = catalog.Where(name => Tecnologia.Contains(name, StringComparer.OrdinalIgnoreCase)).ToArray();

    public static string BranchLabel(BranchingModel model) => model switch
    {
        BranchingModel.TrunkBased => "Trunk-based",
        BranchingModel.GitFlow => "GitFlow",
        _ => "Indefinido"
    };

    public static string SupportLabel(TechnologySupport support) => support switch
    {
        TechnologySupport.Supported => "Em suporte",
        TechnologySupport.Ended => "Fora de suporte",
        TechnologySupport.Framework => ".NET Framework",
        TechnologySupport.Standard => "Especificação",
        _ => "Indeterminado"
    };

    public static string PipelineLabel(PipelineType type) => type switch
    {
        PipelineType.Yaml => "YAML",
        PipelineType.Classic => "Clássico",
        PipelineType.Mixed => "YAML + Clássico",
        _ => "Sem pipeline"
    };

    public static string HostingLabel(bool kubernetes) => kubernetes ? "Cloud (Kubernetes)" : "On-premise";
}
