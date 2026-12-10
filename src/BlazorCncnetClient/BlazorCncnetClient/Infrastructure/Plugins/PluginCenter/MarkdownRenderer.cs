using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace BlazorCncnetClient.Infrastructure.Plugins;

public sealed class MarkdownRenderer
{
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UsePipeTables().DisableHtml().Build();

    public string Render(string markdown, Uri readmeUrl)
    {
        var document = Markdown.Parse(markdown, _pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToArray())
        {
            // Inspect the parsed destination (after Markdown escapes and entities are decoded).
            var target = link.GetDynamicUrl is null ? link.Url : link.GetDynamicUrl();
            link.GetDynamicUrl = null;
            link.Url = WebUrl(target);
            // Present image destinations as links to avoid automatic third-party requests.
            link.IsImage = false;
            if (link.Url is not null) SetExternal(link);
        }
        foreach (var auto in document.Descendants<AutolinkInline>().ToArray())
        {
            string? dest = auto.IsEmail ? null : WebUrl(auto.Url);
            if (dest is null)
            {
                auto.ReplaceBy(new LiteralInline(auto.Url));
                continue;
            }
            auto.Url = dest;
            SetExternal(auto);
        }
        return document.ToHtml(_pipeline);

        string? WebUrl(string? target) => !string.IsNullOrWhiteSpace(target) &&
            Uri.TryCreate(readmeUrl, target, out var uri) &&
            uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 &&
            !target.Contains('\\') && !target.Any(char.IsControl) ? uri.AbsoluteUri : null;

        static void SetExternal(Inline link)
        {
            var attributes = link.GetAttributes();
            attributes.AddProperty("target", "_blank");
            attributes.AddProperty("rel", "noopener noreferrer");
        }
    }
}
