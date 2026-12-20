using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Models;

namespace PromptLab.Services;

public record ComparisonRequest(
    int ModelAId,
    int ModelBId,
    string UserPrompt,
    string? SystemPrompt = null,
    double? Temperature = null,
    int? MaxTokens = null,
    bool IsBlind = false,
    bool UseRandomModels = false);

/// <summary>Akışa hazır tek bir karşılaştırma slotu (A veya B).</summary>
public record PreparedSlot(
    ComparisonResult Result,
    string? ApiKey,
    IReadOnlyList<OpenRouterMessage> Messages,
    bool IsAlreadyCompleted);

public abstract record ComparisonStreamEvent;

public sealed record ComparisonStreamDelta(string Text) : ComparisonStreamEvent;

public sealed record ComparisonStreamCompleted(ComparisonResult Result) : ComparisonStreamEvent;

/// <summary>Slottaki model hata verdi ve yerine yeni bir rastgele model atandı; akış yeni modelle baştan başlıyor.</summary>
public sealed record ComparisonStreamModelReplaced(ComparisonResult Result, string Reason) : ComparisonStreamEvent;

public class ComparisonService
{
    /// <summary>Rastgele modda bir slot için en fazla kaç kez yeni model denenir.</summary>
    private const int MaxModelReplacements = 3;

    /// <summary>
    /// Kullanıcı akışı durdurduğunda slotun Error alanına yazılan metin. Error dolu olduğu için
    /// slot tamamlanmış sayılır (sayfa yenilenince yeniden çalıştırılmaz) ve oylama kapanır.
    /// </summary>
    public const string StoppedError = "Kullanıcı tarafından durduruldu.";

    public static bool IsStopped(ComparisonResult? result) => result?.Error == StoppedError;

    private readonly ApplicationDbContext _db;
    private readonly OpenRouterClient _client;
    private readonly ApiKeyService _apiKeys;

    public ComparisonService(ApplicationDbContext db, OpenRouterClient client, ApiKeyService apiKeys)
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

