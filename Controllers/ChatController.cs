using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using PromptLab.Filters;
using PromptLab.Models;
using PromptLab.Models.ViewModels;
using PromptLab.Services;

namespace PromptLab.Controllers;

[Authorize]
public class ChatController : Controller
{
    private readonly ChatService _chat;
    private readonly ComparisonService _comparison;
    private readonly ApiKeyService _apiKeys;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICompositeViewEngine _viewEngine;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<ChatController> _logger;

    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web);

    public ChatController(
        ChatService chat,
        ComparisonService comparison,
        ApiKeyService apiKeys,
        UserManager<ApplicationUser> userManager,
        ICompositeViewEngine viewEngine,
        IWebHostEnvironment env,
        ILogger<ChatController> logger)
    {
        _chat = chat;
        _comparison = comparison;
        _apiKeys = apiKeys;
        _userManager = userManager;
        _viewEngine = viewEngine;
        _env = env;
        _logger = logger;
    }

    private string CurrentUserId => _userManager.GetUserId(User)!;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        // DbContext eşzamanlı sorgu desteklemediği için sırayla çekilir.
        var sessions = await _chat.GetUserSessionsAsync(CurrentUserId, ct);
        var comparisons = await _comparison.GetUserComparisonsAsync(CurrentUserId, ct);

        var items = new List<ChatHistoryItem>(sessions.Count + comparisons.Count);

        foreach (var session in sessions)
        {
            items.Add(new ChatHistoryItem
            {
                Id = session.Id,
                Kind = HistoryItemKind.Chat,
                Title = session.Title,
                ModelSummary = session.ModelCatalog?.DisplayName ?? "Bilinmeyen model",
                IsFreeOnly = session.ModelCatalog?.IsFree == true,
                ActivityAt = session.UpdatedAt
            });
        }

        foreach (var comparison in comparisons)
        {
            var resultA = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.A);
            var resultB = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.B);
            var hideModels = comparison.IsBlind && comparison.Vote is null;
            var modelAName = resultA?.ModelCatalog?.DisplayName ?? "Model A";
            var modelBName = resultB?.ModelCatalog?.DisplayName ?? "Model B";

            items.Add(new ChatHistoryItem
            {
                Id = comparison.Id,
                Kind = HistoryItemKind.Comparison,
                Title = BuildComparisonTitle(comparison.UserPrompt),
                ModelSummary = hideModels ? "Model A vs Model B (Kör mod)" : $"{modelAName} vs {modelBName}",
                IsFreeOnly = !hideModels && resultA?.ModelCatalog?.IsFree == true && resultB?.ModelCatalog?.IsFree == true,
                HasError = !string.IsNullOrWhiteSpace(resultA?.Error) || !string.IsNullOrWhiteSpace(resultB?.Error),
                IsStopped = ComparisonService.IsStopped(resultA) || ComparisonService.IsStopped(resultB),
                IsPending = (resultA is not null && resultA.Output is null && string.IsNullOrWhiteSpace(resultA.Error))
                            || (resultB is not null && resultB.Output is null && string.IsNullOrWhiteSpace(resultB.Error)),
                ActivityAt = comparison.CreatedAt
            });
        }

        var vm = new ChatHistoryViewModel
        {
            Items = items.OrderByDescending(i => i.ActivityAt).ToList(),
            ChatCount = sessions.Count,
            ComparisonCount = comparisons.Count
        };

        return View(vm);
    }

    private static string BuildComparisonTitle(string prompt)
    {
        var singleLine = string.Join(' ', prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length <= 80)
        {
            return singleLine;
        }

        return singleLine[..77] + "...";
    }


    [HttpGet]
    public IActionResult Create() => RedirectToAction("Index", "Home");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> Create(NewChatViewModel vm, CancellationToken ct)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors).First().ErrorMessage;
            return RedirectToAction("Index", "Home");
        }

        try
        {
            var session = await _chat.CreateSessionAsync(CurrentUserId, vm.SelectedModelId, vm.SystemPrompt, ct);
            
            TempData["PendingPrompt"] = vm.Prompt.Trim();
            return RedirectToAction(nameof(Session), new { id = session.Id });
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "Home");
        }
    }

    [HttpGet]
    public async Task<IActionResult> Session(int id, CancellationToken ct)
    {
        var session = await _chat.GetSessionAsync(id, CurrentUserId, ct);
        if (session is null)
        {
            return NotFound();
        }

        var keyStatus = (await _apiKeys.CheckStoredKeyAsync(CurrentUserId, ct)).Status;
        ViewBag.HasApiKey = keyStatus is ApiKeyStatus.Valid or ApiKeyStatus.Unknown;
        ViewBag.KeyStatus = keyStatus;
        return View(session);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> SendMessage(int id, string prompt, CancellationToken ct)
    {

        var isAjax = RequireApiKeyFilter.IsAjax(Request);

        if (string.IsNullOrWhiteSpace(prompt))
        {
            const string emptyMessage = "Boş mesaj gönderilemez.";
            if (isAjax)
            {
                return BadRequest(new { error = emptyMessage });
            }

            TempData["Error"] = emptyMessage;
            return RedirectToAction(nameof(Session), new { id });
        }

        try
        {
            var turn = await _chat.SendMessageAsync(id, CurrentUserId, prompt, ct);

            if (isAjax)
            {

                ViewData["ModelName"] = turn.AssistantMessage.ChatSession?.ModelCatalog?.DisplayName;

                return PartialView("_ChatMessage", turn.AssistantMessage);
            }
        }
        catch (MissingApiKeyException ex)
        {
            if (isAjax)
            {
                return Conflict(new { error = ex.Message, redirectUrl = Url.Action("Index", "ApiKey") });
            }

            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "ApiKey");
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            
            _apiKeys.ForgetCheck(CurrentUserId);
            const string invalidKey = "OpenRouter API anahtarınızı tanımadı (401). Lütfen anahtarınızı güncelleyin.";
            var apiKeyUrl = Url.Action("Index", "ApiKey", new { returnUrl = Url.Action(nameof(Session), new { id }) });
            if (isAjax)
            {
                return Conflict(new { error = invalidKey, redirectUrl = apiKeyUrl });
            }

            TempData["Error"] = invalidKey;
            return Redirect(apiKeyUrl!);
        }
        catch (HttpRequestException ex)
        {
            var errorMessage = ex is OpenRouterException
                ? ex.Message
                : $"OpenRouter isteği başarısız oldu: {ex.Message}";
            if (isAjax)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new { error = errorMessage });
            }

            TempData["Error"] = errorMessage;
        }

        return RedirectToAction(nameof(Session), new { id });
    }

    /// <summary>
    /// Mesajı gönderir ve model cevabını Server-Sent Events (text/event-stream) olarak akıtır.
    /// Tarayıcı tarafı (chat.js) isteği fetch ile POST eder; EventSource kullanılmaz çünkü
    /// yalnızca GET isteği atabilir ve anti-forgery token gönderemez.
    ///
    /// Olaylar:
    ///   event: delta  data: {"html": "..."}                         o ana kadarki cevap (Markdown'dan çevrilmiş, en fazla 100 ms'de bir)
    ///   event: done   data: {"html": "...", "title": "...", ...}    cevap kaydedildi
    ///   event: error  data: {"message": "...", "status": 429, ...}  akış hatayla bitti, hiçbir şey kaydedilmedi
    ///
    /// Akış başlamadan oluşan hatalar (boş mesaj, sohbet yok, anahtar yok) SendMessage ile aynı
    /// şekilde JSON ve HTTP durum kodu olarak döner.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> StreamMessage(int id, string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return BadRequest(new { error = "Boş mesaj gönderilemez." });
        }

        // Yalnızca geliştirme ortamında: "/hata 429" gibi bir mesaj, OpenRouter'a gitmeden o hatayı
        // gösterir. Gösterimde hata mesajlarını kota beklemeden sergilemek için.
        if (_env.IsDevelopment() && TryParseSimulatedError(prompt, out var simulatedStatus))
        {
            StartEventStream();
            await WriteSseAsync("delta", new { text = "(Geliştirme ortamı: hata simülasyonu) " }, ct);
            await WriteErrorEventAsync(OpenRouterException.FromStatus(simulatedStatus), id, ct);
            return new EmptyResult();
        }

        ChatTurn turn;
        try
        {
            turn = await _chat.PrepareTurnAsync(id, CurrentUserId, prompt, ct);
        }
        catch (MissingApiKeyException ex)
        {
            return Conflict(new { error = ex.Message, redirectUrl = Url.Action("Index", "ApiKey") });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Sohbet bulunamadı." });
        }

        StartEventStream();
        var markdown = new MarkdownStreamBuffer();
        var completed = false;

        try
        {
            await foreach (var streamEvent in _chat.StreamTurnAsync(turn, ct))
            {
                switch (streamEvent)
                {
                    case ChatStreamDelta delta:
                        // Metin canlı olarak Markdown'dan HTML'e çevrilip gönderilir (en fazla 100 ms'de bir).
                        if (markdown.Append(delta.Text) is string partialHtml)
                        {
                            await WriteSseAsync("delta", new { html = partialHtml }, ct);
                        }
                        break;

                    case ChatStreamCompleted done:
                        // Cevap kaydedildi: bundan sonra bağlantı kopsa bile yarım cevap olarak yeniden kaydedilmez.
                        completed = true;
                        var assistant = done.Turn.AssistantMessage;
                        ViewData["ModelName"] = turn.Session.ModelCatalog?.DisplayName;
                        var html = await RenderPartialToStringAsync("_ChatMessage", assistant);

                        await WriteSseAsync("done", new
                        {
                            html,
                            title = turn.Session.Title,
                            latencyMs = assistant.LatencyMs,
                            timeToFirstTokenMs = assistant.TimeToFirstTokenMs
                        }, ct);
                        break;
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Kullanıcı "Durdur"a bastı ya da sayfadan ayrıldı; yazılacak kimse yok.
            // (İptal, okunan akıştan OperationCanceledException ya da IOException olarak gelebilir.)
            // O ana kadar gelen yarım cevap "durduruldu" olarak kaydedilir, sohbet buradan devam eder.
            try
            {
                if (!completed)
                {
                    await _chat.SaveStoppedTurnAsync(turn, markdown.Text);
                }
            }
            catch (Exception saveEx)
            {
                _logger.LogWarning(saveEx, "Durdurulan cevap kaydedilemedi (oturum {SessionId}).", id);
            }
        }
        catch (OpenRouterException ex)
        {
            _logger.LogWarning(ex, "OpenRouter akış hatası ({Status}, ortada: {MidStream}): {Detail}",
                ex.StatusCode, ex.IsMidStream, ex.Detail);
            await WriteErrorEventAsync(ex, id, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Sohbet akışında beklenmeyen hata (oturum {SessionId}).", id);
            await WriteErrorEventAsync(
                new OpenRouterException("Cevap alınırken beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.", null),
                id, ct);
        }

        return new EmptyResult();
    }

    private void StartEventStream()
    {
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no"; // Ters vekil (nginx) arkasında tamponlamayı kapatır.
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
    }

    private async Task WriteSseAsync(string eventName, object data, CancellationToken ct)
    {
        // JSON tek satırdır (satır sonları kaçışlanır), bu yüzden tek bir "data:" satırı yeterli.
        var json = JsonSerializer.Serialize(data, SseJson);
        await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    private async Task WriteErrorEventAsync(OpenRouterException ex, int sessionId, CancellationToken ct)
    {
        string? redirectUrl = null;
        if (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            _apiKeys.ForgetCheck(CurrentUserId);
            redirectUrl = Url.Action("Index", "ApiKey",
                new { returnUrl = Url.Action(nameof(Session), new { id = sessionId }) });
        }

        try
        {
            await WriteSseAsync("error", new
            {
                message = ex.Message,
                status = (int?)ex.StatusCode,
                redirectUrl
            }, ct);
        }
        catch (Exception writeEx) when (writeEx is OperationCanceledException or IOException)
        {
            // Bağlantı kapanmış; hata mesajı iletilemez.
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

    private static bool TryParseSimulatedError(string prompt, out HttpStatusCode status)
    {
        status = default;
        var parts = prompt.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[0] == "/hata" && int.TryParse(parts[1], out var code) && code is >= 400 and <= 599)
        {
            status = (HttpStatusCode)code;
            return true;
        }

        return false;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var deleted = await _chat.DeleteSessionAsync(id, CurrentUserId, ct);
        var isAjax = RequireApiKeyFilter.IsAjax(Request);

        if (!deleted)
        {
            if (isAjax)
            {
                return NotFound(new { error = "Sohbet bulunamadı." });
            }

            TempData["Error"] = "Sohbet bulunamadı.";
            return RedirectToAction(nameof(Index));
        }

        if (isAjax)
        {
            return Ok(new { deleted = true });
        }

        TempData["Message"] = "Sohbet silindi.";
        return RedirectToAction(nameof(Index));
    }
}
