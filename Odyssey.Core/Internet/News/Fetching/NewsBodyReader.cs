using System.IO.Compression;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Dtos;

namespace Odyssey.Core.Internet.News.Fetching;

/// <summary>The outcome of reading a response body under its cap.</summary>
public enum NewsBodyOutcome
{
    Ok = 0,

    /// <summary>Over the cap after decompression (a gzip bomb included): <c>TooLarge</c>.</summary>
    TooLarge = 1,

    /// <summary>A <c>Content-Encoding</c> the reader does not decode: <c>Unsupported</c>.</summary>
    UnsupportedEncoding = 2,

    /// <summary>The compressed stream is corrupt: <c>ParseError</c>.</summary>
    CorruptEncoding = 3,

    /// <summary>The body turned out large while another large body held the slot: a transient skip.</summary>
    LargeBodyBusy = 4,
}

public sealed record NewsBodyResult(NewsBodyOutcome Outcome, byte[] Body)
{
    public bool IsOk => Outcome == NewsBodyOutcome.Ok;
}

/// <summary>
/// Reads a body while streaming it (§3.4 step 3, §6.2): decompression is done here, not by the handler, so the cap
/// applies to the DECOMPRESSED bytes and a reader stops at the cap instead of inflating a bomb. Stacked encodings
/// (<c>gzip, br</c>) are undone in reverse order.
/// </summary>
public static class NewsBodyReader
{
    /// <summary>
    /// The decompressed feed body cap (§3.4 step 3). Parsing a body this size peaks at about 1 GB, and at about 1.5 GB for a
    /// hostile one, so it depends on <see cref="LargeFeedBodyBytes"/>, on the parser's per-item bounds and on the worker's
    /// <c>mem_limit</c> in both compose files.
    /// </summary>
    public const long MaxFeedBodyBytes = 100L * 1024 * 1024;

    /// <summary>Above this a feed body is large: one is held at a time per process, so parallel fetches cannot exhaust its memory.</summary>
    public const long LargeFeedBodyBytes = 10L * 1024 * 1024;

    /// <summary>
    /// The most content codings a response may stack. Each one wraps another decompression stream, and a read
    /// recurses through every layer, so an unbounded list (a 64 KB header holds thousands) overflows the stack and
    /// kills the worker process. No real server stacks more than two.
    /// </summary>
    public const int MaxContentCodings = 2;

    /// <param name="tryEnterLargeBody">
    /// Called at most once, before the body grows past <see cref="LargeFeedBodyBytes"/>; <c>false</c> stops the read as
    /// <see cref="NewsBodyOutcome.LargeBodyBusy"/>. The caller owns whatever it took.
    /// </param>
    public static async Task<NewsBodyResult> ReadAsync(
        HttpContent content, long maxBytes, CancellationToken cancellationToken, Func<bool>? tryEnterLargeBody = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Headers.ContentLength is { } declared && declared > maxBytes && content.Headers.ContentEncoding.Count == 0)
        {
            return new NewsBodyResult(NewsBodyOutcome.TooLarge, []);
        }

        if (content.Headers.ContentEncoding.Count(e => e.Trim() is { Length: > 0 } coding && !coding.Equals("identity", StringComparison.OrdinalIgnoreCase)) > MaxContentCodings)
        {
            return new NewsBodyResult(NewsBodyOutcome.UnsupportedEncoding, []);
        }

        Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        var opened = new List<Stream> { stream };
        try
        {
            foreach (var encoding in content.Headers.ContentEncoding.Reverse())
            {
                switch (encoding.Trim().ToLowerInvariant())
                {
                    case "gzip" or "x-gzip":
                        stream = new GZipStream(stream, CompressionMode.Decompress);
                        break;
                    case "deflate":
                        stream = new ZLibStream(stream, CompressionMode.Decompress);
                        break;
                    case "br":
                        stream = new BrotliStream(stream, CompressionMode.Decompress);
                        break;
                    case "identity" or "":
                        continue;
                    default:
                        return new NewsBodyResult(NewsBodyOutcome.UnsupportedEncoding, []);
                }

                opened.Add(stream);
            }

            return await ReadCappedAsync(stream, maxBytes, cancellationToken, tryEnterLargeBody);
        }
        catch (InvalidDataException)
        {
            return new NewsBodyResult(NewsBodyOutcome.CorruptEncoding, []);
        }
        finally
        {
            for (var k = opened.Count - 1; k >= 0; k--)
            {
                await opened[k].DisposeAsync();
            }
        }
    }

    /// <summary>Reads at most <paramref name="maxBytes"/>; one byte more is <see cref="NewsBodyOutcome.TooLarge"/>.</summary>
    public static async Task<NewsBodyResult> ReadCappedAsync(
        Stream stream, long maxBytes, CancellationToken cancellationToken, Func<bool>? tryEnterLargeBody = null)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                return new NewsBodyResult(NewsBodyOutcome.Ok, buffer.ToArray());
            }

            if (buffer.Length + read > maxBytes)
            {
                return new NewsBodyResult(NewsBodyOutcome.TooLarge, []);
            }

            if (tryEnterLargeBody is not null && buffer.Length + read > LargeFeedBodyBytes)
            {
                if (!tryEnterLargeBody())
                {
                    return new NewsBodyResult(NewsBodyOutcome.LargeBodyBusy, []);
                }

                tryEnterLargeBody = null;
            }

            buffer.Write(chunk, 0, read);
        }
    }
}

/// <summary>
/// The HTTP validators (§8.7, AC 23): an <c>ETag</c> or <c>Last-Modified</c> containing CR/LF, a control or anything
/// outside printable ASCII is dropped — never stored and never sent back. Only spaces are trimmed, so a trailing line
/// break is a rejection, not something quietly cut off.
/// </summary>
public static class NewsValidators
{
    public static string? SanitizeETag(string? value)
    {
        var trimmed = value?.Trim(' ');
        return IsPrintableAscii(trimmed) && trimmed!.Length <= NewsLimits.MaxETagLength ? trimmed : null;
    }

    /// <summary>Kept as received when it is printable ASCII, fits its column and is a date at all.</summary>
    public static string? SanitizeLastModified(string? value)
    {
        var trimmed = value?.Trim(' ');
        return IsPrintableAscii(trimmed) && trimmed!.Length <= NewsLimits.MaxLastModifiedLength && NewsDates.Parse(trimmed) is not null
            ? trimmed
            : null;
    }

    private static bool IsPrintableAscii(string? value) =>
        !string.IsNullOrEmpty(value) && value.All(c => c is >= ' ' and <= '~');
}
