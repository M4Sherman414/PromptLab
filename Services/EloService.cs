using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Models;

namespace PromptLab.Services;

/// <summary>Bir oy sonrası iki modelin Elo puanındaki değişim.</summary>
public record EloChange(double ChangeA, double ChangeB);

/// <summary>
/// Kör moddaki oylara göre modellerin Elo puanını ve kazanma/kaybetme sayaçlarını günceller.
/// </summary>
public class EloService
{
    public const double InitialRating = 1000.0;
    public const double KFactor = 32.0;

    private readonly ApplicationDbContext _db;

    public EloService(ApplicationDbContext db)
    {
        _db = db;
    }

    /// <summary>E_A = 1 / (1 + 10 ^ ((R_B - R_A) / 400)), E_B = 1 - E_A.</summary>
    public static (double ExpectedA, double ExpectedB) CalculateExpected(double ratingA, double ratingB)
    {
        var expectedA = 1.0 / (1.0 + Math.Pow(10, (ratingB - ratingA) / 400.0));
        return (expectedA, 1.0 - expectedA);
    }

    /// <summary>A kazanırsa (1, 0), B kazanırsa (0, 1), Tie ve BothBad için (0.5, 0.5).</summary>
    public static (double ScoreA, double ScoreB) GetScores(VoteChoice choice) => choice switch
    {
        VoteChoice.A => (1.0, 0.0),
        VoteChoice.B => (0.0, 1.0),
        VoteChoice.Tie or VoteChoice.BothBad => (0.5, 0.5),
        _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, "Geçersiz oy seçimi.")
    };

    /// <summary>R' = R + K * (S - E).</summary>
    public static (double NewRatingA, double NewRatingB) CalculateNewRatings(
        double ratingA, double ratingB, VoteChoice choice)
    {
        var (expectedA, expectedB) = CalculateExpected(ratingA, ratingB);
        var (scoreA, scoreB) = GetScores(choice);
        return (ratingA + KFactor * (scoreA - expectedA), ratingB + KFactor * (scoreB - expectedB));
    }

    /// <summary>
    /// İki modelin ModelStat kayıtlarını oya göre günceller (kayıt yoksa 1000 puanla oluşturur).
    /// Yalnızca kör modda çalışır; açık modda hiçbir şey değiştirmez ve null döner.
    /// SaveChanges çağırmaz: oy kaydıyla birlikte tek seferde kaydedilmesi çağıranın işidir.
    /// </summary>
    public async Task<EloChange?> ApplyVoteAsync(
        Comparison comparison, int modelAId, int modelBId, VoteChoice choice, CancellationToken ct = default)
    {
        if (!comparison.IsBlind || modelAId == modelBId)
        {
            return null;
        }

        var statA = await GetOrCreateStatAsync(modelAId, ct);
        var statB = await GetOrCreateStatAsync(modelBId, ct);

        var oldA = statA.EloRating;
        var oldB = statB.EloRating;
        var (newA, newB) = CalculateNewRatings(oldA, oldB, choice);

        switch (choice)
        {
            case VoteChoice.A:
                statA.Wins++;
                statB.Losses++;
                break;
            case VoteChoice.B:
                statA.Losses++;
                statB.Wins++;
                break;
            case VoteChoice.Tie:
                statA.Ties++;
                statB.Ties++;
                break;
            case VoteChoice.BothBad:
                statA.BothBad++;
                statB.BothBad++;
                break;
        }

        var now = DateTime.UtcNow;
        statA.EloRating = newA;
        statB.EloRating = newB;
        statA.UpdatedAt = now;
        statB.UpdatedAt = now;

        return new EloChange(newA - oldA, newB - oldB);
    }

    private async Task<ModelStat> GetOrCreateStatAsync(int modelId, CancellationToken ct)
    {
        var stat = await _db.ModelStats.FirstOrDefaultAsync(s => s.ModelId == modelId, ct);
        if (stat is null)
        {
            stat = new ModelStat { ModelId = modelId, EloRating = InitialRating, UpdatedAt = DateTime.UtcNow };
            _db.ModelStats.Add(stat);
        }

        return stat;
    }
}
