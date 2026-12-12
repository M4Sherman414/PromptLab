using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PromptLab.Models;

/// <summary>Birden fazla modelin Kralın Tepesi formatında yarıştığı turnuva oturumu.</summary>
public class Tournament
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = string.Empty;

    [ForeignKey(nameof(UserId))]
    public ApplicationUser? User { get; set; }

    public string? SystemPrompt { get; set; }

    [Required]
    public string UserPrompt { get; set; } = string.Empty;

    public double? Temperature { get; set; }

    public int? MaxTokens { get; set; }

    public bool IsBlind { get; set; }

    public bool UseRandomModels { get; set; }

    public TournamentStatus Status { get; set; } = TournamentStatus.InProgress;

    public int? ChampionModelId { get; set; }

    [ForeignKey(nameof(ChampionModelId))]
    public ModelCatalog? ChampionModel { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedAt { get; set; }

    public ICollection<TournamentCandidate> Candidates { get; set; } = new List<TournamentCandidate>();

    public ICollection<Comparison> Comparisons { get; set; } = new List<Comparison>();
}
