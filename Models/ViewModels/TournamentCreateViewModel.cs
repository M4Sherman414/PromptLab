using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using PromptLab.Services;

namespace PromptLab.Models.ViewModels;

/// <summary>Kralın Tepesi turnuvası başlatma formu.</summary>
public class TournamentCreateViewModel : IValidatableObject
{
    public const int MinCandidates = 2;
    public const int MaxCandidates = 16;

    /// <summary>Kullanıcının elle seçtiği adaylar; seçim sırası meydan okuma sırası olur.</summary>
    public List<int> SelectedModelIds { get; set; } = new();

    /// <summary>Açıksa adaylar aktif ücretsiz modeller arasından rastgele seçilir.</summary>
    public bool UseRandomModels { get; set; }

    [Range(MinCandidates, MaxCandidates, ErrorMessage = "Rastgele aday sayısı 2 ile 16 arasında olmalıdır.")]
    [Display(Name = "Aday sayısı")]
    public int RandomCount { get; set; } = 4;

    public bool IsBlind { get; set; } = true;

    [Required(ErrorMessage = "Turnuva için bir prompt yazın.")]
    [MaxLength(20000, ErrorMessage = "Prompt en fazla 20.000 karakter olabilir.")]
    [Display(Name = "Prompt")]
    public string UserPrompt { get; set; } = string.Empty;

    [MaxLength(4000, ErrorMessage = "System prompt en fazla 4.000 karakter olabilir.")]
    [Display(Name = "System prompt (isteğe bağlı)")]
    public string? SystemPrompt { get; set; }

    [ModelBinder(BinderType = typeof(InvariantDoubleModelBinder))]
    [Range(0.0, 2.0, ErrorMessage = "Temperature değeri 0 ile 2 arasında olmalıdır.")]
    [Display(Name = "Temperature (isteğe bağlı)")]
    public double? Temperature { get; set; }

    [Range(1, 128000, ErrorMessage = "Maksimum token sayısı 1 ile 128.000 arasında olmalıdır.")]
    [Display(Name = "Maksimum token (isteğe bağlı)")]
    public int? MaxTokens { get; set; }

    public List<ModelCatalog> ActiveModels { get; set; } = new();

    public ApiKeyStatus KeyStatus { get; set; } = ApiKeyStatus.Missing;

    public int CandidateCount => UseRandomModels ? RandomCount : SelectedModelIds.Distinct().Count();

    /// <summary>Kralın Tepesi'nde N aday için N-1 maç vardır; kazananın cevabı korunduğu için toplam N istek atılır.</summary>
    public static int EstimateRequests(int candidateCount) => candidateCount >= 2 ? candidateCount : 0;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (UseRandomModels)
        {
            yield break;
        }

        var distinct = SelectedModelIds.Distinct().Count();
        if (distinct != SelectedModelIds.Count)
        {
            yield return new ValidationResult("Aynı model birden fazla kez seçilemez.", new[] { nameof(SelectedModelIds) });
        }

        if (distinct < MinCandidates)
        {
            yield return new ValidationResult("Turnuva için en az 2 model seçin.", new[] { nameof(SelectedModelIds) });
        }
        else if (distinct > MaxCandidates)
        {
            yield return new ValidationResult("Turnuvaya en fazla 16 model katılabilir.", new[] { nameof(SelectedModelIds) });
        }
    }
}
