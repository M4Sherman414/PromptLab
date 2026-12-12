namespace PromptLab.Models.ViewModels;

public class LeaderboardViewModel
{
    public List<LeaderboardRow> Rows { get; set; } = new();

    public int TotalMatches => Rows.Sum(r => r.Matches) / 2;
}

public class LeaderboardRow
{
    public int Rank { get; set; }

    public int ModelId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string OpenRouterModelId { get; set; } = string.Empty;

    public bool IsFree { get; set; }

    public bool IsActive { get; set; }

    public double EloRating { get; set; }

    public int Wins { get; set; }

    public int Losses { get; set; }

    public int Ties { get; set; }

    public int BothBad { get; set; }

    /// <summary>Kör modda oylanmış maç sayısı (W + L + T + B).</summary>
    public int Matches => Wins + Losses + Ties + BothBad;

    /// <summary>Kazanılan maçların oylanmış bütün maçlara oranı (0–1).</summary>
    public double WinRate => Matches == 0 ? 0 : (double)Wins / Matches;

    /// <summary>Ortalamaya giren hatasız cevap sayısı.</summary>
    public int ResponseCount { get; set; }

    public double? AvgLatencyMs { get; set; }

    public decimal? AvgCost { get; set; }
}
