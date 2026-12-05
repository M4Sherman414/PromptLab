using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Html;

namespace PromptLab.Services;

/// <summary>
/// Model cevaplarındaki Markdown'ı (kalın, italik, liste, kod bloğu, tablo...) güvenli HTML'e çevirir.
///
/// Güvenlik: model çıktısı güvenilmez kabul edilir.
/// - Ham HTML kapalıdır (DisableHtml): metindeki &lt;script&gt; vb. etiketler yazı olarak görünür.
/// - Linklerde yalnızca http, https ve mailto izinlidir; javascript: gibi adresler etkisiz bırakılır.
/// - Resimler yüklenmez, link olarak gösterilir (dış adreslerden habersiz istek atılmasın).
/// - Elemanlara rastgele özellik eklemeye izin veren GenericAttributes eklentisi bilerek kullanılmaz,
///   bu yüzden UseAdvancedExtensions yerine eklentiler tek tek seçilir.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UsePipeTables()
        .UseListExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .DisableHtml()
        .Build();

    private static readonly string[] AllowedSchemes = ["http", "https", "mailto"];

    public static IHtmlContent ToHtml(string? markdown) => new HtmlString(ToHtmlString(markdown));

    public static string ToHtmlString(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var document = Markdown.Parse(markdown, Pipeline);

        foreach (var link in document.Descendants<LinkInline>())
        {
            link.IsImage = false;
            link.Url = SafeUrl(link.Url);
            MarkExternal(link);
        }

        foreach (var autoLink in document.Descendants<AutolinkInline>())
        {
            autoLink.Url = SafeUrl(autoLink.Url) ?? string.Empty;
            MarkExternal(autoLink);
        }

        return Markdown.ToHtml(document, Pipeline);
    }

    private static string? SafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && AllowedSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase)
            ? url
            : "#";
    }

    private static void MarkExternal(MarkdownObject node)
    {
        var attributes = node.GetAttributes();
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer nofollow");
    }
}
