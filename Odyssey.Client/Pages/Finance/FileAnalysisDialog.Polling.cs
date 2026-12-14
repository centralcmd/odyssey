using System.Net;
using MudBlazor;
using Odyssey.Dtos.Application;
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
    // ── Polling (issue #445 §5) ──────────────────────────────────────────────
    // One CancellationTokenSource per poll session, cancelled on close, on a new start and on dispose. The delay
    // goes through the injected TimeProvider, so tests advance a clock instead of sleeping.
    private void StartPolling(Guid jobId)
    {
        StopPolling();
        if (_closed)
        {
            return;
        }

        _jobId = jobId;
        _hiccup = false;
        _unknownStatusPolls = 0;
        _firstObservedOpen = null;
        _takingLong = false;
        _pollCts = new CancellationTokenSource();
        _ = PollLoopAsync(jobId, _pollCts.Token);
    }

    private void StopPolling()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
    }

    private async Task PollLoopAsync(Guid jobId, CancellationToken ct)
    {
        var first = true;
        var transient = 0;
        while (!ct.IsCancellationRequested)
        {
            ApiResult<ExistingFileAnalysisJob> polled;
            try
            {
                polled = await FileAnalysis.GetJobAsync(jobId, ct);
            }
            catch
            {
                polled = default;
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            TimeSpan? next = null;
            await InvokeAsync(async () =>
            {
                if (ct.IsCancellationRequested || _closed || jobId != _jobId)
                {
                    return;
                }

                next = await ApplyPollAsync(polled, first, () => ++transient, () => transient = 0);
                first = false;
                StateHasChanged();
            });

            if (next is not { } delay)
            {
                return;
            }

            try
            {
                await Task.Delay(delay, Time, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Applies one poll; returns the wait before the next one, or <c>null</c> when polling ends.</summary>
    private async Task<TimeSpan?> ApplyPollAsync(
        ApiResult<ExistingFileAnalysisJob> polled, bool first, Func<int> countTransient, Action resetTransient)
    {
        if (polled.IsSuccess && polled.Value is { } job)
        {
            if (job.Id != _jobId)
            {
                return FileAnalysisPollPolicy.Interval(polled.RetryAfterDelta);
            }

            // A job for another file is dropped, never shown (S7).
            if (first && AccountFileId != Guid.Empty && job.AccountFileId != AccountFileId)
            {
                ShowTerminal(FileAnalysisJobCopy.PostRefused);
                return null;
            }

            resetTransient();
            _hiccup = false;
            _session.Job = job;

            switch (job.Status)
            {
                case FileAnalysisJobStatus.New or FileAnalysisJobStatus.Queued or FileAnalysisJobStatus.Running:
                    ObserveOpen(job);
                    return FileAnalysisPollPolicy.Interval(polled.RetryAfterDelta);

                case FileAnalysisJobStatus.Completed:
                    StopPolling();
                    await CompleteAsync(job);
                    return null;

                case FileAnalysisJobStatus.Failed:
                    ShowTerminal(FileAnalysisJobCopy.ForFailed(job.FailureCode), job.DocumentSent, job.ProcessorInForce);
                    return null;

                case FileAnalysisJobStatus.Cancelled:
                    ShowTerminal(FileAnalysisJobCopy.ForCancelled(job.FailureCode), job.DocumentSent, job.ProcessorInForce,
                        FileAnalysisPhase.Cancelled);
                    return null;

                default:
                    // An unknown status is non-terminal for at most three polls (S7).
                    if (++_unknownStatusPolls >= FileAnalysisPollPolicy.UnknownStatusPolls)
                    {
                        ShowTerminal(FileAnalysisJobCopy.ForFailed(null), job.DocumentSent, job.ProcessorInForce);
                        return null;
                    }

                    return FileAnalysisPollPolicy.Interval(polled.RetryAfterDelta);
            }
        }

        switch (polled.Status)
        {
            case HttpStatusCode.NotFound:
                StopPolling();
                _session.SetPhase(FileAnalysisPhase.NoLongerAvailable);
                return null;
            case HttpStatusCode.Forbidden:
                ShowTerminal(FileAnalysisJobCopy.PollForbidden);
                return null;
            case HttpStatusCode.Unauthorized:
                // The app's UnauthorizedHandler already sends the user to sign in.
                StopPolling();
                return null;
            case HttpStatusCode.TooManyRequests:
                // Waits as told, and is not a transient failure (R2-F N7).
                return FileAnalysisPollPolicy.Interval(polled.RetryAfterDelta ?? polled.RetryAfter);
            case default(HttpStatusCode):
            case >= HttpStatusCode.InternalServerError:
                // A network error or any 5xx — a 503 included — is transient: keep polling, back off.
                var failures = countTransient();
                if (failures >= FileAnalysisPollPolicy.HiccupAfter)
                {
                    _hiccup = true;
                }

                return FileAnalysisPollPolicy.Backoff(failures);
            default:
                ShowTerminal(FileAnalysisJobCopy.PostRefused);
                return null;
        }
    }

    private void ObserveOpen(ExistingFileAnalysisJob job)
    {
        // The attach note gives way once the job moves on from the status it was attached at.
        if (_jobStatus is { } previous && previous != job.Status)
        {
            _attachNote = false;
        }

        _jobStatus = job.Status == FileAnalysisJobStatus.New ? FileAnalysisJobStatus.Queued : job.Status;
        _transferStarted = job.TransferStartedAt is not null;

        // "Taking longer" counts from when THIS dialog first saw the job open, on the client clock (R2-F N4).
        var now = Time.GetUtcNow();
        _firstObservedOpen ??= now;
        if (!_takingLong && now - _firstObservedOpen.Value >= FileAnalysisPollPolicy.TakingLongerAfter)
        {
            _takingLong = true;
        }

        if (Phase != FileAnalysisPhase.Analyzing)
        {
            _session.SetPhase(FileAnalysisPhase.Analyzing);
        }
    }
}
