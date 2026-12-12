using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PromptLab.Models;

/// <summary>Turnuvaya katılan aday model ve mevcut eleme durumu.</summary>
public class TournamentCandidate
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int TournamentId { get; set; }

    [ForeignKey(nameof(TournamentId))]
    public Tournament? Tournament { get; set; }

    [Required]
    public int ModelId { get; set; }

    [ForeignKey(nameof(ModelId))]
    public ModelCatalog? ModelCatalog { get; set; }

    /// <summary>Adayın turnuvadaki meydan okuma sırası (1 tabanlı).</summary>
    public int SeedOrder { get; set; }

    public TournamentCandidateStatus Status { get; set; } = TournamentCandidateStatus.Waiting;

    public int? EliminatedRound { get; set; }
}
