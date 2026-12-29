using System.Globalization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;

namespace Odyssey.ApiClient.Resources;

/// <summary>
/// Typed client for the file endpoints — upload, attach to an account/transaction, fetch
/// content, update metadata. Owns the multipart construction and content-stream reading for every
/// file-touching page. Upload returns an <see cref="ApiResult{T}"/>
/// so the caller can tell storage full, unavailable and rate-limited apart (issue #449); attach
/// <b>throws</b> on failure (callers run per-file loops that count or report failures); the metadata/content
/// reads return <c>null</c> on failure; the list, update and delete methods return an
/// <see cref="ApiResult"/> so the server's reason reaches the caller. User messaging stays
/// with the caller.
/// </summary>
public interface IFilesApiClient
{
    /// <summary>
    /// Uploads the raw file (multipart) into <paramref name="area"/>'s folder on the file store (issue #448) and returns its
    /// stored metadata. Never throws on an HTTP failure: the result carries the status, the problem and any
    /// <c>Retry-After</c>. Throws <see cref="ArgumentOutOfRangeException"/> on an undefined area, before any request. The
    /// area is placement only; it is chosen by the uploading surface, never by the user. <paramref name="details"/> are the
    /// file's document details; omitted, the file is stored as <see cref="FileType.Other"/> with none.
    /// </summary>
    Task<ApiResult<FileUploadResponse>> UploadAsync(ApiUpload file, FileUploadArea area, string? fileName = null, FileDetails? details = null, CancellationToken ct = default);

    /// <summary>Attaches an already-uploaded file to an account. Throws on failure.</summary>
    Task AttachToAccountAsync(Guid accountId, Guid fileId, CancellationToken ct = default);

    /// <summary>Attaches an already-uploaded file to a transaction. Throws on failure.</summary>
    Task AttachToTransactionAsync(Guid transactionId, Guid fileId, CancellationToken ct = default);

    /// <summary>Fetches a file's stored metadata (name/type/size/…). Returns <c>null</c> on any failure
    /// (missing, or the caller lacks <c>files.read</c>) — callers treat that as "Unavailable".</summary>
    Task<FileMetadataResponse?> GetMetadataAsync(Guid fileId, CancellationToken ct = default);

    /// <summary>The same read with its outcome, for a caller that must tell a deleted file (<c>404</c>) from a read that
    /// can be tried again.</summary>
    Task<ApiResult<FileMetadataResponse>> ReadMetadataAsync(Guid fileId, CancellationToken ct = default);

    /// <summary>The absolute URL of a file's content endpoint, resolved against the configured API base
    /// (the same way the typed clients form request URLs) so it works both behind the nginx <c>/api/</c>
    /// proxy and against an absolute API host. Suitable as an <c>&lt;img src&gt;</c>; the auth cookie rides
    /// along same-origin. Requires <c>files.read</c>.</summary>
    string ContentUrl(Guid fileId);

    /// <summary>Fetches a file's bytes + content type. Returns <c>null</c> on failure.</summary>
    Task<ApiFile?> GetContentAsync(Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// Updates a file's name and description and, when <paramref name="details"/> is given, replaces its document details
    /// as a whole (omitted, they are left alone). On success the value is the stored metadata; on failure the
    /// result carries the server's problem (a <c>400</c> naming the bad field, a <c>409</c> name clash),
    /// so the caller can tell the user why rather than only that it failed.
    /// </summary>
    Task<ApiResult<FileMetadataResponse>> UpdateMetadataAsync(Guid fileId, string? description, string fileName, FileDetails? details = null, CancellationToken ct = default);

    /// <summary>One page of the flat file list (the Files page), with search, kind filter and sort.</summary>
    Task<ApiResult<PagedResult<FileListItem>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? kinds = null,
        string? sortBy = null, string? sortDir = null, CancellationToken ct = default);

    /// <summary>Every file in one window.</summary>
    Task<ApiResult<List<FileListItem>>> ListAllAsync(CancellationToken ct = default);

    /// <summary>Deletes a file outright. Attachments to accounts/transactions are detached separately.</summary>
    Task<ApiResult> DeleteAsync(Guid fileId, CancellationToken ct = default);
}

