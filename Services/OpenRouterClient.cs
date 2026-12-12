using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace PromptLab.Services;

public class OpenRouterClient
{
    /// <summary>
    /// Akış sırasında bu süre boyunca hiç satır gelmezse (": OPENROUTER PROCESSING" yorumları dahil)
    /// istek zaman aşımına uğramış sayılır.
    /// HttpClient.Timeout (Program.cs, 120 sn) ResponseHeadersRead ile yalnızca başlıklar gelene
    /// kadar geçerlidir; akışın gövdesini bu süre korur.
    /// </summary>
    private static readonly TimeSpan StreamIdleTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;

    public OpenRouterClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<List<OpenRouterModel>> GetModelsAsync(CancellationToken ct = default)
    {
        var result = await _http.GetFromJsonAsync<OpenRouterModelList>("models",ct);
        return result?.Data ?? new List<OpenRouterModel>();
    }

    /// <summary>
    /// Anahtarı OpenRouter'a doğrulatır (GET /key, kredi harcamaz).
    /// Anahtar tanınmıyorsa (401) null döner; diğer hatalarda HttpRequestException fırlatır.
    /// </summary>
    public async Task<OpenRouterKeyInfo?> GetKeyInfoAsync(string apiKey, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "key");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            return null;
        }

        await EnsureSuccessAsync(response, ct);
        var body = await response.Content.ReadFromJsonAsync<OpenRouterKeyResponse>(ct);
        return body?.Data ?? new OpenRouterKeyInfo();
    }

    public async Task<OpenRouterChatResult> ChatAsync(
        string apiKey,
        string model,
        IEnumerable<OpenRouterMessage> messages,
        CancellationToken ct = default,
        double? temperature = null,
        int? maxTokens = null)
    {
        using var request = BuildChatRequest(apiKey, model, messages, stream: false, temperature, maxTokens);
        using var response = await _http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);

        var body = await response.Content.ReadFromJsonAsync<OpenRouterChatResponse>(ct) 
        ?? throw new InvalidOperationException("OpenRouter boş bir cevap döndürdü.");

        var choice = body.Choices.FirstOrDefault();

        return new OpenRouterChatResult
        {
            Content = choice?.Message?.Content ?? string.Empty,
            Model = body.Model,
            FinishReason = choice?.FinishReason,
            PromptTokens = body.Usage?.PromptTokens ?? 0,
            CompletionTokens = body.Usage?.CompletionTokens ?? 0,
            TotalTokens = body.Usage?.TotalTokens ?? 0,
            Cost = body.Usage?.Cost
        };
    }

    /// <summary>
    /// Cevabı Server-Sent Events olarak parça parça okur.
    /// Her metin parçası için <see cref="OpenRouterStreamDelta"/>, en sonda bir kez
    /// <see cref="OpenRouterStreamCompleted"/> döner.
    ///
    /// - "data:" satırları okunur, ":" ile başlayan yorum satırları (keep-alive) atlanır.
    /// - "data: [DONE]" akışı bitirir.
    /// - Usage (token, cost) son parçadan alınır.
    /// - Akış ortasında gelen hata ve istek öncesi HTTP hataları <see cref="OpenRouterException"/> olarak fırlatılır.
    /// - İlk metin parçasının gelme süresi (TTFT) ve toplam süre ölçülür.
    /// </summary>
    public async IAsyncEnumerable<OpenRouterStreamEvent> StreamChatAsync(
        string apiKey,
        string model,
        IEnumerable<OpenRouterMessage> messages,
        double? temperature = null,
        int? maxTokens = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = BuildChatRequest(apiKey, model, messages, stream: true, temperature, maxTokens);

        var stopwatch = Stopwatch.StartNew();
        using var response = await SendForStreamAsync(request, ct);
        await EnsureSuccessAsync(response, ct);

        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(body, Encoding.UTF8);
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var content = new StringBuilder();
        int? timeToFirstTokenMs = null;
        OpenRouterUsage? usage = null;
        string? finishReason = null;
        string? actualModel = null;
        var receivedDone = false;

        while (true)
        {
            // Her satırda süre yeniden başlar: yalnızca uzun sessizlik zaman aşımı sayılır.
            idleCts.CancelAfter(StreamIdleTimeout);
            var line = await ReadLineAsync(reader, idleCts.Token, ct);
            if (line is null)
            {
                break; // Sunucu bağlantıyı kapattı.
            }

            // Boş satır olay ayırıcıdır; ":" ile başlayanlar yorumdur (": OPENROUTER PROCESSING").
            if (line.Length == 0 || line[0] == ':' || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line.AsSpan(5).Trim().ToString();
            if (data == "[DONE]")
            {
                receivedDone = true;
                break;
            }

            var chunk = ParseChunk(data);
            if (chunk is null)
            {
                continue;
            }

            var choice = chunk.Choices?.FirstOrDefault();

            if (chunk.Error is { } error && error.ValueKind != JsonValueKind.Null)
            {
                throw StreamError(error);
            }

            if (choice?.FinishReason == "error")
            {
                throw new OpenRouterException("Model cevabı üretirken bir hata oluştu.", null) { IsMidStream = true };
            }

            actualModel ??= chunk.Model;
            if (chunk.Usage is not null)
            {
                usage = chunk.Usage;
            }

            if (choice?.FinishReason is not null)
            {
                finishReason = choice.FinishReason;
            }

            var text = choice?.Delta?.Content;
            if (!string.IsNullOrEmpty(text))
            {
                timeToFirstTokenMs ??= (int)stopwatch.ElapsedMilliseconds;
                content.Append(text);
                yield return new OpenRouterStreamDelta(text);
            }
        }

        stopwatch.Stop();

        // [DONE] gelmeden ve hiçbir bitiş sebebi olmadan kopan akış eksik bir cevaptır.
        if (!receivedDone && finishReason is null)
        {
            throw OpenRouterException.ConnectionLost();
        }

        yield return new OpenRouterStreamCompleted(new OpenRouterChatResult
        {
            Content = content.ToString(),
            Model = actualModel,
            FinishReason = finishReason,
            PromptTokens = usage?.PromptTokens ?? 0,
            CompletionTokens = usage?.CompletionTokens ?? 0,
            TotalTokens = usage?.TotalTokens ?? 0,
            Cost = usage?.Cost,
            LatencyMs = (int)stopwatch.ElapsedMilliseconds,
            TimeToFirstTokenMs = timeToFirstTokenMs
        });
    }

    private async Task<HttpResponseMessage> SendForStreamAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            // ResponseHeadersRead: gövdenin tamamını beklemeden, başlıklar gelir gelmez okumaya başlanır.
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw OpenRouterException.Timeout(ex);
        }
    }

    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken idleToken, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(idleToken);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw OpenRouterException.Timeout(ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException && !ct.IsCancellationRequested)
        {
            throw OpenRouterException.ConnectionLost(ex);
        }
    }

    private static OpenRouterStreamChunk? ParseChunk(string data)
    {
        try
        {
            return JsonSerializer.Deserialize<OpenRouterStreamChunk>(data);
        }
        catch (JsonException)
        {
            return null; // Tanınmayan satır atlanır.
        }
    }

    private static OpenRouterException StreamError(JsonElement error)
    {
        var (code, message) = OpenRouterException.ParseErrorElement(error);
        var status = code is >= 100 and <= 599 ? (System.Net.HttpStatusCode?)code : null;
        return new OpenRouterException(OpenRouterException.UserMessageFor(status, message), status, message)
        {
            IsMidStream = true
        };
    }

    private static HttpRequestMessage BuildChatRequest(
        string apiKey,
        string model,
        IEnumerable<OpenRouterMessage> messages,
        bool stream,
        double? temperature = null,
        int? maxTokens = null)
    {
        var payload = new OpenRouterChatRequest
        {
            Model = model,
            Messages = messages,
            Stream = stream,
            Temperature = temperature,
            MaxTokens = maxTokens,
            Usage = stream ? new OpenRouterUsageOptions() : null
        };

        var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var errorBody = await response.Content.ReadAsStringAsync(ct);
        var (_, detail) = OpenRouterException.ParseErrorBody(errorBody);
        throw OpenRouterException.FromStatus(response.StatusCode, detail);
    }
}