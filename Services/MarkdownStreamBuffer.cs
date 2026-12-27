using System.Diagnostics;
using System.Text;

namespace PromptLab.Services;

/// <summary>
/// Akış sırasında gelen metin parçalarını biriktirir ve Markdown'ı canlı olarak HTML'e çevirir.
/// Cevabın tamamı her seferinde yeniden çevrildiği için çıktı, cevap bitince gösterilen hâliyle birebir aynıdır
/// (aynı güvenli <see cref="MarkdownRenderer"/> kullanılır).
/// Uzun cevaplarda aynı HTML'i yüzlerce kez göndermemek için en fazla <see cref="Interval"/> aralıkla çevirir;
/// ilk parça beklemeden çevrilir ki ilk kelimeler hemen görünsün.
/// </summary>
public sealed class MarkdownStreamBuffer
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private readonly StringBuilder _text = new();
    private long? _lastRenderTimestamp;

    /// <summary>Parçayı ekler; çevirme zamanı geldiyse güncel HTML'i, gelmediyse null döner.</summary>
    public string? Append(string text)
    {
        _text.Append(text);

        if (_lastRenderTimestamp is long last && Stopwatch.GetElapsedTime(last) < Interval)
        {
            return null;
        }

        _lastRenderTimestamp = Stopwatch.GetTimestamp();
        return MarkdownRenderer.ToHtmlString(_text.ToString());
    }

    /// <summary>O ana kadar biriken ham metin (akış durdurulunca yarım cevabı kaydetmek için).</summary>
    public string Text => _text.ToString();

    /// <summary>Model değiştiğinde (yeniden deneme) birikmiş metni temizler.</summary>
    public void Reset()
    {
        _text.Clear();
        _lastRenderTimestamp = null;
    }
}
