using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Dashboard.Pages;

[HtmlTargetElement("a")]
public sealed class NewTabLinkTagHelper : TagHelper
{
    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!output.Attributes.TryGetAttribute("href", out var href))
            return;

        var request = ViewContext.HttpContext.Request;
        if (!Uri.TryCreate(UriHelper.BuildAbsolute(request.Scheme, request.Host), UriKind.Absolute, out var origin)
            || !Uri.TryCreate(origin, href.Value?.ToString(), out var destination)
            || destination.Scheme is not ("http" or "https")
            || (destination.Scheme == origin.Scheme && destination.IdnHost == origin.IdnHost && destination.Port == origin.Port))
            return;

        output.Attributes.SetAttribute("target", "_blank");
        output.Attributes.SetAttribute("rel", "noopener noreferrer");
    }
}
