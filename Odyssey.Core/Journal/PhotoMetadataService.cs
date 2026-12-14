using Microsoft.Extensions.Logging;
using Odyssey.Core.Finance;

namespace Odyssey.Core.Journal;

/// <summary>
/// Runs metadata extraction for an uploaded image: reads a bounded prefix of the upload stream (§5.5), then runs the
/// pure extractor under a wall-clock timeout. Best-effort and never fatal — any failure (unreadable
/// stream, timeout, corrupt data) is logged at Warning and yields <see cref="PhotoMetadata.Empty"/>.
/// </summary>
/// <remarks>
/// The read size and the timeout are settings (issue #434 keys 4 and 5), read through the journal limits
/// lookup: one cached read per extraction, on a path that already reads the upload. There is no options
/// class behind them: the fallback for a degraded read is <c>SystemSettingsDefaults</c>, resolved inside
/// the lookup — one number, one place, and no tuning key that can silently disagree with the database.
///
/// <para>
/// The read-size setting holds <strong>megabytes</strong> (matching the other size settings), and the
/// lookup converts to bytes once at its own boundary so no consumer repeats the arithmetic.
/// </para>
/// </remarks>
public sealed class PhotoMetadataService(
    IPhotoMetadataExtractor extractor,
    IJournalLimitsLookup limits,
    ILogger<PhotoMetadataService> logger)
{
    /// <summary>
    /// Extraction for an upload not yet stored (issue #428 §3.2): a bounded prefix of <paramref name="content"/>,
    /// which is left positioned at its start for the write that follows.
    /// </summary>
    public Task<PhotoMetadata> ExtractFromStreamAsync(Stream content, CancellationToken cancellationToken = default) =>
        ExtractAsync(async readBytes =>
        {
            content.Position = 0;
            var prefix = await Originals.PhotoOriginalSource.ReadUpToAsync(content, readBytes, cancellationToken);
            content.Position = 0;
            return prefix;
        }, cancellationToken);

    /// <summary>
    /// Extraction over a prefix reader: <paramref name="readPrefix"/> is asked for the configured number of bytes (the
    /// setting is in megabytes; the reader gets bytes). Best-effort — any failure yields <see cref="PhotoMetadata.Empty"/>.
    /// </summary>
    public async Task<PhotoMetadata> ExtractAsync(Func<int, Task<byte[]?>> readPrefix, CancellationToken cancellationToken = default)
    {
        try
        {
            var effectiveLimits = await limits.GetAsync(cancellationToken);
            var readBytes = (int)Math.Min(effectiveLimits.PhotoMetadataReadBytes, int.MaxValue);

            var prefix = await readPrefix(readBytes);
            if (prefix is null || prefix.Length == 0)
            {
                return PhotoMetadata.Empty;
            }

            // Math.Max(1, ...) is kept: the setting's [Range] floor is 1, but a row planted outside the
            // HTTP path could still be 0, and a zero timeout would fail every extraction outright.
            var timeout = TimeSpan.FromSeconds(
                Math.Max(1, effectiveLimits.PhotoMetadataExtractionTimeoutSeconds));
            return await Task.Run(() => extractor.Extract(prefix), cancellationToken).WaitAsync(timeout, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Photo metadata extraction failed; proceeding with no metadata.");
            return PhotoMetadata.Empty;
        }
    }
}
