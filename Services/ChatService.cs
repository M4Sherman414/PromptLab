using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Models;

namespace PromptLab.Services;

public record ChatTurnResult(ChatMessage UserMessage, ChatMessage AssistantMessage);

/// <summary>Gönderilmeye hazır bir sohbet turu: oturum, çözülmüş anahtar ve modele gidecek mesajlar.</summary>
public record ChatTurn(
    ChatSession Session,
    string ApiKey,
    string Prompt,
    IReadOnlyList<OpenRouterMessage> RequestMessages);

public abstract record ChatStreamEvent;

public sealed record ChatStreamDelta(string Text) : ChatStreamEvent;

public sealed record ChatStreamCompleted(ChatTurnResult Turn) : ChatStreamEvent;

public class MissingApiKeyException : InvalidOperationException
{
    public MissingApiKeyException()
        : base("Sohbet edebilmek için önce bir OpenRouter API anahtarı kaydetmelisiniz.")
    {
    }
}

public class ChatService
{
    private readonly ApplicationDbContext _db;
    private readonly OpenRouterClient _client;
    private readonly ApiKeyService _apiKeys;

    public ChatService(ApplicationDbContext db, OpenRouterClient client, ApiKeyService apiKeys)
    {
        _db = db;
        _client = client;
        _apiKeys = apiKeys;
    }

    public Task<List<ModelCatalog>> GetActiveModelsAsync(CancellationToken ct = default)
    {
        return _db.ModelCatalogs
            .AsNoTracking()
            .Where(m => m.IsActive)
            .OrderByDescending(m => m.IsFree)
            .ThenBy(m => m.DisplayName)
            .ToListAsync(ct);
    }

