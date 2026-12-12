using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Models;

namespace PromptLab.Services;

public record TournamentVoteOutcome(
    Comparison UpdatedComparison,
    bool IsTournamentCompleted,
    int? ChampionModelId);

public class TournamentService
{
    private readonly ApplicationDbContext _db;
    private readonly EloService _elo;
    private readonly ApiKeyService _apiKeys;

    public TournamentService(ApplicationDbContext db, EloService elo, ApiKeyService apiKeys)
    {
        _db = db;
        _elo = elo;
        _apiKeys = apiKeys;
    }

    public Task<Tournament?> GetTournamentAsync(int tournamentId, string userId, CancellationToken ct = default)
    {
        return _db.Tournaments
            .AsNoTracking()
            .Include(t => t.ChampionModel)
            .Include(t => t.Candidates.OrderBy(c => c.SeedOrder))
                .ThenInclude(c => c.ModelCatalog)
            .Include(t => t.Comparisons.OrderBy(c => c.RoundNumber))
                .ThenInclude(c => c.ComparisonResults.OrderBy(r => r.Slot))
                    .ThenInclude(r => r.ModelCatalog)
            .Include(t => t.Comparisons)
                .ThenInclude(c => c.Vote)
            .FirstOrDefaultAsync(t => t.Id == tournamentId && t.UserId == userId, ct);
    }

    /// <summary>
    /// Turnuva devam ediyorsa oylanmamış mevcut maçı döner; yoksa Kralın Tepesi kuralına göre
    /// sıradaki maçı oluşturur. Sırada rakip kalmadıysa turnuvayı şampiyonu belirleyerek kapatır.
    /// </summary>
    public async Task<Comparison?> EnsureCurrentMatchAsync(int tournamentId, string userId, CancellationToken ct = default)
    {
        var tournament = await _db.Tournaments
            .Include(t => t.Candidates.OrderBy(c => c.SeedOrder))
            .Include(t => t.Comparisons)
                .ThenInclude(c => c.ComparisonResults)
            .Include(t => t.Comparisons)
                .ThenInclude(c => c.Vote)
            .FirstOrDefaultAsync(t => t.Id == tournamentId && t.UserId == userId, ct);

        if (tournament is null)
        {
            throw new KeyNotFoundException("Turnuva bulunamadı.");
        }

        if (tournament.Status == TournamentStatus.Completed)
        {
            return null;
        }

        var openMatch = tournament.Comparisons
            .OrderByDescending(c => c.RoundNumber)
            .FirstOrDefault(c => c.Vote is null);

        if (openMatch is not null)
        {
            return openMatch;
        }

        var ordered = tournament.Candidates.OrderBy(c => c.SeedOrder).ToList();
        var king = ordered.FirstOrDefault(c => c.Status == TournamentCandidateStatus.King);
        var waiting = ordered.Where(c => c.Status == TournamentCandidateStatus.Waiting).ToList();

        int modelAId;
        int modelBId;

        if (king is null)
        {
            if (waiting.Count == 1)
            {
                await CompleteTournamentAsync(tournament, waiting[0], ct);
                return null;
            }

            if (waiting.Count < 2)
            {
                throw new InvalidOperationException("Turnuva için en az 2 aday model bulunmalıdır.");
            }

            modelAId = waiting[0].ModelId;
            modelBId = waiting[1].ModelId;
        }
        else
        {
            if (waiting.Count == 0)
            {
                await CompleteTournamentAsync(tournament, king, ct);
                return null;
            }

            modelAId = king.ModelId;
            modelBId = waiting[0].ModelId;
        }

        var apiKey = await _apiKeys.GetDecryptedKeyAsync(userId);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new MissingApiKeyException();
        }

        // Kör modda kullanıcı kralı slot konumundan tahmin edemesin diye A/B rastgele karıştırılır.
        if (tournament.IsBlind && Random.Shared.Next(2) == 1)
        {
            (modelAId, modelBId) = (modelBId, modelAId);
        }

        var nextRound = (tournament.Comparisons.Select(c => c.RoundNumber).DefaultIfEmpty(0).Max() ?? 0) + 1;

        var comparison = new Comparison
        {
            UserId = userId,
            TournamentId = tournament.Id,
            RoundNumber = nextRound,
            SystemPrompt = tournament.SystemPrompt,
            UserPrompt = tournament.UserPrompt,
            Temperature = tournament.Temperature,
            MaxTokens = tournament.MaxTokens,
            IsBlind = tournament.IsBlind,
            UseRandomModels = false,
            CreatedAt = DateTime.UtcNow,
            ComparisonResults = new List<ComparisonResult>
            {
                new() { ModelId = modelAId, Slot = ResultSlot.A },
                new() { ModelId = modelBId, Slot = ResultSlot.B }
            }
        };

