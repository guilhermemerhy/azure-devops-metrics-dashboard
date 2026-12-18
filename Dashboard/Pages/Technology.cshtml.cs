using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed record TechnologyDistribution(string Title, (string Label, int Count)[] Values, int Total);

public sealed class TechnologyModel(BackgroundMetrics source, IOptions<AzureDevOpsOptions> azure,
    IOptions<TechnologyOptions> options) : PageModel
{
    private readonly string[] catalog = new TechnologyCatalog(options.Value).Names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    [BindProperty(SupportsGet = true)] public string[] Repositorio { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string[] Tecnologia { get; set; } = [];
    [BindProperty(SupportsGet = true)] public string? OrdemTecnologia { get; set; }
    public bool DemoMode => azure.Value.DemoMode;
    public int LookbackDays => options.Value.LookbackDays;
    public IReadOnlyList<RepositoryTechnology>? Repositories { get; private set; }
    public IReadOnlyList<string> Catalog => catalog;
    public IEnumerable<RepositoryTechnology> Selected => (Repositories ?? []).Where(repo =>
        (Repositorio.Length == 0 || Repositorio.Contains(repo.Id, StringComparer.OrdinalIgnoreCase))
        && (Tecnologia.Length == 0 || repo.Technologies.Any(match => Tecnologia.Contains(match.Name, StringComparer.OrdinalIgnoreCase))));

    public void OnGet()
    {
        ValidateTechnologyFilter();
        source.Technology();
    }

    public async Task<IActionResult> OnGetDataAsync(string? version)
    {
        Response.Headers.CacheControl = "no-store";
        var snapshot = source.Technology();
        if (SnapshotResponse.Status(this, snapshot, version) is { } status)
            return status;
        Repositories = snapshot.Data!.OrderBy(repo => repo.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var available = Repositories.Select(repo => repo.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Repositorio = Repositorio.Where(available.Contains).ToArray();
        ValidateTechnologyFilter();
        return await SnapshotResponse.RenderAsync(this, "_TechnologyContent");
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
