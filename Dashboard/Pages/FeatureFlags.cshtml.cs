using Dashboard.FeatureFlags;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Dashboard.Pages;

public sealed class FeatureFlagsModel(BackgroundMetrics source, TimeProvider clock, IOptions<FeatureFlagsOptions> options,
    IOptions<AzureDevOpsOptions> azureOptions) : PageModel
{
    public bool DemoMode => azureOptions.Value.DemoMode;
    public FeatureFlagsOptions Rules => options.Value;
    public IReadOnlyList<FlagCandidate> Candidates { get; private set; } = [];
    public IReadOnlyList<FlagWorkItem> OpenWithoutParent { get; private set; } = [];
    public IReadOnlyList<FlagBoard>? Boards { get; private set; }
    public FlagDebt? Debt { get; private set; }
    private DateTimeOffset Now { get; set; }
    public bool Loading => Debt is null;

    public async Task<IActionResult> OnGetDataAsync(string? version)
    {
        Response.Headers.CacheControl = "no-store";
        var snapshot = source.FeatureFlags();
        if (SnapshotResponse.Status(this, snapshot, version) is { } status)
            return status;
        var workItems = snapshot.Data!;
        Now = clock.GetUtcNow();
        var configuredTeams = Rules.Teams.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Boards = workItems.Boards?.Where(board => configuredTeams.Count == 0 || configuredTeams.Contains(board.Name)).ToArray();
        var restrictBoards = Boards is not null && configuredTeams.Count > 0;
        bool InScope(FlagWorkItem item) => !restrictBoards || Boards!.Any(board => board.Matches(item.AreaPath));
        var demands = workItems.Demands.Where(InScope).ToArray();
        Candidates = FeatureFlagReview.Select(workItems.Demands.Concat(workItems.Parents), Rules, Now)
            .Where(candidate => InScope(candidate.Demand)).ToArray();
        OpenWithoutParent = FeatureFlagReview.SelectOpenWithoutParent(demands, Rules);
        Debt = FlagDebt.Calculate(demands, Rules, Candidates.Count, Now);
        return await SnapshotResponse.RenderAsync(this, "_FeatureFlagsContent");
    }

    public static string Assignee(FlagWorkItem demand) =>
        string.IsNullOrWhiteSpace(demand.AssignedTo) ? "Não atribuído" : demand.AssignedTo;

    public string Age(FlagWorkItem item) => FlagDebt.Age(item, Now) is { } days ? $"{days:N0} dias" : "—";

    public string BoardIds(FlagWorkItem demand) => string.Join(',', (Boards ?? [])
        .Where(board => board.Matches(demand.AreaPath)).Select(board => board.Id));
}
