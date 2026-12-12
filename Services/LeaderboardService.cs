using Microsoft.EntityFrameworkCore;
using PromptLab.Data;
using PromptLab.Models.ViewModels;

namespace PromptLab.Services;

/// <summary>
/// Sıralama sayfasının verisini hazırlar: Elo ve W/L/T/B ModelStats'tan,
/// ortalama latency ve cost hatasız ComparisonResults kayıtlarından gelir.
/// Bütün kullanıcıların oyları ve sonuçları toplu (anonim) olarak hesaplanır.
/// </summary>
public class LeaderboardService
{
    private readonly ApplicationDbContext _db;

    public LeaderboardService(ApplicationDbContext db)
    {
        _db = db;
    }

    public async Task<List<LeaderboardRow>> GetLeaderboardAsync(CancellationToken ct = default)
    {
        var stats = await _db.ModelStats
            .AsNoTracking()
            .Where(s => s.Wins + s.Losses + s.Ties + s.BothBad > 0)
            .Select(s => new
            {
                s.ModelId,
                s.ModelCatalog!.DisplayName,
                s.ModelCatalog.OpenRouterModelId,
                s.ModelCatalog.IsFree,
                s.ModelCatalog.IsActive,
                s.EloRating,
                s.Wins,
                s.Losses,
                s.Ties,
                s.BothBad
            })
            .ToListAsync(ct);

        if (stats.Count == 0)
        {
            return new List<LeaderboardRow>();
        }

        var modelIds = stats.Select(s => s.ModelId).ToList();

        // Hata veren ya da henüz bitmemiş cevaplar ortalamayı bozmasın diye dışarıda bırakılır.
        var performance = await _db.ComparisonResults
            .AsNoTracking()
            .Where(r => modelIds.Contains(r.ModelId) && r.Error == null && r.Output != null)
            .GroupBy(r => r.ModelId)
            .Select(g => new
            {
                ModelId = g.Key,
                ResponseCount = g.Count(),
                AvgLatencyMs = g.Average(r => (double?)r.LatencyMs),
                AvgCost = g.Average(r => r.EstimatedCost)
            })
            .ToDictionaryAsync(p => p.ModelId, ct);

        var rows = stats
            .Select(s =>
            {
                performance.TryGetValue(s.ModelId, out var perf);
                return new LeaderboardRow
                {
                    ModelId = s.ModelId,
                    DisplayName = s.DisplayName,
                    OpenRouterModelId = s.OpenRouterModelId,
                    IsFree = s.IsFree,
                    IsActive = s.IsActive,
                    EloRating = s.EloRating,
                    Wins = s.Wins,
                    Losses = s.Losses,
                    Ties = s.Ties,
                    BothBad = s.BothBad,
                    ResponseCount = perf?.ResponseCount ?? 0,
                    AvgLatencyMs = perf?.AvgLatencyMs,
                    AvgCost = perf?.AvgCost
                };
            })
            .OrderByDescending(r => r.EloRating)
            .ThenByDescending(r => r.Matches)
            .ThenBy(r => r.DisplayName)
            .ToList();

        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Rank = i + 1;
        }

        return rows;
    }
}
