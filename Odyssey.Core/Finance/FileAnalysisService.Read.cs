using Odyssey.Dtos;
using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ContextJobStatus = Odyssey.Context.FileAnalysisJobStatus;
using ContextReviewStatus = Odyssey.Context.CandidateTransactionReviewStatus;
using ContextMatchStatus = Odyssey.Context.FileAnalysisMatchStatus;
using ContextMatchMethod = Odyssey.Context.MatchMethod;
using DtoJobStatus = Odyssey.Dtos.Finance.FileAnalysisJobStatus;
using DtoReviewStatus = Odyssey.Dtos.Finance.CandidateTransactionReviewStatus;
using DtoMatchStatus = Odyssey.Dtos.Finance.FileAnalysisMatchStatus;
using DtoMatchMethod = Odyssey.Dtos.Finance.MatchMethod;

namespace Odyssey.Core.Finance;

public partial class FileAnalysisService
{
    public async Task<ExistingFileAnalysisJob?> GetJobAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        // No enabled-gate (issue #444): the job is a historical record, like the audit log — and a client
        // polling a job the kill switch cancelled must be able to read that it was cancelled. The inline sweep
        // fails this one job if it went stale, so a missing worker never leaves a client polling for ever.
        await queue.SweepAsync(jobId: jobId, cancellationToken: cancellationToken);

