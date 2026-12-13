using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Odyssey.Context;

[Index(nameof(Name), IsUnique = true)]
[Index(nameof(Archived))]
public class JournalTaskTag : IModuleTag
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid JournalTaskTagId { get; set; }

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

    public ICollection<JournalTaskTagLink> ItemTags { get; set; } = new List<JournalTaskTagLink>();
}
