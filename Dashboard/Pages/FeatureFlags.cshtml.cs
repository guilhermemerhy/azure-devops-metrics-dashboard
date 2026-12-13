using System.Text.Json;
using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed class FeatureFlagsModel(IFeatureFlagSource source, TimeProvider clock, IOptions<FeatureFlagsOptions> options,
    IOptions<AzureDevOpsOptions> azureOptions, ILogger<FeatureFlagsModel> logger) : PageModel
{
    public bool DemoMode => azureOptions.Value.DemoMode;
    public FeatureFlagsOptions Rules => options.Value;
    public IReadOnlyList<FlagCandidate> Candidates { get; private set; } = [];
    public IReadOnlyList<FlagWorkItem> OpenWithoutParent { get; private set; } = [];
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var workItems = await source.LoadReviewItemsAsync(Rules.WorkItemType, cancellationToken);
            Candidates = FeatureFlagReview.Select(workItems.Demands.Concat(workItems.Parents), Rules, clock.GetUtcNow());
            OpenWithoutParent = FeatureFlagReview.SelectOpenWithoutParent(workItems.Demands, Rules);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning("Falha ao consultar work items do Azure DevOps: {Type} (status {Status}).",
                ex.GetType().Name, (ex as HttpRequestException)?.StatusCode);
            Error = "Não foi possível carregar os work items. Verifique o projeto e a permissão Work Items (Read) do PAT.";
        }
    }

    public static string Assignee(FlagWorkItem demand) =>
        string.IsNullOrWhiteSpace(demand.AssignedTo) ? "Não atribuído" : demand.AssignedTo;
}