        var job = await context.FileAnalysisJobs
            .Include(j => j.CandidateTransactions)
                .ThenInclude(c => c.MatchedTags)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job is null)
        {
            return null;
        }

        var contactNames = await LoadMatchedContactNamesAsync(job, cancellationToken);
        // Only used as the fallback for jobs predating AutoLinkThresholdInForce; a stamped job ignores it.
        var liveSettings = await settingsLookup.GetAsync(cancellationToken);
        return MapJob(job, contactNames, liveSettings.AutoLinkThreshold);
    }

    // Slim, batched id→name projection for the matched contacts: a single query over the distinct
    // ids (no N+1), names only — NOT a Mapster-mapped Contact DTO, which would deep-map notes/org
    // numbers and re-introduce a cross-claim leak through the file-analysis read path.
    private async Task<Dictionary<Guid, string>> LoadMatchedContactNamesAsync(
        FileAnalysisJob job, CancellationToken cancellationToken)
    {
        var ids = job.CandidateTransactions
            .Where(c => c.MatchedContactId.HasValue)
            .Select(c => c.MatchedContactId!.Value)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var refs = await contactLookup.ResolveRefsAsync(ids, cancellationToken);
        return refs.Values.ToDictionary(r => r.ContactId, r => r.Name);
    }

    /// <summary>
    /// Each file's latest analysis state for an account (issue #444 §5.3) — the one account-scoped read the
    /// Files surface drives its chips, its menu and the dialog's start mode from. See
    /// <see cref="ResumableAnalysisSummary"/> for the precedence; counts are SQL-projected, so no candidate
    /// free-text is materialised.
    /// </summary>
    public async Task<IReadOnlyList<ResumableAnalysisSummary>> GetResumableJobsAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        // No enabled-gate: these are reads of existing jobs, and View progress / View result
        // / Resume review must keep working while analysis is switched off.

        // 404 only when the account itself doesn't exist (an empty list otherwise).
        var accountExists = await context.Accounts
            .AnyAsync(a => a.AccountId == accountId, cancellationToken);
        if (!accountExists)
        {
            throw new DomainNotFoundException($"Account {accountId} not found.");
        }

        // One round-trip: every job for the account, projected to its file id, timestamps and SQL-computed
        // counts (COUNT + conditional COUNT) — never Include-then-count, which would pull candidate free-text.
        var jobs = await context.FileAnalysisJobs
            .AsNoTracking()
            .Where(j => j.AccountFile!.AccountId == accountId)
            .Select(j => new
            {
                FileId = j.AccountFile!.FileMetadataId,
                JobId = j.Id,
                j.Status,
                j.StartedAt,
                j.QueuedAt,
                j.TransferStartedAt,
                j.CompletedAt,
                j.FailureCode,
                CandidateCount = j.CandidateTransactions.Count,
                PendingCount = j.CandidateTransactions.Count(c => c.ReviewStatus == ContextReviewStatus.Pending),
            })
            .ToListAsync(cancellationToken);

        // Newest first by request time (QueuedAt, else the legacy StartedAt), tie-broken by id: deterministic.
        static DateTime At(DateTime? queued, DateTime? started) => queued ?? started ?? DateTime.MinValue;

        var summaries = new List<ResumableAnalysisSummary>();
        foreach (var file in jobs.GroupBy(x => x.FileId))
        {
            var ordered = file.OrderByDescending(x => At(x.QueuedAt, x.StartedAt)).ThenByDescending(x => x.JobId).ToList();
            var open = ordered.FirstOrDefault(x => x.Status is ContextJobStatus.Queued or ContextJobStatus.Running);
            var resumable = ordered.FirstOrDefault(x => x.Status == ContextJobStatus.Completed && x.PendingCount > 0);
            var newest = ordered[0];
            var newestFailed = newest.Status is ContextJobStatus.Failed or ContextJobStatus.Cancelled ? newest : null;

            var primary = open ?? resumable ?? newestFailed;
            if (primary is null)
            {
                continue; // never-analysed (no rows) or fully reviewed: uniformly absent
            }

            var latestFailure = newestFailed is not null && newestFailed.JobId != primary.JobId
                ? new LatestAnalysisFailure(
                    AnalysisJobId: newestFailed.JobId,
                    Status: MapJobStatus(newestFailed.Status),
                    FailureCode: newestFailed.FailureCode,
                    DocumentSent: FileAnalysisTerminal.DocumentSent(newestFailed.Status, newestFailed.QueuedAt, newestFailed.TransferStartedAt),
                    At: newestFailed.CompletedAt ?? At(newestFailed.QueuedAt, newestFailed.StartedAt))
                : null;
            var completed = primary.Status == ContextJobStatus.Completed;

            summaries.Add(new ResumableAnalysisSummary(
                FileId: file.Key,
                AnalysisJobId: primary.JobId,
                Status: MapJobStatus(primary.Status),
                StartedAt: primary.QueuedAt is null ? primary.StartedAt : primary.TransferStartedAt,
                CandidateCount: completed ? primary.CandidateCount : 0,
                PendingCount: completed ? primary.PendingCount : 0,
                DocumentSent: FileAnalysisTerminal.DocumentSent(primary.Status, primary.QueuedAt, primary.TransferStartedAt),
                FailureCode: primary.FailureCode,
                LatestFailure: latestFailure));
        }

        return summaries;
    }

    /// <summary>
    /// The external-AI transfer audit trail — every statement sent for analysis, newest first.
    /// User display name/email is not resolved here (the Finance domain has no identity context);
    /// callers enrich <see cref="FileAnalysisAuditEntry.User"/> from <see cref="FileAnalysisAuditEntry.RequestedByUserId"/>.
    /// </summary>
    public async Task<IReadOnlyList<FileAnalysisAuditEntry>> GetAuditLogAsync(CancellationToken cancellationToken = default)
    {
        // No enabled-gate: the audit trail is a historical accountability record that must stay
        // readable even after the analysis feature is turned off (records persist; the toggle only
        // controls whether new transfers can be initiated).

        var jobs = await context.FileAnalysisJobs
            .AsNoTracking()
            .Include(j => j.AccountFile)
                .ThenInclude(af => af!.FileMetadata)
            .Include(j => j.AccountFile)
                .ThenInclude(af => af!.Account)
            .Include(j => j.CandidateTransactions)
            // COALESCE(QueuedAt, StartedAt): a queued or never-started job sorts by its request time.
            .OrderByDescending(j => j.QueuedAt ?? j.StartedAt ?? DateTime.MinValue)
            .ToListAsync(cancellationToken);

        return jobs.Select(MapAuditEntry).ToList();
    }

    private static ExistingFileAnalysisJob MapJob(
        FileAnalysisJob job, IReadOnlyDictionary<Guid, string> contactNames,
        decimal liveAutoLinkThreshold) => new(
        Id: job.Id,
        AccountFileId: job.AccountFileId,
        Status: MapJobStatus(job.Status),
        FileTypeDetected: job.FileTypeDetected,
        StartedAt: job.StartedAt,
        CompletedAt: job.CompletedAt,
        FailureCode: job.FailureCode,
        FailureMessage: job.FailureMessage,
        AnalyzerProvider: job.AnalyzerProvider.ToString(),
        AnalyzerModel: job.AnalyzerModel,
        PromptVersion: job.PromptVersion,
        Candidates: job.CandidateTransactions.Select(c => MapCandidate(c, contactNames)).ToList(),
        MatchStatus: MapMatchStatus(job.MatchStatus),
        MatchFailureMessage: job.MatchFailureMessage,
        // The job's own stamped threshold, so a later edit cannot re-interpret a completed job's
        // stored confidences. Null only for jobs predating the column — those fall back to live.
        AutoLinkThreshold: (double)(job.AutoLinkThresholdInForce ?? liveAutoLinkThreshold),
        // Issue #433. A job without a stamp predates the feature and is names-only for its whole life.
        MatchVocabularyScope: job.MatchVocabularyScope ?? FileAnalysisMatchVocabularyScope.NamesOnly,
        ContactCount: job.ContactCount,
        TagCount: job.TagCount,
        AliasCount: job.AliasCount,
        TagDescriptionCount: job.TagDescriptionCount,
        VocabularyReduction: job.VocabularyReduction,
        QueuedAt: job.QueuedAt,
        TransferStartedAt: job.TransferStartedAt,
        DocumentSent: FileAnalysisTerminal.DocumentSent(job),
        ProcessorInForce: job.ProcessorInForce
    );

    private static FileAnalysisAuditEntry MapAuditEntry(FileAnalysisJob job)
    {
        var file = job.AccountFile?.FileMetadata;
        var account = job.AccountFile?.Account;
        var duration = job.StartedAt is { } started && job.CompletedAt is { } completed
            ? (long?)Math.Max(0, (long)(completed - started).TotalMilliseconds)
            : null;

        // The file's kind is not its live type: only a Statement can be queued, and a later edit must not rewrite what was sent.
        return new FileAnalysisAuditEntry(
            Id: job.Id,
            // A job that never transferred is dated by its request (issue #444 §5.4).
            At: job.TransferStartedAt ?? job.QueuedAt ?? job.StartedAt,
            RequestedByUserId: job.RequestedByUserId,
            User: null, // enriched by the API layer from RequestedByUserId
            File: file is null ? null : new FileAnalysisAuditFile(file.Id, file.FileName, nameof(FileType.Statement)),
            Account: account is null ? null : new FileAnalysisAuditAccount(account.Name, account.AccountNumber),
            Provider: job.AnalyzerProvider.ToString(),
            Model: job.AnalyzerModel,
            PromptVersion: job.PromptVersion,
            Pages: null, // page count is not captured at upload time
            SizeBytes: file?.SizeBytes,
            Status: MapJobStatus(job.Status),
            Candidates: job.CandidateTransactions.Count,
            Imported: job.CandidateTransactions.Count(c => c.ReviewStatus == ContextReviewStatus.Accepted),
            LawfulBasis: job.LawfulBasis,
            RequestId: job.Id.ToString(),
            DurationMs: duration,
            Failure: job.FailureMessage,
            ConsentRecorded: job.ConsentRecorded,
            ConsentMethod: job.ConsentMethod,
            ConsentText: job.ConsentText,
            MatchStatus: MapMatchStatus(job.MatchStatus),
            VocabularyCount: job.VocabularyCount,
            AnalyzerBaseUrlHost: job.AnalyzerBaseUrlHost,
            ProcessorInForce: job.ProcessorInForce,
            ProcessorRegionInForce: job.ProcessorRegionInForce,
            // Issue #433: digests only, never the text. The scope is NOT defaulted here: null means the job
            // predates the feature, which is how "none sent" is told apart from "not recorded".
            ExtractionPromptAdditionDigest: PromptAdditionDigest.Of(job.ExtractionPromptAdditionInForce),
            MatchPromptAdditionDigest: PromptAdditionDigest.Of(job.MatchPromptAdditionInForce),
            MatchVocabularyScope: job.MatchVocabularyScope,
            // Issue #434: what the latest match run sent, for the log's "Matched against" fact.
            ContactCount: job.ContactCount,
            AliasCount: job.AliasCount,
            TagCount: job.TagCount,
            TagDescriptionCount: job.TagDescriptionCount,
            VocabularyReduction: job.VocabularyReduction,
            QueuedAt: job.QueuedAt,
            TransferStartedAt: job.TransferStartedAt,
            DocumentSent: FileAnalysisTerminal.DocumentSent(job));
    }

    private static ExistingFileAnalysisCandidateTransaction MapCandidate(
        FileAnalysisCandidateTransaction c, IReadOnlyDictionary<Guid, string> contactNames) => new(
        Id: c.Id,
        TransactionDate: c.TransactionDate,
        BookingDate: c.BookingDate,
        Description: c.Description,
        Merchant: c.Merchant,
        CategoryHint: c.CategoryHint,
        Amount: c.Amount,
        Currency: c.Currency,
        ExternalId: c.ExternalId,
        ReferenceNumber: c.ReferenceNumber,
        LlmConfidence: c.LlmConfidence,
        LlmModel: c.LlmModel,
        ReviewStatus: MapReviewStatus(c.ReviewStatus),
        ReviewedAt: c.ReviewedAt,
        MatchedContactId: c.MatchedContactId,
        MatchedContactName: c.MatchedContactId is { } cpId && contactNames.TryGetValue(cpId, out var name) ? name : null,
        MatchedTagIds: c.MatchedTags.Select(t => t.TransactionTagId).ToList(),
        MerchantMatchConfidence: c.MerchantMatchConfidence,
        CategoryMatchConfidence: c.CategoryMatchConfidence,
        MatchMethod: MapMatchMethod(c.MatchMethod)
    );

    private static DtoMatchStatus MapMatchStatus(ContextMatchStatus s) => s switch
    {
        ContextMatchStatus.Running => DtoMatchStatus.Running,
        ContextMatchStatus.Completed => DtoMatchStatus.Completed,
        ContextMatchStatus.Skipped => DtoMatchStatus.Skipped,
        ContextMatchStatus.Failed => DtoMatchStatus.Failed,
        _ => DtoMatchStatus.NotRun,
    };

    private static DtoMatchMethod MapMatchMethod(ContextMatchMethod m) => m switch
    {
        ContextMatchMethod.Llm => DtoMatchMethod.Llm,
        ContextMatchMethod.Manual => DtoMatchMethod.Manual,
        _ => DtoMatchMethod.None,
    };

    private static DtoJobStatus MapJobStatus(ContextJobStatus s) => s switch
    {
        ContextJobStatus.New => DtoJobStatus.New,
        ContextJobStatus.Queued => DtoJobStatus.Queued,
        ContextJobStatus.Running => DtoJobStatus.Running,
        ContextJobStatus.Completed => DtoJobStatus.Completed,
        ContextJobStatus.Failed => DtoJobStatus.Failed,
        ContextJobStatus.Cancelled => DtoJobStatus.Cancelled,
        _ => DtoJobStatus.New,
    };

    private static DtoReviewStatus MapReviewStatus(ContextReviewStatus s) => s switch
    {
        ContextReviewStatus.Accepted => DtoReviewStatus.Accepted,
        ContextReviewStatus.Rejected => DtoReviewStatus.Rejected,
        _ => DtoReviewStatus.Pending,
    };
}