    public Task<List<Comparison>> GetUserComparisonsAsync(string userId, CancellationToken ct = default)
    {
        return _db.Comparisons
            .AsNoTracking()
            .Include(c => c.ComparisonResults.OrderBy(r => r.Slot))
                .ThenInclude(r => r.ModelCatalog)
            .Include(c => c.Vote)
            .Where(c => c.UserId == userId && c.TournamentId == null)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);
    }

    public Task<Comparison?> GetComparisonAsync(int comparisonId, string userId, CancellationToken ct = default)
    {
        return _db.Comparisons
            .AsNoTracking()
            .Include(c => c.ComparisonResults.OrderBy(r => r.Slot))
                .ThenInclude(r => r.ModelCatalog)
            .Include(c => c.Vote)
            .FirstOrDefaultAsync(c => c.Id == comparisonId && c.UserId == userId, ct);
    }

    public async Task<bool> DeleteComparisonAsync(int comparisonId, string userId, CancellationToken ct = default)
    {
        var comparison = await _db.Comparisons
            .FirstOrDefaultAsync(c => c.Id == comparisonId && c.UserId == userId, ct);

        if (comparison is null)
        {
            return false;
        }

        _db.Comparisons.Remove(comparison);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Karşılaştırmayı ve iki model için bekleyen (henüz yanıtlanmamış) slot kayıtlarını oluşturur.
    /// İstemci ardından iki slotu paralel olarak çalıştırabilir.
    /// </summary>
    public async Task<Comparison> StartComparisonAsync(
        string userId,
        ComparisonRequest request,
        CancellationToken ct = default)
    {
        var (modelA, modelB, apiKey, trimmedSystem, trimmedPrompt) =
            await PrepareComparisonAsync(userId, request, ct);

        _ = apiKey; // Anahtar varlığı doğrulandı.

        var comparison = new Comparison
        {
            UserId = userId,
            SystemPrompt = trimmedSystem,
            UserPrompt = trimmedPrompt,
            Temperature = request.Temperature,
            MaxTokens = request.MaxTokens,
            IsBlind = request.IsBlind,
            UseRandomModels = request.UseRandomModels,
            CreatedAt = DateTime.UtcNow,
            ComparisonResults = new List<ComparisonResult>
            {
                new() { ModelId = modelA.Id, Slot = ResultSlot.A },
                new() { ModelId = modelB.Id, Slot = ResultSlot.B }
            }
        };

        _db.Comparisons.Add(comparison);
        await _db.SaveChangesAsync(ct);

        foreach (var result in comparison.ComparisonResults)
        {
            result.ModelCatalog = result.ModelId == modelA.Id ? modelA : modelB;
        }

        return comparison;
    }

    /// <summary>
    /// Daha önce oluşturulmuş bir karşılaştırmanın tek bir slotunu (A veya B) çalıştırıp sonucu kaydeder.
    /// Slot zaten tamamlanmışsa tekrar istek atmaz.
    /// </summary>
    public async Task<ComparisonResult> ExecuteSlotAsync(
        int comparisonId,
        string userId,
        ResultSlot slot,
        CancellationToken ct = default)
    {
        var result = await _db.ComparisonResults
            .Include(r => r.Comparison)
            .ThenInclude(c => c!.Vote)
            .Include(r => r.ModelCatalog)
            .FirstOrDefaultAsync(
                r => r.ComparisonId == comparisonId
                     && r.Slot == slot
                     && r.Comparison != null
                     && r.Comparison.UserId == userId,
                ct);

        if (result is null || result.Comparison is null || result.ModelCatalog is null)
        {
            throw new KeyNotFoundException("Karşılaştırma kaydı bulunamadı.");
        }

        if (result.Output is not null || result.Error is not null)
        {
            return result;
        }

        var apiKey = await _apiKeys.GetDecryptedKeyAsync(userId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MissingApiKeyException();
        }

        var messages = BuildMessages(result.Comparison.SystemPrompt, result.Comparison.UserPrompt);
        await PopulateResultAsync(
            result,
            userId,
            apiKey,
            result.ModelCatalog,
            messages,
            result.Comparison.Temperature,
            result.Comparison.MaxTokens,
            ct);

        await _db.SaveChangesAsync(ct);
        return result;
    }

    /// <summary>
    /// SSE akışı başlamadan önce slotu, sahipliği ve API anahtarını doğrular.
    /// Akış başlamadan oluşan hatalar normal HTTP durum kodu (404, 409) olarak döner.
    /// </summary>
    public async Task<PreparedSlot> PrepareSlotAsync(
        int comparisonId,
        string userId,
        ResultSlot slot,
        CancellationToken ct = default)
    {
        var result = await _db.ComparisonResults
            .Include(r => r.Comparison)
            .ThenInclude(c => c!.Vote)
            .Include(r => r.ModelCatalog)
            .FirstOrDefaultAsync(
                r => r.ComparisonId == comparisonId
                     && r.Slot == slot
                     && r.Comparison != null
                     && r.Comparison.UserId == userId,
                ct);

        if (result is null || result.Comparison is null || result.ModelCatalog is null)
        {
            throw new KeyNotFoundException("Karşılaştırma kaydı bulunamadı.");
        }

        if (result.Output is not null || result.Error is not null)
        {
            return new PreparedSlot(result, null, Array.Empty<OpenRouterMessage>(), true);
        }

        var apiKey = await _apiKeys.GetDecryptedKeyAsync(userId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MissingApiKeyException();
        }

        var messages = BuildMessages(result.Comparison.SystemPrompt, result.Comparison.UserPrompt);
        return new PreparedSlot(result, apiKey, messages, false);
    }

    /// <summary>
    /// Tek bir slotun cevabını OpenRouter üzerinden parça parça akıtır; akış başarıyla bitince
    /// TTFT dahil tüm ölçümleri ve metni veritabanına kaydeder.
    /// Rastgele modda model henüz metin üretmeden "kullanılamıyor" türünde bir hata verirse
    /// (404, 408, 429, 502, 503) slota yeni bir rastgele ücretsiz model atanır ve akış onunla yeniden başlar.
    /// </summary>
    public async IAsyncEnumerable<ComparisonStreamEvent> StreamSlotAsync(
        PreparedSlot prepared,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (prepared.IsAlreadyCompleted)
        {
            yield return new ComparisonStreamCompleted(prepared.Result);
            yield break;
        }

        var result = prepared.Result;
        var comparison = result.Comparison!;
        var triedModelIds = new HashSet<int>();
        var replacements = 0;
        // Rastgele karşılaştırmalarda ve turnuva maçlarında hata veren model yedek bir modelle değiştirilir.
        var canReplaceModel = comparison.UseRandomModels || comparison.TournamentId is not null;

        while (true)
        {
            var model = result.ModelCatalog!;
            triedModelIds.Add(model.Id);

            var receivedContent = false;
            OpenRouterException? replaceableError = null;

            await using (var stream = _client.StreamChatAsync(
                                 prepared.ApiKey!,
                                 model.OpenRouterModelId,
                                 prepared.Messages,
                                 comparison.Temperature,
                                 comparison.MaxTokens,
                                 ct)
                             .GetAsyncEnumerator(ct))
            {
                while (true)
                {
                    OpenRouterStreamEvent streamEvent;
                    try
                    {
                        if (!await stream.MoveNextAsync())
                        {
                            break;
                        }

                        streamEvent = stream.Current;
                    }
                    catch (OpenRouterException ex) when (
                        canReplaceModel
                        && !receivedContent
                        && replacements < MaxModelReplacements
                        && IsModelUnavailable(ex))
                    {
                        replaceableError = ex;
                        break;
                    }

                    switch (streamEvent)
                    {
                        case OpenRouterStreamDelta delta:
                            receivedContent = true;
                            yield return new ComparisonStreamDelta(delta.Text);
                            break;

                        case OpenRouterStreamCompleted completed:
                            var elapsedMs = completed.Result.LatencyMs ?? 0;
                            ApplyCompletedResult(result, model, completed.Result, elapsedMs);
                            await _db.SaveChangesAsync(CancellationToken.None);
                            yield return new ComparisonStreamCompleted(result);
                            break;
                    }
                }
            }

            if (replaceableError is null)
            {
                yield break;
            }

            var replacement = await AssignReplacementModelAsync(result, comparison, triedModelIds, ct);
            if (replacement is null)
            {
                // Denenecek başka model kalmadı: asıl hatayı olduğu gibi kaydedilmek üzere ilet.
                ExceptionDispatchInfo.Throw(replaceableError);
            }

            replacements++;

            yield return new ComparisonStreamModelReplaced(result, replaceableError.Message);
        }
    }

    /// <summary>
    /// Modelin kendisinden kaynaklanan, başka bir modelle denenince düzelebilecek hatalar.
    /// 400: Parametreler formda doğrulandığı için içerik gelmeden alınan 400 modele özgüdür
    /// (ör. yalnızca tool çağrısı yapabilen modeller "non-empty 'tools' array" ister).
    /// </summary>
    public static bool IsModelUnavailable(OpenRouterException ex) => (int?)ex.StatusCode switch
    {
        400 or 404 or 408 or 429 or 502 or 503 => true,
        _ => false
    };

    /// <summary>
    /// Slota yedek bir model atar ve kaydeder; atanacak model kalmadıysa null döner.
    /// Elle seçilmiş turnuvada dışarıdan model gelmez: hata veren aday elenir, yerine kullanıcının sıradaki adayı geçer.
    /// Rastgele karşılaştırma ve rastgele turnuvada yedek, aktif ücretsiz modeller arasından seçilir;
    /// turnuvada yedek, düşen modelin aday kaydını (sıra ve kral durumu dahil) devralır.
    /// </summary>
    private async Task<ModelCatalog?> AssignReplacementModelAsync(
        ComparisonResult result,
        Comparison comparison,
        HashSet<int> triedModelIds,
        CancellationToken ct)
    {
        if (comparison.TournamentId is int tournamentId)
        {
            var isRandomTournament = await _db.Tournaments
                .Where(t => t.Id == tournamentId)
                .Select(t => t.UseRandomModels)
                .FirstAsync(ct);

            if (!isRandomTournament)
            {
                return await AssignNextCandidateAsync(result, comparison, tournamentId, triedModelIds, ct);
            }
        }

        var failedModelId = result.ModelId;
        var failedModel = result.ModelCatalog;

        for (var attempt = 0; attempt < MaxModelReplacements; attempt++)
        {
            var replacement = await PickFreeReplacementModelAsync(result, comparison, triedModelIds, ct);
            if (replacement is null)
            {
                return null;
            }

            TournamentCandidate? candidate = null;
            if (comparison.TournamentId is int tid)
            {
                candidate = await _db.TournamentCandidates
                    .FirstOrDefaultAsync(c => c.TournamentId == tid && c.ModelId == failedModelId, ct);
                if (candidate is not null)
                {
                    candidate.ModelId = replacement.Id;
                }
            }

            result.ModelId = replacement.Id;
            result.ModelCatalog = replacement;

            try
            {
                await _db.SaveChangesAsync(CancellationToken.None);
                return replacement;
            }
            catch (DbUpdateException)
            {
                // A ve B slotları aynı yedeği aynı anda seçti (benzersiz index): geri al, başka model dene.
                triedModelIds.Add(replacement.Id);
                result.ModelId = failedModelId;
                result.ModelCatalog = failedModel;
                _db.Entry(result).State = EntityState.Unchanged;
                if (candidate is not null)
                {
                    candidate.ModelId = failedModelId;
                    _db.Entry(candidate).State = EntityState.Unchanged;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Elle seçilmiş turnuvada hata veren adayı eler ve slota, bu maçta oynamayan sıradaki bekleyen adayı koyar.
    /// Bekleyen aday kalmadıysa null döner (maç hükmen sonuçlandırılır).
    /// </summary>
    private async Task<ModelCatalog?> AssignNextCandidateAsync(
        ComparisonResult result,
        Comparison comparison,
        int tournamentId,
        HashSet<int> triedModelIds,
        CancellationToken ct)
    {
        var otherSlotModelIds = await _db.ComparisonResults
            .AsNoTracking()
            .Where(r => r.ComparisonId == result.ComparisonId && r.Slot != result.Slot)
            .Select(r => r.ModelId)
            .ToListAsync(ct);

        var candidates = await _db.TournamentCandidates
            .Include(c => c.ModelCatalog)
            .Where(c => c.TournamentId == tournamentId)
            .OrderBy(c => c.SeedOrder)
            .ToListAsync(ct);

        var next = candidates.FirstOrDefault(c =>
            c.Status == TournamentCandidateStatus.Waiting
            && c.ModelCatalog is { IsActive: true }
            && !triedModelIds.Contains(c.ModelId)
            && !otherSlotModelIds.Contains(c.ModelId));

        if (next is null)
        {
            return null;
        }

        var failed = candidates.FirstOrDefault(c => c.ModelId == result.ModelId);
        if (failed is not null)
        {
            failed.Status = TournamentCandidateStatus.Eliminated;
            failed.EliminatedRound = comparison.RoundNumber;
        }

        result.ModelId = next.ModelId;
        result.ModelCatalog = next.ModelCatalog;
        await _db.SaveChangesAsync(CancellationToken.None);
        return next.ModelCatalog;
    }

    /// <summary>
    /// Slot için daha önce denenmemiş, diğer slotta ve (turnuvadaysa) turnuvada olmayan rastgele bir aktif ücretsiz model seçer.
    /// </summary>
    private async Task<ModelCatalog?> PickFreeReplacementModelAsync(
        ComparisonResult result,
        Comparison comparison,
        HashSet<int> triedModelIds,
        CancellationToken ct)
    {
        var excludedIds = await _db.ComparisonResults
            .AsNoTracking()
            .Where(r => r.ComparisonId == result.ComparisonId && r.Slot != result.Slot)
            .Select(r => r.ModelId)
            .ToListAsync(ct);

        if (comparison.TournamentId is int tournamentId)
        {
            excludedIds.AddRange(await _db.TournamentCandidates
                .AsNoTracking()
                .Where(c => c.TournamentId == tournamentId)
                .Select(c => c.ModelId)
                .ToListAsync(ct));
        }

        var candidates = await _db.ModelCatalogs
            .Where(m => m.IsActive && m.IsFree
                        && !triedModelIds.Contains(m.Id)
                        && !excludedIds.Contains(m.Id))
            .ToListAsync(ct);

        return candidates.Count == 0 ? null : candidates[Random.Shared.Next(candidates.Count)];
    }

    /// <summary>
    /// Akış sırasında hata alan slotun hata bilgisini kaydeder (diğer modelin cevabı etkilenmez).
    /// </summary>
    public async Task SaveSlotErrorAsync(ComparisonResult result, string userId, HttpRequestException ex)
    {
        if (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _apiKeys.ForgetCheck(userId);
        }

        result.Error = FormatHttpError(ex);
        await _db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>
    /// Akışı durdurulan slotu kaydeder: o ana kadar gelen yarım metin Output'a, durdurma bilgisi Error'a yazılır.
    /// Token ve maliyet bilgisi yoktur, çünkü OpenRouter bunları yalnızca cevap tamamlanınca gönderir.
    /// Slot bu arada tamamlandıysa ya da hata aldıysa dokunulmaz.
    /// </summary>
    public async Task SaveSlotStoppedAsync(ComparisonResult result, string partialText)
    {
        if (result.Output is not null || result.Error is not null)
        {
            return;
        }

        result.Output = string.IsNullOrWhiteSpace(partialText) ? null : partialText;
        result.Error = StoppedError;
        await _db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>
    /// Aynı prompt'u iki aktif modele paralel olarak gönderir, gelen cevapları ve ölçümleri
    /// Comparison + iki adet ComparisonResult kaydı olarak veritabanına yazar.
    /// </summary>
    public async Task<Comparison> CreateComparisonAsync(
        string userId,
        ComparisonRequest request,
        CancellationToken ct = default)
    {
        var (modelA, modelB, apiKey, trimmedSystem, trimmedPrompt) =
            await PrepareComparisonAsync(userId, request, ct);

        var messages = BuildMessages(trimmedSystem, trimmedPrompt);

        // DbContext thread-safe olmadığı için paralel görevler yalnızca HTTP çağrısı yapar;
        // veritabanı kaydı iki görev de bittikten sonra tek seferde yapılır.
        var resultA = new ComparisonResult { ModelId = modelA.Id, Slot = ResultSlot.A };
        var resultB = new ComparisonResult { ModelId = modelB.Id, Slot = ResultSlot.B };

        await Task.WhenAll(
            PopulateResultAsync(resultA, userId, apiKey, modelA, messages, request.Temperature, request.MaxTokens, ct),
            PopulateResultAsync(resultB, userId, apiKey, modelB, messages, request.Temperature, request.MaxTokens, ct));

        var comparison = new Comparison
        {
            UserId = userId,
            SystemPrompt = trimmedSystem,
            UserPrompt = trimmedPrompt,
            Temperature = request.Temperature,
            MaxTokens = request.MaxTokens,
            IsBlind = request.IsBlind,
            UseRandomModels = request.UseRandomModels,
            CreatedAt = DateTime.UtcNow,
            ComparisonResults = new List<ComparisonResult> { resultA, resultB }
        };

        _db.Comparisons.Add(comparison);
        await _db.SaveChangesAsync(ct);

        resultA.ModelCatalog = modelA;
        resultB.ModelCatalog = modelB;

        return comparison;
    }

    private async Task<(ModelCatalog ModelA, ModelCatalog ModelB, string ApiKey, string? SystemPrompt, string UserPrompt)>
        PrepareComparisonAsync(string userId, ComparisonRequest request, CancellationToken ct)
    {
        ValidateRequest(request);

        ModelCatalog modelA;
        ModelCatalog modelB;

        if (request.UseRandomModels)
        {
            var freeModels = await _db.ModelCatalogs
                .AsNoTracking()
                .Where(m => m.IsActive && m.IsFree)
                .ToListAsync(ct);
            if (freeModels.Count < 2)
            {
                throw new InvalidOperationException("Rastgele seçim için en az 2 aktif ücretsiz model bulunmalıdır.");
            }
            var firstIndex = Random.Shared.Next(freeModels.Count);
            var secondIndex = Random.Shared.Next(freeModels.Count - 1);
            if (secondIndex >= firstIndex)
            {
                secondIndex++;
            }
            modelA = freeModels[firstIndex];
            modelB = freeModels[secondIndex];
        }

        else
        {
            var models = await _db.ModelCatalogs
                .AsNoTracking()
                .Where(m => m.IsActive && (m.Id == request.ModelAId || m.Id == request.ModelBId))
                .ToDictionaryAsync(m => m.Id, ct);
            if (!models.TryGetValue(request.ModelAId, out modelA!) ||
                !models.TryGetValue(request.ModelBId, out modelB!))
            {
                throw new InvalidOperationException("Seçilen modellerden biri bulunamadı veya aktif değil.");
            }
        }

        // Kör modda kullanıcı modelleri kendi seçmiş olsa bile A/B slotlarını rastgele karıştır.
        if (request.IsBlind && Random.Shared.Next(2) == 1)
        {
            (modelA, modelB) = (modelB, modelA);
        }

        var apiKey = await _apiKeys.GetDecryptedKeyAsync(userId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MissingApiKeyException();
        }

        var trimmedPrompt = request.UserPrompt.Trim();
        var trimmedSystem = string.IsNullOrWhiteSpace(request.SystemPrompt)
            ? null
            : request.SystemPrompt.Trim();

        return (modelA, modelB, apiKey, trimmedSystem, trimmedPrompt);
    }

    private async Task PopulateResultAsync(
        ComparisonResult target,
        string userId,
        string apiKey,
        ModelCatalog model,
        IReadOnlyList<OpenRouterMessage> messages,
        double? temperature,
        int? maxTokens,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await _client.ChatAsync(
                apiKey,
                model.OpenRouterModelId,
                messages,
                ct,
                temperature,
                maxTokens);

            stopwatch.Stop();
            ApplyCompletedResult(target, model, response, (int)stopwatch.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                _apiKeys.ForgetCheck(userId);
            }

            target.LatencyMs = (int)stopwatch.ElapsedMilliseconds;
            target.Error = FormatHttpError(ex);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            stopwatch.Stop();
            target.LatencyMs = (int)stopwatch.ElapsedMilliseconds;
            target.Error = "Model isteği zaman aşımına uğradı.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            target.LatencyMs = (int)stopwatch.ElapsedMilliseconds;
            target.Error = $"Model yanıtı alınırken beklenmeyen bir hata oluştu: {ex.Message}";
        }
    }

    private static void ValidateRequest(ComparisonRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.UserPrompt))
        {
            throw new ArgumentException("Prompt boş olamaz.", nameof(request));
        }

        if (!request.UseRandomModels && request.ModelAId == request.ModelBId)
        {
            throw new ArgumentException("Karşılaştırma için iki farklı model seçmelisiniz.", nameof(request));
        }

        if (request.Temperature is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Temperature değeri 0 ile 2 arasında olmalıdır.");
        }

        if (request.MaxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Maksimum token sayısı 0'dan büyük olmalıdır.");
        }
    }

    private static List<OpenRouterMessage> BuildMessages(string? systemPrompt, string userPrompt)
    {
        var messages = new List<OpenRouterMessage>(2);
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new OpenRouterMessage("system", systemPrompt));
        }

        messages.Add(new OpenRouterMessage("user", userPrompt));
        return messages;
    }

    private static void ApplyCompletedResult(
        ComparisonResult target,
        ModelCatalog model,
        OpenRouterChatResult response,
        int elapsedMs)
    {
        var estimatedCost = response.Cost
            ?? CalculateEstimatedCost(model, response.PromptTokens, response.CompletionTokens);

        double? tokensPerSecond = elapsedMs > 0 && response.CompletionTokens > 0
            ? Math.Round(response.CompletionTokens / (elapsedMs / 1000.0), 2)
            : null;

        target.Output = response.Content;
        target.LatencyMs = elapsedMs;
        target.TimeToFirstTokenMs = response.TimeToFirstTokenMs;
        target.InputTokens = response.PromptTokens;
        target.OutputTokens = response.CompletionTokens;
        target.TokensPerSecond = tokensPerSecond;
        target.EstimatedCost = estimatedCost;
        target.Error = null;
    }

    private static decimal CalculateEstimatedCost(ModelCatalog model, int promptTokens, int completionTokens)
    {
        var inputCost = (promptTokens / 1_000_000m) * model.InputPricePerMillion;
        var outputCost = (completionTokens / 1_000_000m) * model.OutputPricePerMillion;
        return inputCost + outputCost;
    }

    private static string FormatHttpError(HttpRequestException ex) =>
        ex is OpenRouterException ? ex.Message : OpenRouterException.UserMessageFor(ex.StatusCode);
}
