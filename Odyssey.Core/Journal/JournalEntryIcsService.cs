using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Finance;
using Odyssey.Context;
using Odyssey.Dtos.Journal;
using Odyssey.Core.Journal.Interop;
using Ical.Net.Serialization;
using IcalCalendar = Ical.Net.Calendar;
using IcalJournal = Ical.Net.CalendarComponents.Journal;
using CalDateTime = Ical.Net.DataTypes.CalDateTime;
using Attachment = Ical.Net.DataTypes.Attachment;

namespace Odyssey.Core.Journal;

/// <summary>
/// VJOURNAL/.ics (RFC 5545 §3.6.3) import/export for the shared journal-entries board (issue #339).
/// Structurally parallel to <c>TaskIcsService</c>/<c>CalendarIcsService</c>: export emits one
/// <c>VJOURNAL</c> per matching entry; import parses <c>parsed.Journals</c>, matches each by <c>UID</c>
/// against <see cref="JournalEntry.ExternalUid"/> (update in place) or creates a new row, and aggregates
/// per-component problems into a skip summary rather than failing the whole file.
/// <para>
/// This service writes <b>directly</b> against <see cref="OdysseyContext"/> — it does not call
/// <c>JournalEntryService.Create/Update</c>, whose link validation throws on any unresolved reference,
/// the opposite of this feature's skip-and-continue contract. Every field/link is resolved and validated
/// before the single batched <c>SaveChanges</c>, so nothing partially-invalid ever reaches EF.
/// </para>
/// </summary>
public partial class JournalEntryIcsService
{
    private const int MaxTitleLength = ImportLimits.MaxTitleLength;
    private const int MaxContentLength = ImportLimits.MaxContentLength;
    private const int MaxLocationLength = 300;
    private const int MaxExternalUidLength = 255;
    private const string ProductId = "-//Odyssey//Journal//EN";
    private const string FileUriScheme = ImportLimits.FileUriScheme;
    private const string PhotoUriScheme = "odyssey-photo";
    private const string LocationProperty = "X-ODYSSEY-LOCATION";
    private const string ContactProperty = "X-ODYSSEY-CONTACT";
    private const string UntitledEntry = "(untitled)";

    /// <summary>
    /// Reported when an entry carries more links of one kind than the cap allows (issue #434 §9-A).
    ///
    /// <para>
    /// This path used to cap and move on <em>silently</em>. That is a deliberate, declared contract
    /// change, not a bug fix: a silent cap is indistinguishable from data loss to the user, and the
    /// task import already reported its own capped links. The number is interpolated because the cap is
    /// admin-editable — a literal in the text would go stale the moment it changed.
    /// </para>
    /// </summary>
    internal static string LinksCappedReason(int maxLinksPerKind) => ImportLinks.LinksCappedReason("entry", maxLinksPerKind);

    private readonly OdysseyContext context;
    private readonly IContactLookup contacts;
    private readonly IFileLookup files;
    private readonly IPhotoLookup photos;
    private readonly IImportExportLimitsLookup limits;
    private readonly IJournalLimitsLookup journalLimits;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<JournalEntryIcsService> logger;
    private readonly StoredFileContentSource? fileContent;
    private readonly PhotoOriginalSource? photoContent;
    private readonly StoredFileWriter? fileWriter;
    private readonly FileValidationService fileValidation;
    private readonly IUploadLimitsLookup? uploadLimits;
    private readonly PhotoService? photoService;
    private readonly long transportFileCeiling;

