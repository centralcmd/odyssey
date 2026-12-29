using System.Text.RegularExpressions;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Attachments;

/// <summary>
/// Each finance surface's half of the shared "Attach documents" dialog: the name-based guess of the
/// document type and the item → attach-request mapping. A guess is a starting point the user sees and
/// changes; the type is saved with the file, so an attach request carries the file's id alone.
/// </summary>
public static class AttachDocumentRequests
{
    // DS afmGuessKind(name, 'account'): a PDF is a statement, anything else Other.
    public static string AccountGuess(string fileName) =>
        fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? nameof(FileType.Statement)
            : nameof(FileType.Other);

    // DS TaxUploadModal guessKind: an assessment by name, else a PDF is the return, else documentation.
    public static string TaxGuess(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (lower.Contains("assess") || lower.Contains("notice") || lower.Contains("vedtak") || lower.Contains("skatteoppgj"))
        {
            return nameof(FileType.TaxAssessment);
        }

        return lower.EndsWith(".pdf", StringComparison.Ordinal)
            ? nameof(FileType.TaxReturn)
            : nameof(FileType.Documentation);
    }

    // DS afmGuessKind(name, 'transaction'): an image is a receipt, a PDF an invoice.
    public static string TransactionGuess(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".heic" or ".webp" or ".gif" or ".tiff" => nameof(FileType.Receipt),
        ".pdf" => nameof(FileType.Invoice),
        _ => nameof(FileType.Other),
    };

    // DS ACF_GUESS: mail is correspondence; a filename that says draft/proposal/redline is a draft (never
    // the extension alone); anything else is the signed agreement.
    public static string ContractGuess(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is ".eml" or ".msg")
        {
            return nameof(FileType.Correspondence);
        }

        return DraftName.IsMatch(fileName) ? nameof(FileType.Draft) : nameof(FileType.Signed);
    }

    private static readonly Regex DraftName =
        new("(^|[^a-z])(draft|proposal|redline)([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AttachAccountFileRequest Account(AttachDocumentItem item) => new() { FileId = item.FileId };

    public static AttachTaxStatementFileRequest TaxStatement(AttachDocumentItem item) => new() { FileId = item.FileId };

    public static AttachContractFileRequest Contract(AttachDocumentItem item) => new() { FileMetadataId = item.FileId };

    public static AttachPropertyFileRequest Property(AttachDocumentItem item) => new() { FileMetadataId = item.FileId };
}
