using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// Attaches an already-uploaded file (referenced by id) to a contract. The file's own details (type, validity, issuer)
/// are never changed by an attach; <c>PUT /api/files/{id}/metadata</c> is their one write path (issue #792).
/// </summary>
public sealed record AttachContractFileRequest
{
    [Required]
    public required Guid FileMetadataId { get; set; }
}
