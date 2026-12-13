using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Odyssey.Core.Journal.Interop;
using Odyssey.Dtos;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The one header block and the one overrun rule every streaming file export shares (issue #718, DU-5), so the
/// exports cannot drift apart again: before it, only some sent <c>Cache-Control: no-store</c>.
/// </summary>
internal static class StreamingDownload
{
    /// <summary>
    /// Writes the attachment headers before the first body byte: <c>nosniff</c> (the browser must not re-interpret
    /// the body as anything but <paramref name="contentType"/>), <c>no-store</c> (an export is personal data, so no
    /// intermediary keeps a copy), the download file name, and the promised row count (<see cref="ExportHeaders.Rows"/>).
    /// </summary>
    public static void ApplyAttachmentHeaders(HttpResponse response, string fileName, string contentType, int rowCount)
    {
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.CacheControl = "no-store";
        response.ContentType = contentType;
        var contentDisposition = new ContentDispositionHeaderValue("attachment");
        contentDisposition.SetHttpFileName(fileName);
        response.Headers[HeaderNames.ContentDisposition] = contentDisposition.ToString();
        response.Headers[ExportHeaders.Rows] = rowCount.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs a streaming <c>.ics</c> export. When it overruns the byte cap the body has already started, so no status
    /// can be sent: the connection is aborted, so the download fails rather than ending early and looking complete.
    /// </summary>
    public static async Task StreamIcsAsync(HttpContext context, Func<Task> stream)
    {
        try
        {
            await stream();
        }
        catch (IcsExportSizeExceededException)
        {
            context.Abort();
        }
    }
}
