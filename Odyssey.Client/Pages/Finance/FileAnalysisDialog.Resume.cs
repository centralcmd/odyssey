using System.Net;
using MudBlazor;
using Odyssey.Client.Services;
using Odyssey.Client.Authorization;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Models;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Finance;

public partial class FileAnalysisDialog
{
    // The match step (issue #266): POST the match endpoint, which sends the contact + tag NAMES,
    // persists the resolved ids, and returns the updated job. The client then rebuilds the Review rows
    // from the persisted match data (single source of truth) and opens Review. A match failure/over-cap
    // is conveyed via matchStatus (200, not an error) so Review still opens with raw candidates.
    private async Task RunMatchAsync(bool preserveManual = false)
    {
        if (_closed)
        {
            return;
        }

        _session.SetPhase(FileAnalysisPhase.Matching);
        StateHasChanged();

        _session.MatchProblem = FileAnalysisMatchProblem.None;
        _session.MatchRetryAfter = null;

        try
        {
            var matched = await FileAnalysis.MatchAsync(_jobId);
            if (!matched.IsSuccess && matched.Problem.IsFileAnalysisDestinationChanged())
            {
                // Only this code: any other 409 keeps the generic failure handling below.
                _session.MatchProblem = FileAnalysisMatchProblem.DestinationChanged;
                _session.MatchStatus = FileAnalysisMatchStatus.Failed;
            }
            else if (!matched.IsSuccess && matched.Status == HttpStatusCode.TooManyRequests)
            {
                _session.MatchProblem = FileAnalysisMatchProblem.RateLimited;
                _session.MatchRetryAfter = matched.RetryAfter;
                _session.MatchStatus = FileAnalysisMatchStatus.Failed;
            }
            else if (!matched.IsSuccess && matched.Status == HttpStatusCode.ServiceUnavailable
                     && matched.Problem.IsFileAnalysisFeatureDisabled())
            {
                // Analysis was switched off while this review was open (R2-F N2): the disabled state, but the
                // document WAS sent, so the "Nothing was sent" body would be false here.
                _disabledAfterSend = true;
                _session.SetPhase(FileAnalysisPhase.Disabled);
                return;
            }
            else if (matched.IsSuccess)
            {
                _session.Job = matched.Value ?? _session.Job;
                // The server conveys match success/failure/skip via matchStatus (200, never an error).
                _session.MatchStatus = _session.Job?.MatchStatus ?? FileAnalysisMatchStatus.Failed;
            }
            else
            {
                // A precondition/transport failure shouldn't lose the extracted candidates — fall back to
                // the manual-link Review with a degraded notice.
                _session.MatchStatus = FileAnalysisMatchStatus.Failed;
            }
        }
        catch
        {
            _session.MatchStatus = FileAnalysisMatchStatus.Failed;
        }

        if (preserveManual)
        {
            _session.ApplyMatchesPreservingManual();
        }
        else
        {
            _session.SeedRows();
        }

        _session.SetPhase(_session.Rows.Count == 0 ? FileAnalysisPhase.Empty : FileAnalysisPhase.Review);
    }

    // Re-match: re-run the match step only (no re-extract, no second consent), refreshing the
    // None/Llm suggestions while preserving any row the reviewer already curated. For an attached review this
    // is "Match names", which states what it sends first and only then calls match.
    private Task ReMatchAsync() => RunMatchAsync(preserveManual: true);

    /// <summary>
    /// "Start new analysis" after a <c>409 file_analysis_destination_changed</c> (issue #434): the open
    /// analysis was consented under different provider settings, so the way on is a fresh consent. The
    /// disclosure is re-fetched, the affirmation resets, and focus lands on the consent step.
    /// </summary>
    private Task StartNewAnalysisAsync() => ReturnToConsentAsync();

