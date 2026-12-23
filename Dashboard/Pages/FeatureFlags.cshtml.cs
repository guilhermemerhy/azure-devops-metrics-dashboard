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
    public string DebtResponsible { get; private set; } = "";
    public string DebtDemandName { get; private set; } = "";
    public IReadOnlyList<string> DebtBoards { get; private set; } = [];
    private DateTimeOffset Now { get; set; }
    public bool Loading => Debt is null;

    public async Task<IActionResult> OnGetDataAsync(string? version, string[] board, string? responsavel, string? demanda)
    {
        Response.Headers.CacheControl = "no-store";
        var snapshot = source.FeatureFlags();
        if (SnapshotResponse.Status(this, snapshot, version) is { } status)
            return status;
        SetData(snapshot.Data!, board, responsavel, demanda, includeLists: true);
        return await SnapshotResponse.RenderAsync(this, "_FeatureFlagsContent");
    }

    public async Task<IActionResult> OnGetDebtAsync(string[] board, string? responsavel, string? demanda)
    {
        Response.Headers.CacheControl = "no-store";
        var snapshot = source.FeatureFlags();
        if (SnapshotResponse.Status(this, snapshot, null) is { } status)
            return status;
        SetData(snapshot.Data!, board, responsavel, demanda, includeLists: false);
        return await SnapshotResponse.RenderAsync(this, "_FlagDebt");
    }

    private void SetData(FlagReviewItems workItems, string[] boards, string? responsible, string? demandName, bool includeLists)
    {
        Now = clock.GetUtcNow();
        var configuredTeams = Rules.Teams.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Boards = workItems.Boards?.Where(board => configuredTeams.Count == 0 || configuredTeams.Contains(board.Name)).ToArray();
        var restrictBoards = Boards is not null && configuredTeams.Count > 0;
        bool InScope(FlagWorkItem item) => !restrictBoards || Boards!.Any(board => board.Matches(item.AreaPath));
        var demands = workItems.Demands.Where(InScope).ToArray();
        var candidates = FeatureFlagReview.Select(workItems.Demands, Rules, Now, workItems.LinkedItems);
        if (includeLists)
        {
            Candidates = candidates.Where(candidate => InScope(candidate.Demand)).ToArray();
            OpenWithoutParent = FeatureFlagReview.SelectOpenWithoutParent(demands, Rules);
        }
        DebtResponsible = responsible?.Trim() ?? "";
        DebtDemandName = demandName?.Trim() ?? "";
        DebtBoards = (Boards ?? []).Where(board => boards.Contains(board.Id, StringComparer.Ordinal)).Select(board => board.Id).ToArray();
        var filtered = FeatureFlagReview.FilterDemands(demands, Boards, DebtBoards, DebtResponsible, DebtDemandName).ToArray();
        var demandIds = filtered.Select(demand => demand.Id).ToHashSet();
        Debt = FlagDebt.Calculate(filtered, Rules, candidates.Count(candidate => demandIds.Contains(candidate.Demand.Id)), Now);
    }

    public static string Assignee(FlagWorkItem demand) =>
        FeatureFlagReview.Assignee(demand);

    public int? Age(FlagWorkItem item) => FlagDebt.Age(item, Now);

    public string BoardIds(FlagWorkItem demand) => string.Join(',', (Boards ?? [])
        .Where(board => board.Matches(demand.AreaPath)).Select(board => board.Id));
}
