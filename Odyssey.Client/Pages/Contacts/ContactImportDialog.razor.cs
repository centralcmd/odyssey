using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Contacts;

public partial class ContactImportDialog
{
    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>Fires after an import that created or updated any rows, so the page reloads its list.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private IReadOnlyList<OdsUploadFile> _files = [];
    private string? _fileError;
    private string? _rejected;
    private bool _isImporting;

    private VCardImportResult? _result;

    // The result's skip reasons, mapped once when the result arrives rather than on every render.
    private IReadOnlyList<ImportResultSummary.Group> _skipGroups = [];
    private string? _fileName;
    private string? _announce;
    private bool _focusResultPending;

    private readonly HashSet<string> _openReasons = new(StringComparer.Ordinal);

    // Effective limit (issue #343 §3/§11) — read from the live IImportLimitsCache, which itself
    // falls back to the shipped default when the load fails, so the dialog still opens and accepts
    // a file at that limit rather than erroring out (fe C4 — the fallback lives in the cache, not
    // here; see Odyssey.Client.Services.ImportLimitsCache.Fallback).
    private int _maxImportMb = Odyssey.Client.Services.ImportLimitsCache.Fallback.ContactVCardMaxImportMegabytes;
    private long _maxImportBytes = Odyssey.Client.Services.ImportLimitsCache.Fallback.ContactVCardMaxImportMegabytes * 1024L * 1024;

    private int SkippedTotal => _result?.Skipped.Sum(g => g.Count) ?? 0;

    protected override async Task OnParametersSetAsync()
    {
        if (!Open)
        {
            return;
        }

        var limits = await ImportLimits.GetAsync();
        _maxImportMb = limits.ContactVCardMaxImportMegabytes;
        _maxImportBytes = _maxImportMb * 1024L * 1024;
    }

    private void OnFilesChanged(IReadOnlyList<OdsUploadFile> files)
    {
        _files = files;
        _fileError = null;
        _rejected = null;
    }

    private async Task SubmitAsync()
    {
        if (_isImporting)
        {
            return;
        }

        _fileError = null;
        _rejected = null;

        var file = _files.FirstOrDefault()?.Source;
        if (file is null)
        {
            _fileError = "Choose a .vcf file to import.";
            return;
        }

        if (!file.Name.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase))
        {
            _fileError = "That isn't a .vcf file. vCard files use the .vcf extension.";
            return;
        }

        if (file.Size > _maxImportBytes)
        {
            _fileError = $"That file is larger than the {_maxImportMb} MB limit.";
            return;
        }

        _isImporting = true;
        try
        {
            // Same effective value used for the pre-check above and for OpenReadStream — otherwise
            // a dialog opened against a raised limit but still handed the old constant here would
            // throw IOException mid-submit on a large-but-now-valid file (issue #343 fe C2).
            var outcome = await VCardApi.ImportAsync(file.ToApiUpload(_maxImportBytes));
            if (!outcome.IsSuccess)
            {
                _rejected = outcome.Error ?? "The file could not be imported.";
                return;
            }

            var result = outcome.Value!;
            _fileName = file.Name;
            _result = result;
            _skipGroups = [.. result.Skipped.Select(g => new ImportResultSummary.Group(g.Reason, g.Count, g.SampleNames))];

            if (result.CreatedCount > 0 || result.UpdatedCount > 0)
            {
                await OnChanged.InvokeAsync();
            }

            _announce = $"{result.CreatedCount} created, {result.UpdatedCount} updated, {SkippedTotal} skipped.";
            _focusResultPending = true;
        }
        finally
        {
            _isImporting = false;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Move focus to the result heading once the summary renders. Goes through JS by
        // element id rather than an ElementReference: the heading lives inside OdsModal's
        // MudDialog content, which MudBlazor teleports into MudDialogProvider on its own
        // render pass, so a captured ElementReference can still be unconfigured here.
        if (_focusResultPending)
        {
            _focusResultPending = false;
            try
            {
                await Js.InvokeVoidAsync("odsFocusById", "cp-imp-result-heading");
            }
            catch
            {
                // The element is not present (e.g. the dialog is closing): non-fatal.
            }
        }
    }

    private void ToggleReason(string reason)
    {
        if (!_openReasons.Remove(reason))
        {
            _openReasons.Add(reason);
        }
    }

    private void Reset()
    {
        _result = null;
        _skipGroups = [];
        _files = [];
        _fileError = null;
        _rejected = null;
        _announce = null;
        _fileName = null;
        _openReasons.Clear();
    }

    private Task CloseAsync()
    {
        // Reset so a subsequent open starts clean; the page owns Open.
        Reset();
        return OpenChanged.InvokeAsync(false);
    }
}