        _db.Comparisons.Add(comparison);
        await _db.SaveChangesAsync(ct);
        return comparison;
    }

    public async Task<TournamentVoteOutcome> SubmitVoteAsync(
        int comparisonId,
        string userId,
        VoteChoice choice,
        CancellationToken ct = default)
    {
        if (choice is not (VoteChoice.A or VoteChoice.B))
        {
            throw new ArgumentException("Turnuvada berabere veya ikisi de kötü seçeneği kapalıdır; lütfen A veya B seçin.");
        }

        var comparison = await _db.Comparisons
            .Include(c => c.ComparisonResults)
            .Include(c => c.Vote)
            .Include(c => c.Tournament)
                .ThenInclude(t => t!.Candidates)
            .FirstOrDefaultAsync(c => c.Id == comparisonId && c.UserId == userId && c.TournamentId != null, ct);

        if (comparison is null || comparison.Tournament is null)
        {
            throw new KeyNotFoundException("Turnuva maçı bulunamadı.");
        }

        if (comparison.Vote is not null)
        {
            throw new InvalidOperationException("Bu maç için zaten oy verdiniz.");
        }

        var resultA = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.A);
        var resultB = comparison.ComparisonResults.FirstOrDefault(r => r.Slot == ResultSlot.B);
        if (resultA is null || resultB is null || resultA.Output is null || resultB.Output is null)
        {
            throw new ArgumentException("İki modelin de cevabı tamamlanmadan oy verilemez.");
        }

        if (!string.IsNullOrWhiteSpace(resultA.Error) || !string.IsNullOrWhiteSpace(resultB.Error))
        {
            throw new ArgumentException("Modellerden biri hata verdiği için bu maçta oy verilemez.");
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var eloChange = await _elo.ApplyVoteAsync(comparison, resultA.ModelId, resultB.ModelId, choice, ct);

        _db.Votes.Add(new Vote
        {
            ComparisonId = comparison.Id,
            Choice = choice,
            VotedAt = DateTime.UtcNow,
            EloChangeA = eloChange?.ChangeA,
            EloChangeB = eloChange?.ChangeB
        });

        var winnerModelId = choice == VoteChoice.A ? resultA.ModelId : resultB.ModelId;
        var loserModelId = choice == VoteChoice.A ? resultB.ModelId : resultA.ModelId;

        var candidates = comparison.Tournament.Candidates;
        var winner = candidates.First(c => c.ModelId == winnerModelId);
        var loser = candidates.First(c => c.ModelId == loserModelId);

        loser.Status = TournamentCandidateStatus.Eliminated;
        loser.EliminatedRound = comparison.RoundNumber;

        var hasNextChallenger = candidates.Any(c =>
            c.Id != winner.Id && c.Id != loser.Id && c.Status == TournamentCandidateStatus.Waiting);

        if (hasNextChallenger)
        {
            winner.Status = TournamentCandidateStatus.King;
        }
        else
        {
            winner.Status = TournamentCandidateStatus.Champion;
            comparison.Tournament.Status = TournamentStatus.Completed;
            comparison.Tournament.ChampionModelId = winner.ModelId;
            comparison.Tournament.CompletedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return new TournamentVoteOutcome(
            comparison,
            comparison.Tournament.Status == TournamentStatus.Completed,
            comparison.Tournament.ChampionModelId);
    }

    public async Task<bool> RetryErroredSlotsAsync(
        int tournamentId,
        int comparisonId,
        string userId,
        CancellationToken ct = default)
    {
        var comparison = await _db.Comparisons
            .Include(c => c.ComparisonResults)
            .Include(c => c.Vote)
            .FirstOrDefaultAsync(c => c.Id == comparisonId && c.TournamentId == tournamentId && c.UserId == userId, ct);

        if (comparison is null || comparison.Vote is not null)
        {
            return false;
        }

        var errored = comparison.ComparisonResults
            .Where(r => !string.IsNullOrWhiteSpace(r.Error))
            .ToList();

        if (errored.Count == 0)
        {
            return false;
        }

        foreach (var slot in errored)
        {
            slot.Error = null;
            slot.Output = null;
            slot.LatencyMs = null;
            slot.TimeToFirstTokenMs = null;
            slot.InputTokens = null;
            slot.OutputTokens = null;
            slot.TokensPerSecond = null;
            slot.EstimatedCost = null;
        }

        await _db.SaveChangesAsync(ct);
        return true;
    }

    private async Task CompleteTournamentAsync(Tournament tournament, TournamentCandidate champion, CancellationToken ct)
    {
        champion.Status = TournamentCandidateStatus.Champion;
        tournament.Status = TournamentStatus.Completed;
        tournament.ChampionModelId = champion.ModelId;
        tournament.CompletedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }
}