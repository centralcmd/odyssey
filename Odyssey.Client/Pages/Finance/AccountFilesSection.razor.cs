using Microsoft.AspNetCore.Components;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Models;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

public partial class AccountFilesSection
{
    [Parameter] public Guid AccountId { get; set; }

    /// <summary>
    /// The disclosure shell. False renders the section bare — no OdsCollapsible, no header — for a host
    /// that introduces it with its own OdsSectionDivider (an OdsRecordCard body).
    /// </summary>
    [Parameter] public bool Chrome { get; set; } = true;
    [Parameter] public bool CanAnalyze { get; set; }
    [Parameter] public string? AccountName { get; set; }

    private bool _isOpen = false;

    protected override Task<ApiResult<List<ExistingAccountFile>>> ListFilesAsync() =>
        Accounts.ListFilesAsync(AccountId);

    protected override Task<ApiResult> DetachFileAsync(Guid fileId) =>
        Accounts.DetachFileAsync(AccountId, fileId);
    protected override string EntityNoun => "account";
    protected override ExistingFileMetadata MetadataOf(ExistingAccountFile file) => file.FileMetadata;

    protected override void ShowPreview(ExistingAccountFile file, string blobUrl, string contentType)
    {
        _preview = new PreviewState(blobUrl, contentType, file.FileMetadata.FileName,
            file.FileMetadata.SizeBytes, file.FileMetadata.UploadedAtUtc, file.FileMetadata.FileType, AccountName);
        _previewKey = Guid.NewGuid();
        _previewOpen = true;
    }

    private void ToggleOpen() => _isOpen = !_isOpen;

    // The flat Files page is not yet account-scoped; until it is, "View all" lands on the
    // global list. See FilesPage.razor for the scoping follow-up.
    private void ViewAllFiles() => Navigation.NavigateTo("/files");

    private PreviewState? _preview;
    private Guid _previewKey;
    private bool _previewOpen;

    private ExistingAccountFile? _analysisFile;
    private Guid _analysisKey;
    private bool _analysisOpen;
    private FileAnalysisDialog.StartMode _analysisStart = FileAnalysisDialog.StartMode.Consent;
    private ResumableAnalysisSummary? _resumeSummary;
    private Guid? _analysisJobId;
    private FileAnalysisDocumentSent? _analysisPriorSent;
    private bool _analysisAlreadyRunning;

    // The rows' stable menu-trigger ids (issue #445 §6.8): one prefix per section, so focus returns to the row's
    // trigger after the map refresh re-renders the table.
    private string MenuIdPrefix => $"acct-files-{AccountId:N}";

    // The account-scoped resumable map, keyed by file id — the single read that drives the
    // "Review pending" chip, the Resume review menu action, and the dialog's initial phase.
    private Dictionary<Guid, ResumableAnalysisSummary> _resumableByFile = new();

    private sealed record PreviewState(
        string BlobUrl, string ContentType, string FileName, long SizeBytes,
        DateTime UploadedAtUtc, Odyssey.Dtos.FileType FileType, string? AccountName);

    private Task CopyFileId(ExistingAccountFile af) =>
        Clipboard.CopyAsync(af.FileMetadata.Id.ToString(), OdsCopied.Id("File"));

    // Opens the inline analysis modal in a host-resolved initial phase. The host already holds the
    // resumable map, so it decides: Resume review → straight to loading the saved review; Analyze with
    // a resumable job present → the resume-vs-reanalyze fork (no silent duplicate); Analyze with none →
    // the consent gate. The consent gate + analyze/import requests run inside the dialog.
    private void OpenAnalysis(
        ExistingAccountFile af, FileAnalysisDialog.StartMode start, ResumableAnalysisSummary? summary,
        Guid? jobId = null, bool alreadyRunning = false)
    {
        _analysisFile = af;
        _analysisStart = start;
        _resumeSummary = summary;
        _analysisJobId = jobId;
        _analysisPriorSent = RowStateFor(af).PriorDocumentSent;
        _analysisAlreadyRunning = alreadyRunning;
        _analysisKey = Guid.NewGuid();
        _analysisOpen = true;
    }

    // A review finished (imported) — re-read the resumable map so the file's "Review pending" hint
    // clears (no stale indicator) while the dialog's done screen is still showing.
    private async Task HandleAnalysisResolvedAsync()
    {
        await LoadResumableMapAsync();
        StateHasChanged();
    }

