namespace Odyssey.Core.Journal.Interop;

/// <summary>
/// Shared validation bounds for the ICS/vCard import pipelines (Calendar/JournalEntry/Task/Contact,
/// architect finding F-9), for the two that are genuinely compile-time and the file-URI scheme.
///
/// <para>
/// No samples-per-reason or links-per-kind cap here: both are settings (issue #434 §9-A). A compiled
/// link cap would duplicate the <c>JournalEntryMaxLinksPerKind</c>/<c>JournalTaskMaxLinksPerKind</c>
/// settings, so an administrator who lowered either one would see it honoured on the create/update path
/// and silently ignored on the ICS import path.
/// </para>
///
/// <para>
/// The two lengths below stay compiled on purpose (Non-Goal 6): they are wire-format validation bounds
/// matched to the entity column widths, so raising one past its column length would push the failure
/// from a clean per-row import skip to a <c>DbUpdateException</c>. <see cref="FileUriScheme"/> is a
/// format identifier, not a limit.
/// </para>
/// </summary>
internal static class ImportLimits
{
    /// <summary>Max title length accepted on import; a longer title is skipped, not truncated.</summary>
    public const int MaxTitleLength = 200;

    /// <summary>Max description/content length accepted on import; a longer body is skipped, not
    /// truncated.</summary>
    public const int MaxContentLength = 4096;

    /// <summary>URI scheme Odyssey emits/recognizes for a file attachment reference (<c>ATTACH</c>).</summary>
    public const string FileUriScheme = "odyssey-file";
}
