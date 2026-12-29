using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;

using Odyssey.Core.Finance;
using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/files")]
public sealed class FilesController : ControllerBase
{
    private readonly FileService fileService;

    public FilesController(FileService fileService)
    {
        this.fileService = fileService;
    }

    [HttpPost(Name = "PostFile")]
    [Authorize(Policy = PermissionClaims.FilesCreate)]
    [Consumes("multipart/form-data")]
    // The transport-level cap comes from the admin-editable upload setting (issue #421 Wave 4), applied
    // per-request by the size-limit middleware; over-cap bodies are rejected with 413 before the action
    // runs. FileValidationService re-checks the same number on the parsed file.
    [UploadSizeLimit]
    [EnableRateLimiting(FileUploadRateLimiting.UploadPolicy)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(FileUploadResponse))]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status507InsufficientStorage, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Upload a file")]
    [EndpointDescription(@"Upload a file with optional description. Returns file metadata. 'area' (Finance, Journal or Library) is
required and only decides which folder on the file store holds the bytes (issue #448); it never affects who may read or
link the file. There is no contacts area here: contact images go through the avatar endpoint. 'fileType' (default Other),
'validFrom', 'validTo', 'issuedAt' and 'issuedBy' (a contact id) are optional and describe the document wherever the file
is attached.")]
    public async Task<IActionResult> UploadFile(
        //[FromForm] // The OpenAPI generator did not handle [FromForm] on IFormFile correctly, so we rely on the default binding behavior for multipart/form-data
        IFormFile file,
        // Nullable with [Required], so an omitted area reads as required rather than as an invalid enum value (the
        // ContractPartyRequest.Role precedent); FileUploadArea has no 0 and no contacts member.
        [FromForm, Required, EnumDataType(typeof(FileUploadArea))] FileUploadArea? area,
        [FromForm, StringLength(256)] string? description,
        // The document details (issue #792). Separate scalars, so the form can carry an issuer's id but never a contact.
        [FromForm, EnumDataType(typeof(FileType))] FileType fileType = FileType.Other,
        [FromForm] DateTime? validFrom = null,
        [FromForm] DateTime? validTo = null,
        [FromForm] DateTime? issuedAt = null,
        [FromForm] Guid? issuedBy = null,
        CancellationToken cancellationToken = default)
    {
        if (file is null)
        {
            return this.BadRequestProblem("File is required");
        }

        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var details = new FileDetails
        {
            FileType = fileType,
            ValidFrom = validFrom,
            ValidTo = validTo,
            IssuedAt = issuedAt,
            IssuedBy = issuedBy,
        };
        var result = await fileService.UploadFileAsync(
            file.ToFileUpload(), area!.Value, userId, description, details, cancellationToken);
        return CreatedAtAction(nameof(GetFileMetadata), new { id = result.Id }, result);
    }

    [HttpGet(Name = "GetFiles")]
    [Authorize(Policy = PermissionClaims.FilesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<FileListItem>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("List files")]
    [EndpointDescription("List files with search, filtering, sorting, and pagination.")]
    public async Task<IActionResult> GetFiles(
        [FromQuery] FilesQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var result = await fileService.ListAsync(query, cancellationToken);

        return Ok(result);
    }

    [HttpGet("{id}", Name = "GetFileMetadata")]
    [Authorize(Policy = PermissionClaims.FilesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileMetadataResponse))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get file metadata")]
    [EndpointDescription("Get metadata for a specific file by ID.")]
    public async Task<IActionResult> GetFileMetadata(
        [FromRoute] Guid id,
        CancellationToken cancellationToken = default)
    {
        var metadata = await fileService.GetFileMetadataAsync(id, cancellationToken);

        if (metadata is null)
        {
            return this.NotFoundProblem($"File ID {id} not found.");
        }

        return Ok(metadata);
    }

    [HttpGet("{id}/content", Name = "DownloadFile")]
    [Authorize(Policy = PermissionClaims.FilesRead)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Download file content")]
    [EndpointDescription("Download the binary content of a file.")]
    public async Task<IActionResult> DownloadFile(
        [FromRoute] Guid id,
        CancellationToken cancellationToken = default)
    {
        var (metadata, content) = await fileService.GetFileContentAsync(id, cancellationToken);

        if (metadata is null || content is null)
        {
            return this.NotFoundProblem($"File ID {id} not found.");
        }

        // nosniff stops the browser from re-interpreting a mislabeled upload (e.g. an SVG/HTML body)
        // and rendering it inline in the app origin — alongside the forced attachment disposition,
        // written by File(..., fileDownloadName), never by hand (issue #247). The shared helper also
        // hands the framework the strong ETag (304, If-Range) and range processing (issue #448 §5.3).
        return this.ServeDocument(metadata, content);
    }

    [HttpPut("{id}/metadata", Name = "UpdateFileMetadata")]
    [Authorize(Policy = PermissionClaims.FilesUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileMetadataResponse))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update file metadata")]
    [EndpointDescription(@"Rename a file, replace its description, and edit its document details. 'details' is optional: absent or
null leaves the stored details alone. When present it is a full replacement: an omitted date or issuer clears the stored
value, and 'fileType' may not be omitted. The details show on every record the file is attached to.")]
    public async Task<IActionResult> UpdateFileMetadata(
        [FromRoute] Guid id,
        [FromBody] UpdateFileMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var updatedMetadata = await fileService.UpdateFileMetadataAsync(id, request, userId, cancellationToken);

        if (updatedMetadata is null)
        {
            return this.NotFoundProblem($"File ID {id} not found.");
        }

        return Ok(updatedMetadata);
    }

    [HttpDelete("{id}", Name = "DeleteFile")]
    [Authorize(Policy = PermissionClaims.FilesDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete file")]
    [EndpointDescription("Delete a file and its associated data.")]
    public async Task<IActionResult> DeleteFile(
        [FromRoute] Guid id,
        CancellationToken cancellationToken = default)
    {
        var deleted = await fileService.DeleteFileAsync(id, cancellationToken);

        if (!deleted)
        {
            return this.NotFoundProblem($"File ID {id} not found.");
        }

        return NoContent();
    }
}
