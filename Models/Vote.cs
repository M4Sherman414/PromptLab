using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PromptLab.Models
{
    public class Vote
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int ComparisonId { get; set; }

        [ForeignKey("ComparisonId")]
        public Comparison? Comparison { get; set; }

        public VoteChoice Choice { get; set; }

        [MaxLength(500)]
        public string? Note { get; set; }

        public DateTime VotedAt { get; set; } = DateTime.UtcNow;

        // Kör modda oy verildiğinde modellerin Elo puanındaki değişim (sonuç ekranında gösterilir).
        // Açık modda Elo değişmediği için null kalır.
        public double? EloChangeA { get; set; }

        public double? EloChangeB { get; set; }
    }
}