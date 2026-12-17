using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Dashboard.Pages;

[HtmlTargetElement("a")]
public sealed class NewTabLinkTagHelper : TagHelper
{
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!output.Attributes.ContainsName("href"))
            return;

        output.Attributes.SetAttribute("target", "_blank");
        output.Attributes.SetAttribute("rel", "noopener noreferrer");
    }
}