    // Re-read the map whenever the dialog closes, for any outcome — an import, a re-analyze, or a
    // resume that found the job already gone (NoLongerAvailable). This catches the cases OnResolved
    // doesn't, so the chip/menu never go stale after the dialog closes.
    private async Task OnAnalysisOpenChanged(bool open)
    {
        _analysisOpen = open;
        if (!open)
        {
            await LoadResumableMapAsync();
        }
    }

    // One account-scoped read for the whole Files section. Fail-closed: any error leaves the map empty,
    // so the section simply shows no Resume affordances (Analyze still works).
    private async Task LoadResumableMapAsync()
    {
        if (!CanAnalyze)
        {
            _resumableByFile = new();
            return;
        }

        // Silent by design: the file-analysis flag being off answers 503, which is not an error here.
        var list = (await Accounts.GetResumableAnalysisJobsAsync(AccountId)).ValueOr([]);
        _resumableByFile = list
            .GroupBy(s => s.FileId)
            .ToDictionary(g => g.Key, g => g.First());
    }

    // ── OdsFilesTable adapters ──
    // A row maps back to its file by id for the action menu.
    private IEnumerable<OdsFilesRow> FileRows =>
        items.Select(f => f.FileMetadata.ToFilesRow(AnalysisBadges(f.FileMetadata.FileName, RowStateFor(f))));

    private FileAnalysisRowState RowStateFor(ExistingAccountFile file) =>
        FileAnalysisRowState.For(_resumableByFile.GetValueOrDefault(file.FileMetadata.Id));

    // The row's analysis chips (issue #445 §3), from the one matrix: meaning carried as text, each with a full
    // accessible name that includes the file name.
    private static IReadOnlyList<OdsFilesRowStatusBadge> AnalysisBadges(string fileName, FileAnalysisRowState state)
    {
        var badges = new List<OdsFilesRowStatusBadge>();
        if (state.OpenJobId is not null)
        {
            badges.Add(new OdsFilesRowStatusBadge
            {
                Text = "Analyzing",
                Tone = OdsChipTone.Info,
                AriaLabel = $"Analysis of {fileName} is running",
            });
        }

        if (state.PendingReview is { } review)
        {
            badges.Add(new OdsFilesRowStatusBadge
            {
                Text = $"Review pending · {review.PendingCount}",
                AriaLabel = $"Resume analysis review for {fileName} — {review.PendingCount} candidate{(review.PendingCount == 1 ? "" : "s")} pending",
            });
        }

        if (state.Failure is { } failure)
        {
            badges.Add(failure.Stopped
                ? new OdsFilesRowStatusBadge
                {
                    Text = "Analysis stopped",
                    Tone = OdsChipTone.Default,
                    AriaLabel = $"The last analysis of {fileName} was stopped",
                }
                : new OdsFilesRowStatusBadge
                {
                    Text = "Analysis failed",
                    Tone = OdsChipTone.Error,
                    AriaLabel = $"The last analysis of {fileName} failed",
                });
        }

        return badges;
    }

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
        if (!Interactivity.IsInteractive)
        {
            return;
        }

