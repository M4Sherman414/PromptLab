using System.Net;
using System.Text.Json;

namespace PromptLab.Services;

/// <summary>
/// OpenRouter'dan gelen hataları kullanıcıya gösterilebilecek Türkçe bir mesajla taşır.
///
/// HttpRequestException'dan türediği için mevcut <c>catch (HttpRequestException ex)</c> blokları
/// ve <c>ex.StatusCode</c> kontrolleri değişmeden çalışmaya devam eder.
/// <see cref="Exception.Message"/> kullanıcıya gösterilecek mesajdır; OpenRouter'ın ham hata metni
/// <see cref="Detail"/> alanında tutulur (loglamak için).
/// </summary>
public class OpenRouterException : HttpRequestException
{
    /// <summary>OpenRouter'ın döndürdüğü ham hata mesajı (varsa).</summary>
    public string? Detail { get; }

    /// <summary>Hata akış başladıktan sonra, cevabın ortasında mı geldi?</summary>
    public bool IsMidStream { get; init; }

    public OpenRouterException(string message, HttpStatusCode? statusCode, string? detail = null, Exception? inner = null)
        : base(message, inner, statusCode)
    {
        Detail = detail;
    }

    public static OpenRouterException FromStatus(HttpStatusCode? statusCode, string? detail = null) =>
        new(UserMessageFor(statusCode, detail), statusCode, detail);

    public static OpenRouterException Timeout(Exception? inner = null) =>
        new(UserMessageFor(HttpStatusCode.RequestTimeout), HttpStatusCode.RequestTimeout, null, inner);

    public static OpenRouterException ConnectionLost(Exception? inner = null) =>
        new("OpenRouter ile bağlantı cevabın ortasında koptu. Lütfen tekrar deneyin.", null, inner?.Message, inner)
        {
            IsMidStream = true
        };

    /// <summary>
    /// HTTP durum koduna göre kullanıcıya gösterilecek mesaj.
    /// Karşılaştırma ekranı da aynı mesajları kullanabilsin diye public.
    /// </summary>
    public static string UserMessageFor(HttpStatusCode? statusCode, string? detail = null)
    {
        var code = (int?)statusCode;
        return code switch
        {
            400 => string.IsNullOrWhiteSpace(detail)
                ? "OpenRouter isteği geçersiz buldu (400)."
                : $"OpenRouter isteği geçersiz buldu (400): {detail}",
            401 => "OpenRouter API anahtarınızı tanımadı (401). Lütfen anahtarınızı güncelleyin.",
            402 => "OpenRouter hesabınızda yeterli kredi yok (402). Ücretsiz bir model seçin ya da hesabınıza kredi yükleyin.",
            403 => "İstek OpenRouter tarafından reddedildi (403). Prompt içerik denetimine takılmış olabilir.",
            404 => "Seçilen model OpenRouter üzerinde bulunamadı (404). Model kaldırılmış ya da adı değişmiş olabilir.",
            408 => "Model zamanında cevap vermedi, istek zaman aşımına uğradı. Lütfen tekrar deneyin.",
            429 => "Model şu anda istek limitine ulaştı (429). Ücretsiz modellerde kota hızlı dolar; biraz bekleyip tekrar deneyin ya da başka bir model seçin.",
            502 => "Model sağlayıcısı şu anda cevap veremiyor (502). Biraz sonra tekrar deneyin ya da başka bir model seçin.",
            503 => "Bu model için şu anda uygun bir sağlayıcı yok (503). Biraz sonra tekrar deneyin ya da başka bir model seçin.",
            >= 500 => $"OpenRouter tarafında geçici bir hata oluştu ({code}). Lütfen tekrar deneyin.",
            null => string.IsNullOrWhiteSpace(detail)
                ? "OpenRouter isteği başarısız oldu."
                : $"OpenRouter isteği başarısız oldu: {detail}",
            _ => string.IsNullOrWhiteSpace(detail)
                ? $"OpenRouter isteği başarısız oldu ({code})."
                : $"OpenRouter isteği başarısız oldu ({code}): {detail}"
        };
    }

    /// <summary>
    /// OpenRouter hata gövdesinden mesajı ve kodu çıkarır:
    /// <c>{"error": {"code": 429, "message": "..."}}</c>. Biçim farklıysa ham metni döner.
    /// </summary>
    public static (int? Code, string? Message) ParseErrorBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error))
            {
                return ParseErrorElement(error);
            }
        }
        catch (JsonException)
        {
            // JSON değil: ham metin kullanılır.
        }

        return (null, Truncate(body.Trim(), 300));
    }

    /// <summary>Akış içinde gelen <c>"error"</c> nesnesinden kodu ve mesajı okur.</summary>
    public static (int? Code, string? Message) ParseErrorElement(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object)
        {
            return (null, error.ValueKind == JsonValueKind.String ? error.GetString() : null);
        }

        int? code = null;
        if (error.TryGetProperty("code", out var codeElement))
        {
            if (codeElement.ValueKind == JsonValueKind.Number && codeElement.TryGetInt32(out var number))
            {
                code = number;
            }
            else if (codeElement.ValueKind == JsonValueKind.String && int.TryParse(codeElement.GetString(), out number))
            {
                code = number;
            }
        }

        string? message = error.TryGetProperty("message", out var messageElement)
                          && messageElement.ValueKind == JsonValueKind.String
            ? messageElement.GetString()
            : null;

        return (code, message is null ? null : Truncate(message, 300));
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