    /// <summary>
    /// Try again, Review and analyze, Re-analyze and Analyze again all go back through consent (issue #445 §3,
    /// S9): the box unticked, the disclosure re-read, and the second-transfer alert when the latest job may
    /// already have sent the document — a new job, never a silent re-send.
    /// </summary>
    private async Task ReturnToConsentAsync()
    {
        if (_session.Job is { } latest && FileAnalysisJobCopy.MayHaveBeenSent(latest.DocumentSent))
        {
            _priorSent = latest.DocumentSent;
        }
        else if (_terminal is { ShowSent: true } && FileAnalysisJobCopy.MayHaveBeenSent(_terminalSent))
        {
            _priorSent = _terminalSent;
        }

        StopPolling();
        Disclosures.Invalidate();
        _disclosure = await Disclosures.GetAsync();
        _consentChecked = false;
        _analyzeRateLimited = false;
        _analyzeRetryAfter = null;
        _session.MatchProblem = FileAnalysisMatchProblem.None;
        _session.MatchRetryAfter = null;
        _session.MatchStatus = FileAnalysisMatchStatus.NotRun;
        _session.Rows.Clear();
        _session.Job = null;
        _jobId = Guid.Empty;
        _jobStatus = null;
        _attached = false;
        _attachNote = false;
        _terminal = null;
        _tooLarge = false;
        _session.SetPhase(FileAnalysisPhase.Consent);
        StateHasChanged();
    }

    private Task ReanalyzeAsync() => ReturnToConsentAsync();

    // ── Resume flow ───────────────────────────────────────────────────────────
    // Reopen a persisted, still-resumable review without re-sending the document. Loads the saved job
    // via the existing get-by-id (reference data is already loaded), re-validates it's resumable, and
    // seeds the same Review rows as a fresh analysis. A vanished/no-longer-resumable job (deleted, or
    // imported from another tab) lands on NoLongerAvailable with curated text — never a raw error.
    private async Task ContinueResumeAsync()
    {
        var jobId = ResumeSummary?.AnalysisJobId ?? Guid.Empty;
        if (jobId == Guid.Empty)
        {
            _session.SetPhase(FileAnalysisPhase.NoLongerAvailable);
            return;
        }

        // Already in ResumeLoading when entered from OnInitializedAsync (set synchronously to avoid a
        // consent flash); only the reanalyze-fork path needs the transition + repaint here.
        if (Phase != FileAnalysisPhase.ResumeLoading)
        {
            _session.SetPhase(FileAnalysisPhase.ResumeLoading);
            StateHasChanged();
        }

        try
        {
            var loaded = await FileAnalysis.GetJobAsync(jobId);
            if (!loaded.IsSuccess)
            {
                _session.SetPhase(FileAnalysisPhase.NoLongerAvailable);
                return;
            }

            _session.Job = loaded.Value;

            // Re-validate on load — the job must still be resumable (completed, with pending candidates).
            var resumable = _session.Job is { Status: FileAnalysisJobStatus.Completed }
                && _session.Job.Candidates.Any(c => c.ReviewStatus == CandidateTransactionReviewStatus.Pending);
            if (!resumable)
            {
                _session.SetPhase(FileAnalysisPhase.NoLongerAvailable);
                return;
            }

            _jobId = jobId;
            _attached = true;
            _session.MatchStatus = _session.Job!.MatchStatus;
            _session.SeedRows();
            _session.SetPhase(_session.Rows.Count == 0 ? FileAnalysisPhase.NoLongerAvailable : FileAnalysisPhase.Review);
        }
        catch
        {
            _session.SetPhase(FileAnalysisPhase.NoLongerAvailable);
        }
    }

    // Reanalyze-confirm fork: "Resume review" continues the saved review; "Analyze again" / "Analyze"
    // drop to the consent gate (a new transfer), resetting the affirmed checkbox.
    private Task ResumeFromConfirmAsync() => ContinueResumeAsync();

    private Task AnalyzeAgain() => ReturnToConsentAsync();
}