    public Task<List<ChatSession>> GetUserSessionsAsync(string userId, CancellationToken ct = default)
    {
        return _db.ChatSessions
            .AsNoTracking()
            .Include(s => s.ModelCatalog)
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.UpdatedAt)
            .ToListAsync(ct);
    }

    public Task<ChatSession?> GetSessionAsync(int sessionId, string userId, CancellationToken ct = default)
    {
        return _db.ChatSessions
            .AsNoTracking()
            .Include(s => s.ModelCatalog)
            .Include(s => s.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct);
    }

    public async Task<bool> DeleteSessionAsync(int sessionId, string userId, CancellationToken ct = default)
    {
        var session = await _db.ChatSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct);

        if (session is null)
        {
            return false;
        }

        _db.ChatSessions.Remove(session);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> HasApiKeyAsync(string userId)
    {
        return !string.IsNullOrWhiteSpace(await _apiKeys.GetDecryptedKeyAsync(userId));
    }

    public async Task<ChatSession> CreateSessionAsync(
        string userId,
        int modelId,
        string? systemPrompt = null,
        CancellationToken ct = default)
    {
        var model = await _db.ModelCatalogs
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == modelId && m.IsActive, ct);

        if (model is null)
        {
            throw new InvalidOperationException("Seçilen model bulunamadı veya aktif değil.");
        }

        var now = DateTime.UtcNow;
        var session = new ChatSession
        {
            UserId = userId,
            ModelId = modelId,
            Title = "Yeni sohbet",
            SystemPrompt = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.ChatSessions.Add(session);
        await _db.SaveChangesAsync(ct);

        session.ModelCatalog = model;
        return session;
    }

    /// <summary>
    /// Akışsız gönderim. JavaScript kapalıyken formun normal POST'u bunu kullanır.
    /// </summary>
    public async Task<ChatTurnResult> SendMessageAsync(
        int sessionId,
        string userId,
        string userPrompt,
        CancellationToken ct = default)
    {
        var turn = await PrepareTurnAsync(sessionId, userId, userPrompt, ct);

        var stopwatch = Stopwatch.StartNew();
        var result = await _client.ChatAsync(turn.ApiKey, turn.Session.ModelCatalog!.OpenRouterModelId, turn.RequestMessages, ct);
        stopwatch.Stop();
        result.LatencyMs = (int)stopwatch.ElapsedMilliseconds;

        return await SaveTurnAsync(turn, result, ct);
    }

    /// <summary>
    /// Mesaj göndermeden önceki kontroller: oturum kullanıcıya ait mi, mesaj boş mu, API anahtarı var mı.
    /// Akış başlamadan çağrılır; böylece bu hatalar normal HTTP cevabı (404, 409...) olarak dönebilir.
    /// </summary>
    public async Task<ChatTurn> PrepareTurnAsync(
        int sessionId,
        string userId,
        string userPrompt,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            throw new ArgumentException("Mesaj boş olamaz.", nameof(userPrompt));
        }

        var session = await _db.ChatSessions
            .Include(s => s.ModelCatalog)
            .Include(s => s.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct);

        if (session is null || session.ModelCatalog is null)
        {
            throw new KeyNotFoundException("Sohbet oturumu bulunamadı.");
        }

        var apiKey = await _apiKeys.GetDecryptedKeyAsync(userId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MissingApiKeyException();
        }

        var trimmedPrompt = userPrompt.Trim();
        return new ChatTurn(session, apiKey, trimmedPrompt, BuildOpenRouterMessages(session, trimmedPrompt));
    }

    /// <summary>
    /// Cevabı parça parça döner. Akış başarıyla biterse kullanıcı mesajı ve cevap kaydedilir,
    /// en sonda <see cref="ChatStreamCompleted"/> gelir.
    /// Akış hatayla biterse hiçbir şey kaydedilmez; kullanıcı aynı mesajı tekrar gönderebilir.
    /// Kullanıcı akışı durdurursa ya da sayfadan ayrılırsa yarım cevabı controller
    /// <see cref="SaveStoppedTurnAsync"/> ile kaydeder.
    /// </summary>
    public async IAsyncEnumerable<ChatStreamEvent> StreamTurnAsync(
        ChatTurn turn,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var streamEvent in _client.StreamChatAsync(
                           turn.ApiKey, turn.Session.ModelCatalog!.OpenRouterModelId, turn.RequestMessages, ct: ct))
        {
            switch (streamEvent)
            {
                case OpenRouterStreamDelta delta:
                    yield return new ChatStreamDelta(delta.Text);
                    break;

                case OpenRouterStreamCompleted completed:
                    // Cevap üretildi ve ücretlendirildi: kullanıcı tam bu anda sayfadan ayrılsa bile kaydedilir.
                    var saved = await SaveTurnAsync(turn, completed.Result, CancellationToken.None);
                    yield return new ChatStreamCompleted(saved);
                    break;
            }
        }
    }

    private Task<ChatTurnResult> SaveTurnAsync(ChatTurn turn, OpenRouterChatResult result, CancellationToken ct)
    {
        var estimatedCost = result.Cost
            ?? CalculateEstimatedCost(turn.Session.ModelCatalog!, result.PromptTokens, result.CompletionTokens);

        return SaveMessagesAsync(turn, new ChatMessage
        {
            Content = result.Content,
            InputTokens = result.PromptTokens,
            OutputTokens = result.CompletionTokens,
            LatencyMs = result.LatencyMs,
            TimeToFirstTokenMs = result.TimeToFirstTokenMs,
            EstimatedCost = estimatedCost
        }, ct);
    }

    /// <summary>
    /// Kullanıcı akışı durdurduğunda (ya da sayfadan ayrıldığında) mesajı ve o ana kadar gelen yarım cevabı kaydeder.
    /// Cevap IsStopped olarak işaretlenir; token, latency ve maliyet bilgisi yoktur, çünkü OpenRouter bunları
    /// yalnızca cevap tamamlanınca gönderir. Henüz hiç metin gelmediyse hiçbir şey kaydedilmez
    /// (kullanıcı aynı mesajı tekrar gönderebilir).
    /// </summary>
    public async Task<ChatTurnResult?> SaveStoppedTurnAsync(ChatTurn turn, string partialContent)
    {
        if (string.IsNullOrWhiteSpace(partialContent))
        {
            return null;
        }

        return await SaveMessagesAsync(turn, new ChatMessage
        {
            Content = partialContent,
            IsStopped = true
        }, CancellationToken.None);
    }

    /// <summary>Kullanıcı mesajını ve verilen asistan cevabını oturuma ekleyip kaydeder.</summary>
    private async Task<ChatTurnResult> SaveMessagesAsync(ChatTurn turn, ChatMessage assistantMessage, CancellationToken ct)
    {
        var session = turn.Session;

        var userCreatedAt = DateTime.UtcNow;
        var userMessage = new ChatMessage
        {
            ChatSessionId = session.Id,
            Role = ChatRole.User,
            Content = turn.Prompt,
            CreatedAt = userCreatedAt
        };

        var assistantCreatedAt = DateTime.UtcNow;
        if (assistantCreatedAt <= userCreatedAt)
        {
            assistantCreatedAt = userCreatedAt.AddTicks(1);
        }

        assistantMessage.ChatSessionId = session.Id;
        assistantMessage.Role = ChatRole.Assistant;
        assistantMessage.CreatedAt = assistantCreatedAt;

        if (session.Messages.Count == 0 && session.Title == "Yeni sohbet")
        {
            session.Title = BuildTitle(turn.Prompt);
        }

        session.UpdatedAt = assistantCreatedAt;

        _db.ChatMessages.Add(userMessage);
        _db.ChatMessages.Add(assistantMessage);
        await _db.SaveChangesAsync(ct);

        return new ChatTurnResult(userMessage, assistantMessage);
    }

    private static List<OpenRouterMessage> BuildOpenRouterMessages(ChatSession session, string newUserPrompt)
    {
        var messages = new List<OpenRouterMessage>();

        if (!string.IsNullOrWhiteSpace(session.SystemPrompt))
        {
            messages.Add(new OpenRouterMessage("system", session.SystemPrompt));
        }

        foreach (var message in session.Messages.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id))
        {
            messages.Add(new OpenRouterMessage(ToOpenRouterRole(message.Role), message.Content));
        }

        messages.Add(new OpenRouterMessage("user", newUserPrompt));
        return messages;
    }

    private static string ToOpenRouterRole(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.User => "user",
        ChatRole.Assistant => "assistant",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Desteklenmeyen sohbet rolü.")
    };

    private static decimal CalculateEstimatedCost(ModelCatalog model, int promptTokens, int completionTokens)
    {
        var inputCost = (promptTokens / 1_000_000m) * model.InputPricePerMillion;
        var outputCost = (completionTokens / 1_000_000m) * model.OutputPricePerMillion;
        return inputCost + outputCost;
    }

    private static string BuildTitle(string prompt)
    {
        var singleLine = string.Join(' ', prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length <= 60)
        {
            return singleLine;
        }

        return singleLine[..57] + "...";
    }
}
