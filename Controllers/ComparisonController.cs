using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using PromptLab.Filters;
using PromptLab.Models;
using PromptLab.Models.ViewModels;
using PromptLab.Services;

namespace PromptLab.Controllers;

[Authorize]
public class ComparisonController : Controller
{
    private readonly ComparisonService _comparison;
    private readonly ApiKeyService _apiKeys;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICompositeViewEngine _viewEngine;
    private readonly ILogger<ComparisonController> _logger;

    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web);

    public ComparisonController(
        ComparisonService comparison,
        ApiKeyService apiKeys,
        UserManager<ApplicationUser> userManager,
        ICompositeViewEngine viewEngine,
        ILogger<ComparisonController> logger)
    {
        _comparison = comparison;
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
    /// Olaylar: delta (metin parçası), done (güncel kart HTML'i), error (hata mesajı ve kart HTML'i).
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

        try
        {
            await foreach (var streamEvent in _comparison.StreamSlotAsync(prepared, ct))
            {
                switch (streamEvent)
                {
                    case ComparisonStreamDelta delta:
                        await WriteSseAsync("delta", new { text = delta.Text }, ct);
                        break;

                    case ComparisonStreamCompleted completed:
                        var html = await RenderPartialToStringAsync("_ComparisonResultCard", completed.Result);
                        await WriteSseAsync("done", new { html }, ct);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Kullanıcı sayfadan ayrıldı; yazılacak kimse yok.
        }
        catch (OpenRouterException ex)
        {
            _logger.LogWarning(ex, "Karşılaştırma akış hatası (Id {ComparisonId}, Slot {Slot}, Status {Status}).",
                id, slot, ex.StatusCode);
            await _comparison.SaveSlotErrorAsync(prepared.Result, CurrentUserId, ex);
            await WriteSlotErrorEventAsync(ex, id, prepared.Result, ct);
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
        CancellationToken ct)
    {
        string? redirectUrl = null;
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
