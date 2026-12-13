using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Odyssey.Core.Journal;
using Odyssey.Core.Journal.Interop;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The one response shape every calendar <c>.ics</c> export and summary shares (issue #516 §3, A8), so the four exports
/// cannot disagree about headers, the not-found body or what a mid-stream byte-cap overrun does.
/// </summary>
internal static class CalendarIcsExportResponder
{
    /// <summary>The content type of every <c>.ics</c> export.</summary>
    public const string IcsContentType = "text/calendar; charset=utf-8";

    // The caller's attachment access for one export (issue #521 §5.4): the mode, and the two read claims.
    private static CalendarIcsAttachmentAccess Access(ControllerBase controller, IcsAttachmentsMode mode) =>
        new(mode, controller.User.HasPermission(PermissionClaims.FilesRead), controller.User.HasPermission(PermissionClaims.PhotosRead));

    public static async Task<IActionResult> StreamAsync(
        ControllerBase controller, CalendarIcsService service, CalendarIcsExportScope scope, string notFound,
        CancellationToken cancellationToken, IcsAttachmentsMode attachments = IcsAttachmentsMode.Include)
    {
        var response = controller.Response;
        var found = true;
        await StreamingDownload.StreamIcsAsync(controller.HttpContext, async () =>
            found = await service.ExportStreamingAsync(scope, response.Body,
                (fileName, rowCount) => StreamingDownload.ApplyAttachmentHeaders(response, fileName, IcsContentType, rowCount),
                cancellationToken, includePlaceNames: controller.User.HasPermission(PermissionClaims.LocationsRead),
                userId: controller.User.ActingUserId(), access: Access(controller, attachments)));

        return found ? new EmptyResult() : controller.NotFoundProblem(notFound);
    }

    public static async Task<ActionResult<CalendarIcsExportSummary>> SummarizeAsync(
        ControllerBase controller, CalendarIcsService service, CalendarIcsExportScope scope, string notFound,
        CancellationToken cancellationToken, IcsAttachmentsMode attachments = IcsAttachmentsMode.Include) =>
        await service.SummarizeExportAsync(scope, cancellationToken, Access(controller, attachments)) is { } summary
            ? summary
            : controller.NotFoundProblem(notFound);
}