/// <inheritdoc cref="IFilesApiClient" />
public sealed class FilesApiClient(IOdysseyApi api) : IFilesApiClient
{
    /// <summary>The 64 MB default upload cap, declared once rather than per page.</summary>
    public const long DefaultMaxFileSizeBytes = 64L * 1024 * 1024;

    private const string Base = "api/files";

    public Task<ApiResult<FileUploadResponse>> UploadAsync(ApiUpload file, FileUploadArea area, string? fileName = null, FileDetails? details = null, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(area))
        {
            throw new ArgumentOutOfRangeException(nameof(area), area, "Choose Finance or Journal.");
        }

        var upload = string.IsNullOrWhiteSpace(fileName) ? file : file with { FileName = fileName };
        return api.UploadAsync<FileUploadResponse>(
            "api/files", upload, ct: ct, fields: [new KeyValuePair<string, string>("area", area.ToString()), .. DetailFields(details)]);
    }

    private static IEnumerable<KeyValuePair<string, string>> DetailFields(FileDetails? details)
    {
        if (details is null)
        {
            yield break;
        }

        yield return new("fileType", ((int)details.FileType).ToString(CultureInfo.InvariantCulture));
        foreach (var (name, date) in new[] { ("validFrom", details.ValidFrom), ("validTo", details.ValidTo), ("issuedAt", details.IssuedAt) })
        {
            if (date is { } value)
            {
                yield return new(name, value.ToString("O", CultureInfo.InvariantCulture));
            }
        }

        if (details.IssuedBy is { } issuer)
        {
            yield return new("issuedBy", issuer.ToString());
        }
    }

    public async Task AttachToAccountAsync(Guid accountId, Guid fileId, CancellationToken ct = default)
    {
        var result = await api.SendAsync(HttpMethod.Post, $"api/accounts/{accountId}/files",
            new AttachAccountFileRequest { FileId = fileId }, ct);
        if (!result.IsSuccess)
        {
            throw new Exception($"Failed to attach file: {result.Error}");
        }
    }

    public async Task AttachToTransactionAsync(Guid transactionId, Guid fileId, CancellationToken ct = default)
    {
        var result = await api.SendAsync(HttpMethod.Post, $"api/transactions/{transactionId}/files",
            new AttachTransactionFileRequest { FileId = fileId }, ct);
        if (!result.IsSuccess)
        {
            throw new Exception($"Failed to attach file: {result.Error}");
        }
    }

    public async Task<FileMetadataResponse?> GetMetadataAsync(Guid fileId, CancellationToken ct = default) =>
        (await ReadMetadataAsync(fileId, ct)).Value;

    public Task<ApiResult<FileMetadataResponse>> ReadMetadataAsync(Guid fileId, CancellationToken ct = default) =>
        api.GetAsync<FileMetadataResponse>($"{Base}/{fileId}", ct);

    public string ContentUrl(Guid fileId) =>
        new Uri(api.BaseAddress!, $"api/files/{fileId}/content").ToString();

    public async Task<ApiFile?> GetContentAsync(Guid fileId, CancellationToken ct = default) =>
        (await api.GetFileAsync($"api/files/{fileId}/content", fileId.ToString(), ct: ct)).Value;

    public Task<ApiResult<FileMetadataResponse>> UpdateMetadataAsync(Guid fileId, string? description, string fileName, FileDetails? details = null, CancellationToken ct = default) =>
        api.SendAsync<FileMetadataResponse>(HttpMethod.Put, $"{Base}/{fileId}/metadata",
            new UpdateFileMetadataRequest { Description = description, FileName = fileName, Details = details }, ct);

    public Task<ApiResult<PagedResult<FileListItem>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? kinds = null,
        string? sortBy = null, string? sortDir = null, CancellationToken ct = default) =>
        api.GetPagedAsync<FileListItem>(
            PagedQuery.For(Base)
                .Window(page, pageSize)
                .Add("search", search)
                .AddMany("kind", kinds)
                .Add("sortBy", sortBy)
                .Add("sortDir", sortDir)
                .Build(),
            ct);

    public Task<ApiResult<List<FileListItem>>> ListAllAsync(CancellationToken ct = default) =>
        api.GetAllAsync<FileListItem>(PagedQuery.For(Base).Build(), ct);

    public Task<ApiResult> DeleteAsync(Guid fileId, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"{Base}/{fileId}", null, ct);
}
