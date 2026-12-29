using Odyssey.Dtos.Finance;

namespace Odyssey.Dtos.Recipes;

/// <summary>
/// A recipe as <c>GET /api/recipes/{id}</c> returns it (issue #525 §5). Author names only, never raw user ids, and
/// <see cref="Photos"/> is <c>null</c> for a caller without <c>photos.read</c> — absent, not hidden.
/// </summary>
public sealed record ExistingRecipe : ITagIconRecord
{
    public required Guid RecipeId { get; set; }

    /// <summary>The concurrency token; echo it on <c>PUT</c>.</summary>
    public required int Version { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public string? Notes { get; set; }

    /// <summary>Plain text; never rendered as markup.</summary>
    public string? Source { get; set; }

    /// <summary>The recipe's stored servings.</summary>
    public required int Servings { get; set; }

    public string? ServingsLabel { get; set; }

    /// <summary><see cref="Servings"/>, or the requested <c>?servings</c> when the response is scaled.</summary>
    public required int DisplayedServings { get; set; }

    public bool Scaled { get; set; }

    public int? PrepMinutes { get; set; }

    public int? CookMinutes { get; set; }

    /// <summary>Prep + cook, a null counting as 0; null when both are null.</summary>
    public int? TotalMinutes { get; set; }

    public List<RecipeIngredientDto> Ingredients { get; set; } = [];

    public List<RecipeStepDto> Steps { get; set; } = [];

    /// <summary>Null without <c>photos.read</c>.</summary>
    public List<RecipePhotoDto>? Photos { get; set; }

    /// <summary>Linked Files-store files, by file name (links are unordered). Null without <c>files.read</c>.</summary>
    public List<RecipeAttachmentDto>? Attachments { get; set; }

    /// <summary>In tag-name order (issue #345).</summary>
    public List<Guid> TagIds { get; set; } = [];

    public string DisplayIcon { get; set; } = TagIcons.Default;

    public string? DisplayColor { get; set; }

    public required DateTime CreatedAt { get; set; }

    public required DateTime UpdatedAt { get; set; }

    /// <summary>The author's display name, or <c>null</c> when the attribution was nulled (author deleted).</summary>
    public string? CreatedByName { get; set; }

    public string? UpdatedByName { get; set; }

    public DateTime? Archived { get; set; }
}

/// <summary>One ingredient line of a recipe read.</summary>
public sealed record RecipeIngredientDto
{
    public required Guid RecipeIngredientId { get; set; }

    public required int Position { get; set; }

    public string? Section { get; set; }

    /// <summary>Scaled when the read was scaled and the unit is scalable.</summary>
    public decimal? Amount { get; set; }

    public required IngredientUnit Unit { get; set; }

    public required string Name { get; set; }

    public bool Optional { get; set; }
}

/// <summary>One step of a recipe read.</summary>
public sealed record RecipeStepDto
{
    public required Guid RecipeStepId { get; set; }

    public required int Position { get; set; }

    public string? Section { get; set; }

    public required string Text { get; set; }
}

/// <summary>A recipe's photo link — only ever returned to a <c>photos.read</c> holder.</summary>
public sealed record RecipePhotoDto
{
    public required Guid RecipePhotoId { get; set; }

    public required Guid PhotoId { get; set; }

    /// <summary>The lowest position is the cover.</summary>
    public required int Position { get; set; }

    public string? Title { get; set; }

    public string? FileName { get; set; }

    /// <summary>
    /// The library photo's own <c>Favourited</c> timestamp (UTC; null = not a favourite), so the shared photo tile can
    /// draw its heart without a per-photo <c>GET /api/photos/{id}</c>.
    /// </summary>
    public DateTime? Favourited { get; set; }

    /// <summary>The library photo's own <c>Archived</c> timestamp (UTC; null = live), for the tile's "Archived" badge.</summary>
    public DateTime? Archived { get; set; }

    public bool ThumbnailsReady { get; set; }
}

/// <summary>
/// A recipe's file link — only ever returned to a <c>files.read</c> holder. The name, type and size are what
/// <c>GET /api/files/{id}</c> already returns under that claim; the bytes stay behind <c>GET /api/files/{id}/content</c>.
/// </summary>
public sealed record RecipeAttachmentDto : IFileDetails
{
    public required Guid RecipeAttachmentId { get; set; }

    public required Guid FileId { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public long SizeBytes { get; set; }

    public required DateTime CreatedAt { get; set; }

    public FileType FileType { get; set; }

    /// <summary>When the document takes effect. Optional.</summary>
    public DateTime? ValidFrom { get; set; }

    /// <summary>When the document expires. Optional.</summary>
    public DateTime? ValidTo { get; set; }

    /// <summary>Date the document was issued/signed. Optional.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>The issuing contact's id alone; its name needs <c>contacts.read</c>. Optional.</summary>
    public Guid? IssuedBy { get; set; }
}

/// <summary>A row of <c>GET /api/recipes</c>: no ingredients or steps, only their counts.</summary>
public sealed record RecipeSummary : ITagIconRecord
{
    public required Guid RecipeId { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public required int Servings { get; set; }

    public string? ServingsLabel { get; set; }

    public int? PrepMinutes { get; set; }

    public int? CookMinutes { get; set; }

    public int? TotalMinutes { get; set; }

    public int IngredientCount { get; set; }

    public int StepCount { get; set; }

    /// <summary>Null without <c>files.read</c>.</summary>
    public int? AttachmentCount { get; set; }

    /// <summary>Null without <c>photos.read</c>.</summary>
    public Guid? CoverPhotoId { get; set; }

    /// <summary>False without <c>photos.read</c>.</summary>
    public bool CoverThumbnailsReady { get; set; }

    public List<Guid> TagIds { get; set; } = [];

    public string DisplayIcon { get; set; } = TagIcons.Default;

    public string? DisplayColor { get; set; }

    public required DateTime UpdatedAt { get; set; }

    public DateTime? Archived { get; set; }
}
