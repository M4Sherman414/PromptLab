using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using PromptLab.Filters;
using PromptLab.Models;
using PromptLab.Models.ViewModels;
using PromptLab.Services;

namespace PromptLab.Controllers;

[Authorize]
public class TournamentController : Controller
{
    private readonly TournamentService _tournament;
    private readonly ComparisonService _comparison;
    private readonly ApiKeyService _apiKeys;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICompositeViewEngine _viewEngine;
    private readonly ILogger<TournamentController> _logger;

    public TournamentController(
        TournamentService tournament,
        ComparisonService comparison,
        ApiKeyService apiKeys,
        UserManager<ApplicationUser> userManager,
        ICompositeViewEngine viewEngine,
        ILogger<TournamentController> logger)
    {
        _tournament = tournament;
        _comparison = comparison;
        _apiKeys = apiKeys;
        _userManager = userManager;
        _viewEngine = viewEngine;
        _logger = logger;
    }

    private string CurrentUserId => _userManager.GetUserId(User)!;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var tournaments = await _tournament.GetUserTournamentsAsync(CurrentUserId, ct);
        return View(tournaments);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var deleted = await _tournament.DeleteTournamentAsync(id, CurrentUserId, ct);
        var isAjax = RequireApiKeyFilter.IsAjax(Request);

        if (!deleted)
        {
            if (isAjax)
            {
                return NotFound(new { error = "Turnuva bulunamadı." });
            }

            TempData["Error"] = "Turnuva bulunamadı.";
            return RedirectToAction(nameof(Index));
        }

        if (isAjax)
        {
            return Ok(new { deleted = true });
        }

