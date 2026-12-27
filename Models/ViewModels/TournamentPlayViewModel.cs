using PromptLab.Models;

namespace PromptLab.Models.ViewModels;

public class TournamentPlayViewModel
{
    public Tournament Tournament { get; set; } = null!;

    public Comparison? CurrentMatch { get; set; }

    public TournamentCandidate? CurrentKing { get; set; }

    public List<TournamentCandidate> UpcomingCandidates { get; set; } = new();

    public List<TournamentCandidate> EliminatedCandidates { get; set; } = new();

    public List<Comparison> CompletedMatches { get; set; } = new();

    public bool HasApiKey { get; set; }

    public bool IsCompleted => Tournament.Status == TournamentStatus.Completed;

    public int TotalMatchesPlanned => Math.Max(0, Tournament.Candidates.Count - 1);

    public int CurrentRoundNumber => CurrentMatch?.RoundNumber ?? CompletedMatches.Count;
}