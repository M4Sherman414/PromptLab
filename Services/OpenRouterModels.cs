using System.Text.Json.Serialization;

namespace PromptLab.Services;

// Model listesi: GET /models
public class OpenRouterModelList
{
    [JsonPropertyName("data")]
    public List<OpenRouterModel> Data { get; set; } = new();
}

public class OpenRouterModel
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;
    
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("pricing")]
    public OpenRouterPricing? Pricing { get; set; }

    [JsonPropertyName("architecture")]
    public OpenRouterArchitecture? Architecture { get; set; }
}

public class OpenRouterArchitecture
{
    // Modelin ürettiği çıktı türleri: "text", "image", "audio" ...
    [JsonPropertyName("output_modalities")]
    public List<string>? OutputModalities { get; set; }
}

public class OpenRouterPricing
{
    [JsonPropertyName("prompt")]
    public string? Prompt { get; set; }

    [JsonPropertyName("completion")]
    public string? Completion { get; set; }
}

// Cevap isteği: POST /chat/completions
public record OpenRouterMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

public class OpenRouterChatRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public IEnumerable<OpenRouterMessage> Messages { get; set; } = Array.Empty<OpenRouterMessage>();

    [JsonPropertyName("stream")]
    public bool Stream { get; set; }

    [JsonPropertyName("temperature")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Temperature { get; set; }

    [JsonPropertyName("max_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxTokens { get; set; }

    // Streaming'de son parçada usage (token, cost) bilgisinin gelmesini ister.
    [JsonPropertyName("usage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpenRouterUsageOptions? Usage { get; set; }
}

public class OpenRouterUsageOptions
{
    [JsonPropertyName("include")]
    public bool Include { get; set; } = true;
}

public class OpenRouterChatResponse
{
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("choices")]
    public List<OpenRouterChoice> Choices { get; set; } = new();

    [JsonPropertyName("usage")]
    public OpenRouterUsage? Usage { get; set; }
}

public class OpenRouterChoice
{
    [JsonPropertyName("message")]
    public OpenRouterMessage? Message { get; set; }

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; set; }
}

public class OpenRouterUsage
{
    [JsonPropertyName("prompt_tokens")]
    public int PromptTokens { get; set; }

    [JsonPropertyName("completion_tokens")]
    public int CompletionTokens { get; set; }

    [JsonPropertyName("total_tokens")]
    public int TotalTokens { get; set; }

    [JsonPropertyName("cost")]
    public decimal? Cost { get; set; }
}

// Uygulamanın geri kalanına göre dönen sade sonuç
public class OpenRouterChatResult
{
    public string Content { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? FinishReason { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public decimal? Cost { get; set; }

    // Yalnızca streaming'de dolar.
    public int? LatencyMs { get; set; }
    public int? TimeToFirstTokenMs { get; set; }
}

// Streaming: POST /chat/completions (stream: true) cevabındaki her "data:" satırı
public class OpenRouterStreamChunk
{
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("choices")]
    public List<OpenRouterStreamChoice>? Choices { get; set; }

    [JsonPropertyName("usage")]
    public OpenRouterUsage? Usage { get; set; }

    // Akış ortasında hata olursa OpenRouter bu alanı doldurur (finish_reason = "error").
    [JsonPropertyName("error")]
    public System.Text.Json.JsonElement? Error { get; set; }
}

public class OpenRouterStreamChoice
{
    [JsonPropertyName("delta")]
    public OpenRouterStreamDeltaContent? Delta { get; set; }

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; set; }
}

public class OpenRouterStreamDeltaContent
{
    [JsonPropertyName("content")]
    public string? Content { get; set; }
}

// StreamChatAsync'in dışarıya verdiği olaylar
public abstract record OpenRouterStreamEvent;

/// <summary>Modelden gelen yeni metin parçası.</summary>
public sealed record OpenRouterStreamDelta(string Text) : OpenRouterStreamEvent;

/// <summary>Akış bitti: birleşmiş cevap, usage, süre ve ilk token süresi.</summary>
public sealed record OpenRouterStreamCompleted(OpenRouterChatResult Result) : OpenRouterStreamEvent;

// Anahtar bilgisi: GET /key (kredi harcamaz, anahtarın geçerliliğini kontrol etmek için)
public class OpenRouterKeyResponse
{
    [JsonPropertyName("data")]
    public OpenRouterKeyInfo? Data { get; set; }
}

public class OpenRouterKeyInfo
{
    [JsonPropertyName("label")]
    public string? Label { get; set; }

    // null = limitsiz
    [JsonPropertyName("limit")]
    public decimal? Limit { get; set; }

    [JsonPropertyName("limit_remaining")]
    public decimal? LimitRemaining { get; set; }

    [JsonPropertyName("usage")]
    public decimal? Usage { get; set; }

    [JsonPropertyName("is_free_tier")]
    public bool IsFreeTier { get; set; }
}
