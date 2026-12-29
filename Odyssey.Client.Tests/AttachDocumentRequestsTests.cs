using Odyssey.Client.Pages.Attachments;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Each finance surface's half of the shared "Attach documents" dialog: its name-based type guess and
/// its item → attach-request mapping.
/// </summary>
public class AttachDocumentRequestsTests
{
    [Theory]
    [InlineData("statement.pdf", "Statement")]
    [InlineData("STATEMENT.PDF", "Statement")]
    [InlineData("receipt.jpg", "Other")]
    public void Account_guess(string name, string expected) => Assert.Equal(expected, AttachDocumentRequests.AccountGuess(name));

    [Theory]
    [InlineData("skatteoppgjør-2025.pdf", "TaxAssessment")]
    [InlineData("assessment-notice.jpg", "TaxAssessment")]
    [InlineData("return.pdf", "TaxReturn")]
    [InlineData("payslip.png", "Documentation")]
    public void Tax_guess(string name, string expected) => Assert.Equal(expected, AttachDocumentRequests.TaxGuess(name));

    [Theory]
    [InlineData("kvittering.jpg", "Receipt")]
    [InlineData("scan.HEIC", "Receipt")]
    [InlineData("invoice.pdf", "Invoice")]
    [InlineData("export.csv", "Other")]
    public void Transaction_guess(string name, string expected) => Assert.Equal(expected, AttachDocumentRequests.TransactionGuess(name));

    /// <summary>Issue #309 — Draft only from a draft/proposal/redline filename, never the extension alone,
    /// and never from a word that merely contains one (<c>redrafted</c>).</summary>
    [Theory]
    [InlineData("lease-draft-v2.pdf", "Draft")]
    [InlineData("Proposal.docx", "Draft")]
    [InlineData("contract_REDLINE.pdf", "Draft")]
    [InlineData("redrafted-terms.pdf", "Signed")]
    [InlineData("lease.pdf", "Signed")]
    [InlineData("reply.eml", "Correspondence")]
    [InlineData("draft-reply.msg", "Correspondence")]
    public void Contract_guess(string name, string expected) => Assert.Equal(expected, AttachDocumentRequests.ContractGuess(name));

    /// <summary>The details are the file's, saved with it, so a request links the file and carries nothing else.</summary>
    [Fact]
    public void Every_request_carries_the_file_id_alone()
    {
        var item = new AttachDocumentItem(AttachDocumentSource.Library, Guid.NewGuid(), "doc.pdf");

        Assert.Equal(new AttachAccountFileRequest { FileId = item.FileId }, AttachDocumentRequests.Account(item));
        Assert.Equal(new AttachTaxStatementFileRequest { FileId = item.FileId }, AttachDocumentRequests.TaxStatement(item));
        Assert.Equal(new AttachContractFileRequest { FileMetadataId = item.FileId }, AttachDocumentRequests.Contract(item));
        Assert.Equal(new AttachPropertyFileRequest { FileMetadataId = item.FileId }, AttachDocumentRequests.Property(item));
    }
}