        await LoadResumableMapAsync();
        await LoadAnalysisAvailabilityAsync();
    }

    /// <summary>
    /// Whether AI document analysis is switched on instance-wide (issue #439).
    ///
    /// <para>
    /// Fetched so the Analyze affordance can be <em>withheld</em> rather than letting a user pick a
    /// document, read the consent gate, affirm it and only then receive a <c>503</c>.
    /// That was always a poor sequence for a consent interaction and became reachable at runtime once
    /// the switch became admin-editable.
    /// </para>
    ///
    /// <para>
    /// Starts <see langword="false"/> and stays false when the fetch fails, matching the gate's own
    /// posture: an unresolved disclosure means the affordance is not offered. It is never a default of
    /// true.
    /// </para>
    /// </summary>
    private bool _analysisEnabled;

    private async Task LoadAnalysisAvailabilityAsync()
    {
        if (!CanAnalyze)
        {
            return;
        }

        // Stale-while-revalidate, and invalidated by a settings save in this browser — so an admin who
        // toggles the switch sees the menu change without a reload.
        var disclosure = await Disclosures.GetAsync();
        _analysisEnabled = Disclosures.IsResolved && disclosure.Enabled;
    }

    private ExistingAccountFile FileById(string id) =>
        items.First(f => f.FileMetadata.Id.ToString() == id);

    // Edit / Delete are owned by the shared table (the Edit-file dialog · OnDelete);
    // the host supplies only the file-specific items.
    private IReadOnlyList<OdsMenuItem> BuildMenu(ExistingAccountFile file)
    {
        var menu = new List<OdsMenuItem>();

        if (CanDownload && IsPreviewable(file.FileMetadata.ContentType))
        {
            menu.Add(new OdsMenuItem { Icon = "visibility", Label = "Preview", OnClick = EventCallback.Factory.Create(this, () => PreviewFileAsync(file)) });
        }

        if (CanDownload)
        {
            menu.Add(new OdsMenuItem { Icon = "download", Label = "Download", OnClick = EventCallback.Factory.Create(this, () => DownloadFileAsync(file)) });
        }

        if (CanAnalyze)
        {
            // One matrix decides the chip, these items and the dialog's start mode (issue #445 §3). Job reads are not
            // gated by the analysis switch, so View progress, View result and Resume review open while it is off.
            var state = RowStateFor(file);
            var resumable = state.PendingReview;

            if (state.OpenJobId is { } openId)
            {
                menu.Add(new OdsMenuItem { Icon = "hourglass_top", Label = "View progress", OnClick = EventCallback.Factory.Create(this, () => OpenAnalysis(file, FileAnalysisDialog.StartMode.Progress, null, openId)) });
            }

            // Resume review — only when this file has an open, resumable job.
            if (resumable is not null)
            {
                menu.Add(new OdsMenuItem { Icon = "history", Label = "Resume review", OnClick = EventCallback.Factory.Create(this, () => OpenAnalysis(file, FileAnalysisDialog.StartMode.Resume, resumable)) });
            }

            if (state.Failure is { } failure)
            {
                menu.Add(new OdsMenuItem
                {
                    Icon = "report",
                    Label = state.FailureIsLastAttempt ? "View last attempt" : "View result",
                    OnClick = EventCallback.Factory.Create(this, () => OpenAnalysis(file, FileAnalysisDialog.StartMode.Result, null, failure.JobId)),
                });
            }

            // Analyze distinguishes resume-vs-reanalyze instead of silently creating a duplicate: a
            // resumable job present → the confirm fork; an open job → its progress (nothing new is sent while one
            // is open); otherwise the normal consent gate.
            //
            // With analysis switched off instance-wide the item is NOT RENDERED (issue #439, design
            // system · components/Menu): an action that cannot be taken is absent from the menu
            // rather than dimmed with an explanation, so a consent gate is never opened for a
            // transfer that cannot happen. Where an operator needs to know that analysis is off,
            // the settings surface says so — a menu row is not the place for it. The View/Resume items
            // above stay: they only read a job (issue #444 ungated job reads), and in a resumed review
            // Match names and Import get the dialog's own disabled handling.
            //
            // It is the one item that depends on the document type: anyone with files.update may retype a statement, and
            // the reads above still have to reach the analysis that already ran.
            if (file.FileMetadata.FileType == Odyssey.Dtos.FileType.Statement)
            {
                menu.Add(new OdsMenuItem
                {
                    Icon = "auto_fix_high",
                    Label = "Analyze",
                    Disabled = !_analysisEnabled,
                    OnClick = EventCallback.Factory.Create(this, () =>
                    {
                        if (state.OpenJobId is { } running)
                        {
                            OpenAnalysis(file, FileAnalysisDialog.StartMode.Progress, null, running, alreadyRunning: true);
                        }
                        else
                        {
                            OpenAnalysis(file, resumable is not null ? FileAnalysisDialog.StartMode.ReanalyzeConfirm : FileAnalysisDialog.StartMode.Consent, resumable);
                        }
                    }),
                });
            }
        }

        menu.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => CopyFileId(file))));

        return menu;
    }

    private EventCallback<OdsFilesRow> DeleteAction =>
        CanDelete ? EventCallback.Factory.Create<OdsFilesRow>(this, row => ConfirmDeleteAsync(FileById(row.Id))) : default;
}