        TempData["Message"] = "Turnuva silindi.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    [RequireApiKey]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var vm = new TournamentCreateViewModel();
        await FillCreateViewModelAsync(vm, ct);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequireApiKey]
    public async Task<IActionResult> Create(TournamentCreateViewModel vm, CancellationToken ct)
    {
        // Rastgele modda elle seçim, elle seçimde aday sayısı alanı kullanılmaz.
        if (vm.UseRandomModels)
        {
            ModelState.Remove(nameof(vm.SelectedModelIds));
        }
        else
        {
            ModelState.Remove(nameof(vm.RandomCount));
        }

        if (!ModelState.IsValid)
        {
            await FillCreateViewModelAsync(vm, ct);
            return View(vm);
        }

        try
        {
            var request = new TournamentCreateRequest(
                vm.SelectedModelIds,
                vm.UseRandomModels,
                vm.RandomCount,
                vm.UserPrompt,
                vm.SystemPrompt,
                vm.Temperature,
                vm.MaxTokens,
                vm.IsBlind);

            var tournament = await _tournament.CreateTournamentAsync(CurrentUserId, request, ct);
            return RedirectToAction(nameof(Play), new { id = tournament.Id });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            await FillCreateViewModelAsync(vm, ct);
            return View(vm);
        }
    }

    private async Task FillCreateViewModelAsync(TournamentCreateViewModel vm, CancellationToken ct)
    {
        vm.ActiveModels = await _comparison.GetActiveModelsAsync(ct);
        vm.KeyStatus = (await _apiKeys.CheckStoredKeyAsync(CurrentUserId, ct)).Status;
    }

    [HttpGet]
    public async Task<IActionResult> Play(int id, CancellationToken ct)
    {
        try
        {
            await _tournament.EnsureCurrentMatchAsync(id, CurrentUserId, ct);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (MissingApiKeyException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "ApiKey",
                new { returnUrl = Url.Action(nameof(Play), new { id }) });
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "Home");
        }

        var tournament = await _tournament.GetTournamentAsync(id, CurrentUserId, ct);
        if (tournament is null)
        {
            return NotFound();
        }

        var currentMatch = tournament.Comparisons
            .OrderByDescending(c => c.RoundNumber)
            .FirstOrDefault(c => c.Vote is null);

        var activeModelIds = currentMatch?.ComparisonResults
            .Select(r => r.ModelId)
            .ToHashSet() ?? new HashSet<int>();

        var keyStatus = (await _apiKeys.CheckStoredKeyAsync(CurrentUserId, ct)).Status;

        var vm = new TournamentPlayViewModel
        {
            Tournament = tournament,
            CurrentMatch = currentMatch,
            CurrentKing = tournament.Candidates
                .FirstOrDefault(c => c.Status == TournamentCandidateStatus.King),
            UpcomingCandidates = tournament.Candidates
                .Where(c => c.Status == TournamentCandidateStatus.Waiting && !activeModelIds.Contains(c.ModelId))
                .OrderBy(c => c.SeedOrder)
                .ToList(),
            EliminatedCandidates = tournament.Candidates
                .Where(c => c.Status == TournamentCandidateStatus.Eliminated)
                .OrderByDescending(c => c.EliminatedRound)
                .ThenBy(c => c.SeedOrder)
                .ToList(),
            CompletedMatches = tournament.Comparisons
                .Where(c => c.Vote is not null)
                .OrderBy(c => c.RoundNumber)
                .ToList(),
            HasApiKey = keyStatus is ApiKeyStatus.Valid or ApiKeyStatus.Unknown
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Vote(int comparisonId, VoteChoice? choice, CancellationToken ct)
    {
        if (choice is null || !ModelState.IsValid || !Enum.IsDefined(choice.Value))
        {
            return BadRequest(new { error = "Geçersiz oy seçimi." });
        }

        TournamentVoteOutcome outcome;
        try
        {
            outcome = await _tournament.SubmitVoteAsync(comparisonId, CurrentUserId, choice.Value, ct);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (DbUpdateException ex)
        {
            _logger.LogWarning(ex, "Turnuva oyu kaydedilemedi (ComparisonId {ComparisonId}).", comparisonId);
            return Conflict(new { error = "Bu maç için zaten oy verdiniz." });
        }

        var updated = await _comparison.GetComparisonAsync(comparisonId, CurrentUserId, ct);
        if (updated is null)
        {
            return NotFound(new { error = "Maç bulunamadı." });
        }

        var winnerModelId = updated.ComparisonResults
            .FirstOrDefault(r => r.Slot == (choice.Value == VoteChoice.B ? ResultSlot.B : ResultSlot.A))
            ?.ModelId;

        ViewData["IsBlind"] = updated.IsBlind;
        ViewData["HasVote"] = true;
        // Kör turnuva bitmeden kazanan kralın adı açıklanmaz (sonraki turlarda cevabı korunduğu için ipucu vermesin).
        ViewData["HiddenModelId"] = updated.IsBlind && !outcome.IsTournamentCompleted ? winnerModelId : null;

        var cards = new Dictionary<string, string>();
        foreach (var result in updated.ComparisonResults)
        {
            cards[result.Slot.ToString()] = await RenderPartialToStringAsync(
                "~/Views/Comparison/_ComparisonResultCard.cshtml", result);
        }

        ViewData["TournamentId"] = outcome.UpdatedComparison.TournamentId;
        ViewData["IsTournamentCompleted"] = outcome.IsTournamentCompleted;
        ViewData["CandidateCount"] = outcome.UpdatedComparison.Tournament?.Candidates.Count ?? 0;
        var html = await RenderPartialToStringAsync("_TournamentVoteResult", updated);

        return Json(new { html, cards });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryMatch(int tournamentId, int comparisonId, CancellationToken ct)
    {
        var retried = await _tournament.RetryErroredSlotsAsync(tournamentId, comparisonId, CurrentUserId, ct);
        if (!retried)
        {
            TempData["Error"] = "Maç yeniden başlatılamadı.";
        }

        return RedirectToAction(nameof(Play), new { id = tournamentId });
    }

    private async Task<string> RenderPartialToStringAsync(string viewName, object model)
    {
        var viewResult = viewName.StartsWith("~/", StringComparison.Ordinal)
            ? _viewEngine.GetView(executingFilePath: null, viewPath: viewName, isMainPage: false)
            : _viewEngine.FindView(ControllerContext, viewName, isMainPage: false);

        if (!viewResult.Success)
        {
            throw new InvalidOperationException($"'{viewName}' partial view'ı bulunamadı.");
        }

        ViewData.Model = model;
        await using var writer = new StringWriter();
        var viewContext = new ViewContext(
            ControllerContext,
            viewResult.View,
            ViewData,
            TempData,
            writer,
            new HtmlHelperOptions());
        await viewResult.View.RenderAsync(viewContext);
        return writer.ToString();
    }
}