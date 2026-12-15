using System.Net.Http.Json;
using System.Text.Json;
using Dashboard.FeatureFlags;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private async Task<FlagBoard[]?> LoadFlagBoards(FeatureFlagsOptions rules, CancellationToken token)
    {
        var project = Uri.EscapeDataString(_settings.Project.Trim());
        var teamNames = rules.Teams.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            return await Cached(("flag-boards", OrganizationUrl, project, JsonSerializer.Serialize(teamNames.Order())), async () =>
            {
                var teams = (await ReadPages<FlagTeamDto>($"projects/{project}/teams", [], PageKind.Offset, token, OrganizationUrl))
                    .Where(team => !string.IsNullOrWhiteSpace(team.Id) && !string.IsNullOrWhiteSpace(team.Name)
                        && (teamNames.Count == 0 || teamNames.Contains(team.Name)))
                    .OrderBy(team => team.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                var boards = new FlagBoard[teams.Length];
                await Parallel.ForEachAsync(Enumerable.Range(0, teams.Length), Parallelism(token), async (index, ct) =>
                {
                    var team = teams[index];
                    var scope = $"{OrganizationUrl}/{project}/{Uri.EscapeDataString(team.Id)}";
                    using var response = await http.GetAsync(ApiUrl("work/teamsettings/teamfieldvalues", [], scope: scope), ct);
                    response.EnsureSuccessStatusCode();
                    var settings = await response.Content.ReadFromJsonAsync<FlagBoardSettingsDto>(cancellationToken: ct)
                        ?? throw new JsonException("O Azure DevOps não retornou as áreas do board.");
                    boards[index] = new(team.Id, team.Name, (settings.Values ?? [])
                        .Where(area => !string.IsNullOrWhiteSpace(area.Value))
                        .Select(area => new FlagBoardArea(area.Value.TrimEnd('\\'), area.IncludeChildren)).ToArray());
                });
                return boards;
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            return null;
        }
    }

    private sealed record FlagTeamDto(string Id, string Name);
    private sealed record FlagBoardSettingsDto(FlagBoardAreaDto[]? Values);
    private sealed record FlagBoardAreaDto(string Value, bool IncludeChildren);
}
