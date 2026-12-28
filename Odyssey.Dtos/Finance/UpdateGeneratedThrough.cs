using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// Moves a contract's <i>generated through</i> date back, so later payments are created again (issue #776). Both of the
/// date's bounds are runtime values, so they are service rules.
/// </summary>
public sealed record UpdateGeneratedThrough
{
    [Required]
    public DateOnly? GeneratedThrough { get; set; }

    /// <summary>The value last read.</summary>
    public Guid? Version { get; set; }
}
