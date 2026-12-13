using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Odyssey.Context;

/// <summary>
/// A photo tag (mirrors JournalTag / TransactionTags). <see cref="Name"/> carries a <b>unique</b> index;
/// its case-insensitivity relies on the column's <b>default</b> collation (MariaDB's <c>utf8mb4_*_ci</c>),
/// not an explicitly-set one, so keyword-driven find-or-create (§10.6) cannot create case-variant
/// duplicates. The service-layer name check plus the duplicate-key (1062) re-fetch are the belt-and-braces
/// if that collation assumption ever changes. Uniqueness is global across active and archived tags.
/// </summary>
[Index(nameof(Name), IsUnique = true)]
[Index(nameof(Archived))]
public class PhotoTag : IModuleTag
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid PhotoTagId { get; set; }

    [StringLength(64)]
    [Required]
    public required string Name { get; set; }

    [StringLength(256)]
    public string? Description { get; set; }

    public DateTime? Archived { get; set; }

    /// <summary>
    /// A <c>TagIcons</c> catalogue key, or <c>NULL</c> for the default icon (issue #345, after #279). Never
    /// markup or a URL, and never the default key itself. A key the catalogue no longer has is projected
    /// as <c>null</c> on read, so removing one needs no data migration.
    /// </summary>
    [StringLength(64)]
    public string? Icon { get; set; }

    /// <summary>
    /// An optional <c>#RRGGBB</c> colour stored upper-case, or <c>NULL</c> for none (issue #392). Any valid
    /// hex is allowed. Every read path projects it through <c>HexColor.Normalize</c>, so a hand-edited value
    /// reads as <c>null</c> and never reaches a client style.
    /// </summary>
    [StringLength(7)]
    public string? Color { get; set; }

    public ICollection<PhotoTagLink> PhotoTags { get; set; } = new List<PhotoTagLink>();
}