    // journalLimits is a SECOND lookup, newly injected in issue #434 to fix defect A: this service
    // enforced a hardcoded 50 links per kind while an administrator's JournalEntryMaxLinksPerKind
    // setting was honoured on the create/update path and silently ignored here — the precise "I lowered
    // the limit and it did not take effect" failure the settings feature refuses to ship.
    //
    // A second lookup rather than mirroring the cap onto ImportExportLimits, which was tried and
    // abandoned: SystemSettingDescriptor.CacheKeyToEvict is a single string, so a mirrored value would
    // sit behind two cache entries with only one evicted, and the two records degrade by different
    // rules. One owner, one cache key, one eviction, one degraded rule. The cost is one extra CACHED
    // read per import — a warm in-process dictionary hit on a request that already performs several
    // database round-trips and holds one of only two global import permits. No extra database query.
    public JournalEntryIcsService(
        OdysseyContext context,
        IContactLookup contacts,
        IFileLookup files,
        IPhotoLookup photos,
        IImportExportLimitsLookup limits,
        IJournalLimitsLookup journalLimits,
        ILogger<JournalEntryIcsService> logger,
        TimeProvider? timeProvider = null,
        StoredFileContentSource? fileContent = null,
        PhotoOriginalSource? photoContent = null,
        StoredFileWriter? fileWriter = null,
        FileValidationService? fileValidation = null,
        IUploadLimitsLookup? uploadLimits = null,
        PhotoService? photoService = null,
        IOptions<FileStorageOptions>? fileStorageOptions = null)
    {
        // The file and photo collaborators are optional so a unit test without a store still builds one; without them
        // attached files and photos export as bare references and inline ones cannot be imported.
        this.fileContent = fileContent;
        this.photoContent = photoContent;
        this.fileWriter = fileWriter;
        this.fileValidation = fileValidation ?? new FileValidationService();
        this.uploadLimits = uploadLimits;
        this.photoService = photoService;
        transportFileCeiling = (fileStorageOptions?.Value ?? new FileStorageOptions()).MaxFileSizeBytes;
        this.context = context;
        this.contacts = contacts;
        this.files = files;
        this.photos = photos;
        this.limits = limits;
        this.journalLimits = journalLimits;
        this.logger = logger;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    // ── Parsing helpers ─────────────────────────────────────────────────────────
    // Parses an ATTACH value. Returns false for a non-Odyssey scheme (a real third-party file link — ignored
    // entirely). Returns true with the lowercased scheme; fileId is null when the scheme matches but the
    // value isn't a GUID (a malformed odyssey reference — the caller counts it as a skipped link).
    private static bool TryParseAttachment(Attachment attachment, out string? scheme, out Guid? fileId)
    {
        scheme = null;
        fileId = null;
        var uri = attachment.Uri;
        if (uri is null)
        {
            return false;
        }

        var uriScheme = uri.Scheme.ToLowerInvariant();
        if (uriScheme != FileUriScheme && uriScheme != PhotoUriScheme)
        {
            return false;
        }

        scheme = uriScheme;
        var raw = uri.OriginalString;
        var value = raw.Length > uriScheme.Length + 1 ? raw[(uriScheme.Length + 1)..] : string.Empty;
        if (Guid.TryParse(value, out var parsed))
        {
            fileId = parsed;
        }

        return true;
    }

    private enum StatusIntent
    {
        Absent,
        Active,
        Cancelled,
    }

    private static StatusIntent FromVJournalStatus(string? raw)
    {
        var status = raw?.Trim().ToUpperInvariant();
        return status switch
        {
            null or "" => StatusIntent.Absent,
            "CANCELLED" => StatusIntent.Cancelled,
            // FINAL/DRAFT and any other recognized-active/unknown value keep the entry active (§9).
            _ => StatusIntent.Active,
        };
    }

    private static DateTime? ToEntryDate(CalDateTime? start)
    {
        if (start is null)
        {
            return null;
        }

        try
        {
            return DateTimeNormalization.NormalizeToUtc(start.Value.Date);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    // True when a caller-/import-supplied UID contains a control character or leading/trailing whitespace
    // (§5 step 3.2a). Rejecting edge whitespace keeps the ordinal in-memory match consistent with the
    // column's PAD SPACE (utf8mb4_bin) unique index.
    // The rule the create/update DTOs apply through [RegularExpression] (issue #287 L8), so the import
    // and the API accept the same UIDs. Two details mirror RegularExpressionAttribute rather than a bare
    // IsMatch: the match must span the whole value (.NET's '$' also matches before a trailing '\n'),
    // and "" is rejected here where the attribute lets it through, because an empty UID identifies
    // nothing to match on.
    private static readonly Regex ExternalUidRule = new(JournalEntryExternalUidRules.Pattern, RegexOptions.Compiled);

    internal static bool IsValidExternalUid(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        var match = ExternalUidRule.Match(value);
        return match.Success && match.Index == 0 && match.Length == value.Length;
    }

    /// <summary>Whether the multipart part's content type is acceptable for an <c>.ics</c> upload — the
    /// extension and the parse are the real gates. Public for edge gating in the controller.</summary>
    public static bool IsAcceptedContentType(string? contentType) =>
        ImportFileReader.IsAcceptedContentType(contentType, ImportLinks.CalendarContentTypes);

    private sealed class LinkSkipCounts
    {
        public int Tags;
        public int Contacts;
        public int Attachments;
        public int Photos;
    }
}

