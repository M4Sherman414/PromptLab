using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Filters;
using PromptLab.Models;
using PromptLab.Models.ViewModels;
using PromptLab.Services;

namespace PromptLab.Controllers;

[Authorize]
public class ComparisonController : Controller
{
    private readonly ComparisonService _comparison;
    private readonly TournamentService _tournament;
    private readonly EloService _elo;
    private readonly ApplicationDbContext _db;
    private readonly ApiKeyService _apiKeys;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICompositeViewEngine _viewEngine;
    private readonly ILogger<ComparisonController> _logger;

    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web);

    public ComparisonController(
        ComparisonService comparison,
        TournamentService tournament,
        EloService elo,
        ApplicationDbContext db,
        ApiKeyService apiKeys,
        UserManager<ApplicationUser> userManager,
        ICompositeViewEngine viewEngine,
        ILogger<ComparisonController> logger)
    {
        _comparison = comparison;
        _tournament = tournament;
        _elo = elo;
        _db = db;
        _apiKeys = apiKeys;
        _userManager = userManager;
        _viewEngine = viewEngine;
        _logger = logger;
    }

    private string CurrentUserId => _userManager.GetUserId(User)!;

    // Karşılaştırma başlatma artık ana sayfadaki (Home/Index) mod seçimi üzerinden yapılır.
    [HttpGet]
    public IActionResult Index() => RedirectToAction("Index", "Home", new { mode = "compare" });

    /// <summary>
    /// AJAX ile karşılaştırmayı başlatır: Comparison ve iki bekleyen ComparisonResult kaydı açar,
    /// ardından istemci Slot A ve Slot B için paralel olarak RunSlot çağrısı yapar.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> Start(ComparisonCreateViewModel vm, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            var firstError = ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => e.ErrorMessage)
                .FirstOrDefault() ?? "Lütfen form alanlarını kontrol edin.";
            return BadRequest(new { error = firstError });
        }

        try
        {
            var request = new ComparisonRequest(
                vm.ModelAId,
                vm.ModelBId,
                vm.UserPrompt,
                vm.SystemPrompt,
                vm.Temperature,
                vm.MaxTokens,
                vm.IsBlind,
                vm.UseRandomModels);

            var comparison = await _comparison.StartComparisonAsync(CurrentUserId, request, ct);
            return Json(new
            {
                comparisonId = comparison.Id,
                isBlind = comparison.IsBlind,
                resultUrl = Url.Action(nameof(Result), new { id = comparison.Id })
            });
        }
        catch (MissingApiKeyException ex)
        {
            return Conflict(new
            {
                error = ex.Message,
                redirectUrl = Url.Action("Index", "ApiKey", new { returnUrl = Url.Action("Index", "Home", new { mode = "compare" }) })
            });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Tek bir slotu (A veya B) çalıştırır ve güncellenmiş _ComparisonResultCard partial HTML'ini döner.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> RunSlot(int id, ResultSlot slot, CancellationToken ct)
    {
        try
        {
            var result = await _comparison.ExecuteSlotAsync(id, CurrentUserId, slot, ct);
            return PartialView("_ComparisonResultCard", result);
        }
        catch (MissingApiKeyException ex)
        {
            return Conflict(new
            {
                error = ex.Message,
                redirectUrl = Url.Action("Index", "ApiKey", new { returnUrl = Url.Action(nameof(Result), new { id }) })
            });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Tek bir slotun (A veya B) cevabını Server-Sent Events (text/event-stream) olarak akıtır.
    /// Olaylar: delta (o ana kadarki cevabın Markdown'dan çevrilmiş HTML'i), replaced (model değişti),
    /// done (güncel kart HTML'i), error (hata mesajı ve kart HTML'i).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> StreamSlot(int id, ResultSlot slot, CancellationToken ct)
    {
        PreparedSlot prepared;
        try
        {
            prepared = await _comparison.PrepareSlotAsync(id, CurrentUserId, slot, ct);
        }
        catch (MissingApiKeyException ex)
        {
            return Conflict(new
            {
                error = ex.Message,
                redirectUrl = Url.Action("Index", "ApiKey", new { returnUrl = Url.Action(nameof(Result), new { id }) })
            });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Karşılaştırma kaydı bulunamadı." });
        }

        StartEventStream();
        var markdown = new MarkdownStreamBuffer();

        try
        {
            await foreach (var streamEvent in _comparison.StreamSlotAsync(prepared, ct))
            {
                switch (streamEvent)
                {
                    case ComparisonStreamDelta delta:
                        // Metin canlı olarak Markdown'dan HTML'e çevrilip gönderilir (en fazla 100 ms'de bir).
                        if (markdown.Append(delta.Text) is string partialHtml)
                        {
                            await WriteSseAsync("delta", new { html = partialHtml }, ct);
                        }
                        break;

                    case ComparisonStreamCompleted completed:
                        var html = await RenderPartialToStringAsync("_ComparisonResultCard", completed.Result);
                        await WriteSseAsync("done", new { html }, ct);
                        break;

                    case ComparisonStreamModelReplaced replaced:
                        markdown.Reset();
                        _logger.LogInformation(
                            "Karşılaştırma {ComparisonId} slot {Slot}: model hata verdi ({Reason}), yerine model {ModelId} atandı.",
                            id, slot, replaced.Reason, replaced.Result.ModelId);
                        // Bekleyen kart yeni modelle yeniden çizilir (kör modda ad yine gizli kalır).
                        var pendingHtml = await RenderPartialToStringAsync("_ComparisonResultCard", replaced.Result);
                        await WriteSseAsync("replaced", new
                        {
                            html = pendingHtml,
                            message = "Model yanıt veremedi, başka bir model deneniyor…"
                        }, ct);
                        break;
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Kullanıcı "Durdur"a bastı ya da sayfadan ayrıldı; yazılacak kimse yok.
            // (İptal, okunan akıştan OperationCanceledException ya da IOException olarak gelebilir.)
            // Normal karşılaştırmada slot yarım metniyle "durduruldu" olarak kaydedilir; böylece sayfa
            // yenilenince yeniden çalıştırılıp tekrar ücretlendirilmez. Turnuva maçı ise bekleyen
            // hâlinde kalır ve oyun ekranı yeniden açılınca kaldığı yerden çalıştırılır.
            if (prepared.Result.Comparison?.TournamentId is null)
            {
                try
                {
                    await _comparison.SaveSlotStoppedAsync(prepared.Result, markdown.Text);
                }
                catch (Exception saveEx)
                {
                    _logger.LogWarning(saveEx, "Durdurulan slot kaydedilemedi (Id {ComparisonId}, Slot {Slot}).", id, slot);
                }
            }
        }
        catch (OpenRouterException ex)
        {
            _logger.LogWarning(ex, "Karşılaştırma akış hatası (Id {ComparisonId}, Slot {Slot}, Status {Status}).",
                id, slot, ex.StatusCode);
            await _comparison.SaveSlotErrorAsync(prepared.Result, CurrentUserId, ex);

            // Turnuvada yerine geçecek model kalmadıysa rakip hükmen kazanır ve sayfa sıradaki maça geçer.
            string? walkoverUrl = null;
            if (prepared.Result.Comparison?.TournamentId is int tournamentId
                && ComparisonService.IsModelUnavailable(ex)
                && await _tournament.AwardWalkoverAsync(id, CurrentUserId, CancellationToken.None))
            {
                walkoverUrl = Url.Action("Play", "Tournament", new { id = tournamentId });
            }

            await WriteSlotErrorEventAsync(ex, id, prepared.Result, ct, walkoverUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Karşılaştırma akışında beklenmeyen hata (Id {ComparisonId}, Slot {Slot}).", id, slot);
            var wrapped = new OpenRouterException("Cevap alınırken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.", null);
            await _comparison.SaveSlotErrorAsync(prepared.Result, CurrentUserId, wrapped);
            await WriteSlotErrorEventAsync(wrapped, id, prepared.Result, ct);
        }

        return new EmptyResult();
    }

    private void StartEventStream()
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
    }

    private async Task WriteSseAsync(string eventName, object data, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(data, SseJson);
        await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    private async Task WriteSlotErrorEventAsync(
        OpenRouterException ex,
        int comparisonId,
        ComparisonResult result,
        CancellationToken ct,
        string? redirectUrl = null)
    {
        if (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            redirectUrl = Url.Action("Index", "ApiKey",
                new { returnUrl = Url.Action(nameof(Result), new { id = comparisonId }) });
        }

        try
        {
            var html = await RenderPartialToStringAsync("_ComparisonResultCard", result);
            await WriteSseAsync("error", new { message = ex.Message, html, redirectUrl }, ct);
        }
        catch (Exception writeEx) when (writeEx is OperationCanceledException or IOException)
        {
        }
    }

    private async Task<string> RenderPartialToStringAsync(string viewName, object model)
    {
        var viewResult = _viewEngine.FindView(ControllerContext, viewName, isMainPage: false);
        if (!viewResult.Success)
        {
            throw new InvalidOperationException($"'{viewName}' partial view'ı bulunamadı.");
        }

        ViewData.Model = model;
        await using var writer = new StringWriter();
        var viewContext = new ViewContext(ControllerContext, viewResult.View, ViewData, TempData, writer, new HtmlHelperOptions());
        await viewResult.View.RenderAsync(viewContext);
        return writer.ToString();
    }

    // JavaScript kapalıysa klasik form gönderimi için yedek akış.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> Create(ComparisonCreateViewModel vm, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors).First().ErrorMessage;
            return RedirectToAction("Index", "Home", new { mode = "compare" });
        }

        try
        {
            var request = new ComparisonRequest(
                vm.ModelAId,
                vm.ModelBId,
                vm.UserPrompt,
                vm.SystemPrompt,
                vm.Temperature,
                vm.MaxTokens,
                vm.IsBlind,
                vm.UseRandomModels);

            var comparison = await _comparison.CreateComparisonAsync(CurrentUserId, request, ct);
            return RedirectToAction(nameof(Result), new { id = comparison.Id });
        }
        catch (MissingApiKeyException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "ApiKey", new { returnUrl = Url.Action("Index", "Home", new { mode = "compare" }) });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "Home", new { mode = "compare" });
        }
    }

    [HttpGet]
    public async Task<IActionResult> Result(int id, CancellationToken ct)
    {
        var comparison = await _comparison.GetComparisonAsync(id, CurrentUserId, ct);
        if (comparison is null)
        {
            return NotFound();
        }

        var keyStatus = (await _apiKeys.CheckStoredKeyAsync(CurrentUserId, ct)).Status;
        ViewBag.HasApiKey = keyStatus is ApiKeyStatus.Valid or ApiKeyStatus.Unknown;
        return View(comparison);
    }

    /// <summary>
    /// Karşılaştırmaya oy kaydeder; kör moddaysa modellerin Elo puanını ve sayaçlarını günceller.
    /// JSON döner: html = _VoteResult partial'ı (#vote-result-container alanına yerleşir),
    /// cards = slot başına güncel _ComparisonResultCard HTML'i (kör modda model adları açılır).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Vote(int comparisonId, VoteChoice? choice, CancellationToken ct)
    {
        if (choice is null || !ModelState.IsValid || !Enum.IsDefined(choice.Value))
        {
            return BadRequest(new { error = "Geçersiz oy seçimi." });
        }

        var comparison = await _db.Comparisons
            .Include(c => c.ComparisonResults)
            .Include(c => c.Vote)
            .FirstOrDefaultAsync(c => c.Id == comparisonId && c.UserId == CurrentUserId, ct);

        if (comparison is null)
        {
            return NotFound(new { error = "Karşılaştırma bulunamadı." });
        }

        if (comparison.Vote is not null)
        {
            return Conflict(new { error = "Bu karşılaştırma için zaten oy verdiniz." });
        }

        var resultA = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.A);
        var resultB = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.B);
        if (resultA is null || resultB is null || resultA.Output is null || resultB.Output is null)
        {
            return BadRequest(new { error = "İki modelin de cevabı tamamlanmadan oy verilemez." });
        }

        if (!string.IsNullOrWhiteSpace(resultA.Error) || !string.IsNullOrWhiteSpace(resultB.Error))
        {
            return BadRequest(new { error = "Modellerden biri hata verdiği için bu karşılaştırmada oylama yapılamaz." });
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var eloChange = await _elo.ApplyVoteAsync(comparison, resultA.ModelId, resultB.ModelId, choice.Value, ct);

        _db.Votes.Add(new Vote
        {
            ComparisonId = comparison.Id,
            Choice = choice.Value,
            VotedAt = DateTime.UtcNow,
            EloChangeA = eloChange?.ChangeA,
            EloChangeB = eloChange?.ChangeB
        });

        try
        {
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Aynı anda gelen ikinci oy, Vote.ComparisonId üzerindeki tekil indekse takılır.
            _logger.LogWarning(ex, "Oy kaydedilemedi (Id {ComparisonId}).", comparisonId);
            return Conflict(new { error = "Bu karşılaştırma için zaten oy verdiniz." });
        }

        var updated = await _comparison.GetComparisonAsync(comparison.Id, CurrentUserId, ct);
        if (updated is null)
        {
            return NotFound(new { error = "Karşılaştırma bulunamadı." });
        }

        // Kartlar oy sonrası hâliyle (kör modda gerçek model adları açılmış) yeniden render edilir,
        // böylece sayfa yenilenmeden güncellenebilirler.
        ViewData["IsBlind"] = updated.IsBlind;
        ViewData["HasVote"] = true;

        var cards = new Dictionary<string, string>();
        foreach (var result in updated.ComparisonResults)
        {
            cards[result.Slot.ToString()] = await RenderPartialToStringAsync("_ComparisonResultCard", result);
        }

        var html = await RenderPartialToStringAsync("_VoteResult", updated);
        return Json(new { html, cards });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var deleted = await _comparison.DeleteComparisonAsync(id, CurrentUserId, ct);
        var isAjax = RequireApiKeyFilter.IsAjax(Request);

        if (!deleted)
        {
            if (isAjax)
            {
                return NotFound(new { error = "Karşılaştırma bulunamadı." });
            }

            TempData["Error"] = "Karşılaştırma bulunamadı.";
            return RedirectToAction("Index", "Chat");
        }

        if (isAjax)
        {
            return Ok(new { deleted = true });
        }

        TempData["Message"] = "Karşılaştırma silindi.";
        return RedirectToAction("Index", "Chat");
    }
}
