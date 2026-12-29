using Odyssey.Dtos.Finance;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Recipes;

namespace Odyssey.Client.Pages.Library;

/// <summary>A check-off toggled on an ingredient or step line, by its position in the read.</summary>
public sealed record RecipeCheck(int Index, bool Checked);

public partial class RecipeBody
{
    /// <summary>What a nulled attribution reads (the author was deleted).</summary>
    internal const string RemovedUser = "A removed user";

    /// <summary>The card's read — scaled when the cook asked for other servings.</summary>
    [Inject] private IFileDetailsEditor Editor { get; set; } = default!;

    [Parameter, EditorRequired] public ExistingRecipe Recipe { get; set; } = default!;

    [Parameter, EditorRequired] public RecipeCookState Cook { get; set; } = default!;

    /// <summary>A unique prefix for this card's element ids.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = "rc";

    [Parameter] public bool CanPhotos { get; set; }

    [Parameter] public bool CanFiles { get; set; }

    [Parameter] public bool CanUpdate { get; set; }

    [Parameter] public PhotoImageAccess PhotoAccess { get; set; } = new(false);

    [Parameter] public EventCallback<RecipeCheck> OnToggleIngredient { get; set; }

    [Parameter] public EventCallback<RecipeCheck> OnToggleStep { get; set; }

    [Parameter] public EventCallback OnRetryScale { get; set; }

    [Parameter] public EventCallback<RecipePhotoChange> OnPhotoChange { get; set; }

    [Parameter] public EventCallback<RecipeAttachmentDto> OnDetachFile { get; set; }

    [Parameter] public EventCallback<RecipeAttachmentDto> OnDownloadFile { get; set; }

    /// <summary>Preview — the shared file viewer (FilePreviewDialog), as every other files table opens it.</summary>
    [Parameter] public EventCallback<RecipeAttachmentDto> OnPreviewFile { get; set; }

    /// <summary>The photo viewer changed a library photo (archive, delete, edit): re-read the recipe.</summary>
    [Parameter] public EventCallback OnPhotosChanged { get; set; }

    /// <summary>Raised when an edited file turned out to be gone, so the host reads the recipe again.</summary>
    [Parameter] public EventCallback OnFilesGone { get; set; }

    [Parameter] public EventCallback<RecipeAttachmentDto> OnCopyFileId { get; set; }

    /// <summary>The sr-only lead of a step's label: "Step 3 of 6: ".</summary>
    internal static string StepPrefix(int index, int count) => $"Step {index + 1} of {count}: ";

    private bool HasLabel => !string.IsNullOrWhiteSpace(Recipe.ServingsLabel);

    private static readonly OdsTableSort NameSort = new("name", OdsSortDirection.Asc);

    private static RenderFragment Text(string text) => builder => builder.AddContent(0, text);

    private static IReadOnlyList<OdsFilesRow> FileRows(IReadOnlyList<RecipeAttachmentDto> files) =>
    [
        .. files.OrderBy(f => f.FileName, StringComparer.CurrentCultureIgnoreCase).Select(f => new OdsFilesRow
        {
            Id = f.FileId.ToString(),
            Name = f.FileName,
            FileType = f.FileType,
            ContentType = f.ContentType,
            SizeBytes = f.SizeBytes,
            UploadedAtUtc = f.CreatedAt,
            ValidFrom = f.ValidFrom,
            ValidTo = f.ValidTo,
            IssuedAt = f.IssuedAt,
            IssuedBy = f.IssuedBy,
        }),
    ];

    private void ApplyFileUpdate(FileMetadataResponse updated)
    {
        if (Recipe.Attachments?.FirstOrDefault(f => f.FileId == updated.Id) is { } file)
        {
            file.FileName = updated.FileName;
            file.CopyDetailsFrom(updated);
        }
    }

    private IReadOnlyList<OdsMenuItem> FileActions(IReadOnlyList<RecipeAttachmentDto> files, OdsFilesRow row)
    {
        var file = files.First(f => f.FileId.ToString() == row.Id);
        return
        [
            new OdsMenuItem
            {
                Icon = "visibility",
                Label = "Preview",
                AriaLabel = $"Preview {file.FileName}",
                OnClick = EventCallback.Factory.Create(this, () => OnPreviewFile.InvokeAsync(file)),
            },
            new OdsMenuItem
            {
                Icon = "download",
                Label = "Download",
                AriaLabel = $"Download {file.FileName}",
                OnClick = EventCallback.Factory.Create(this, () => OnDownloadFile.InvokeAsync(file)),
            },
            OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => OnCopyFileId.InvokeAsync(file)), $"Copy ID of {file.FileName}"),
        ];
    }

    private EventCallback<OdsFilesRow> DetachAction(IReadOnlyList<RecipeAttachmentDto> files) => CanUpdate
        ? EventCallback.Factory.Create<OdsFilesRow>(this, row =>
            files.FirstOrDefault(f => f.FileId.ToString() == row.Id) is { } file ? OnDetachFile.InvokeAsync(file) : Task.CompletedTask)
        : default;
}
