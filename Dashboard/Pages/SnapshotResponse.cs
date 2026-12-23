using System.Globalization;
using Dashboard.Metrics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Dashboard.Pages;

public sealed record RepositoryFilterPayload(string[]? Repositories);

internal static class SnapshotResponse
{
    public static IActionResult? Status<T>(PageModel page, Snapshot<T> snapshot, string? version) where T : class
    {
        var currentVersion = snapshot.Version.ToString(CultureInfo.InvariantCulture);
        page.Response.Headers["X-Snapshot-Version"] = currentVersion;
        page.Response.Headers["X-Snapshot-Updated"] = snapshot.Updated?.ToString("O", CultureInfo.InvariantCulture) ?? "";
        page.Response.Headers["X-Snapshot-State"] = snapshot.Refreshing ? "refreshing" : snapshot.Failed ? "failed" : "ready";
        return snapshot.Data is null ? new JsonResult(new { state = snapshot.Failed ? "failed" : "refreshing" }) { StatusCode = 202 }
            : version == currentVersion ? new StatusCodeResult(204) : null;
    }

    public static async Task<JsonResult> RenderAsync(PageModel page, string name)
    {
        var services = page.HttpContext.RequestServices;
        var engine = services.GetRequiredService<ICompositeViewEngine>();
        var view = engine.FindView(page.PageContext, name, isMainPage: false).View
            ?? throw new InvalidOperationException($"Partial view not found: {name}");
        using var writer = new StringWriter(CultureInfo.CurrentCulture);
        await view.RenderAsync(new ViewContext(page.PageContext, view, page.ViewData,
            page.TempData, writer, new HtmlHelperOptions()));
        return new JsonResult(new { html = writer.ToString() });
    }
}
