namespace PromptLab.Models;

public class ErrorViewModel
{
    public string? RequestId { get; set; }

    // Hatanın HTTP durum kodu (404, 500 vb.). Bilinmiyorsa null.
    public int? StatusCode { get; set; }

    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);

    public bool IsNotFound => StatusCode == 404;
}
