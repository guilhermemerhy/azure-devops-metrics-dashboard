using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dashboard.Metrics;

public sealed partial class AzureDevOpsClient
{
    private async Task<(double? Review, double? Pickup)?> GetReviewTimes(PullRequestDto pr, CancellationToken token)
    {
        if (pr.ClosedDate is not { } mergedAt || string.IsNullOrWhiteSpace(pr.CreatedBy?.Id))
            return (null, null);
        var path = $"git/repositories/{Uri.EscapeDataString(pr.Repository.Id)}/pullRequests/{pr.PullRequestId}/threads";
        using var response = await http.GetAsync(ApiUrl(path, []), token);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        var threads = (await response.Content.ReadFromJsonAsync<Envelope<ReviewThreadDto>>(cancellationToken: token))?.Value ?? [];
        var activities = new List<DateTimeOffset>();
        var approvals = new List<DateTimeOffset>();

        bool IsReviewer(string? id) => !string.IsNullOrWhiteSpace(id) && !SameId(id, pr.CreatedBy.Id);
        bool InReviewWindow(DateTimeOffset at) => at >= pr.CreationDate && at <= mergedAt;

        foreach (var thread in threads.Where(t => !t.IsDeleted))
        {
            string? Property(string key) => thread.Properties?.GetValueOrDefault(key)?.Value switch
            {
                { ValueKind: JsonValueKind.String } value => value.GetString(),
                { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
                _ => null
            };
            if (SameId(Property("CodeReviewThreadType"), "VoteUpdate")
                && IsReviewer(Property("CodeReviewVotedByTfId")) && thread.PublishedDate is { } voteAt && InReviewWindow(voteAt)
                && int.TryParse(Property("CodeReviewVoteResult"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vote)
                && vote != 0)
            {
                activities.Add(voteAt);
                if (vote is 5 or 10)
                    approvals.Add(voteAt);
            }

            foreach (var comment in thread.Comments ?? [])
                if (!comment.IsDeleted && SameId(comment.CommentType, "text") && IsReviewer(comment.Author?.Id)
                    && comment.PublishedDate is { } commentedAt && InReviewWindow(commentedAt))
                    activities.Add(commentedAt);
        }

        double? pickup = activities.Count == 0 ? null : (activities.Min() - pr.CreationDate).TotalHours;
        if (approvals.Count == 0)
            return (null, pickup);
        var reviewEnd = approvals.Max();
        var reviewStart = activities.Where(at => at < reviewEnd).DefaultIfEmpty(pr.CreationDate).Min();
        return ((reviewEnd - reviewStart).TotalHours, pickup);
    }

    private sealed record ReviewPropertyDto([property: JsonPropertyName("$value")] JsonElement Value);
    private sealed record ReviewCommentDto(string? CommentType, IdentityDto? Author, DateTimeOffset? PublishedDate, bool IsDeleted);
    private sealed record ReviewThreadDto(DateTimeOffset? PublishedDate, Dictionary<string, ReviewPropertyDto>? Properties,
        ReviewCommentDto[]? Comments, bool IsDeleted);
}
