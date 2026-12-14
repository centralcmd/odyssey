using Microsoft.CodeAnalysis;

namespace Odyssey.Analyzers;

/// <summary>The rules, one id each. Errors: the build is kept at zero warnings, and these are rules, not advice.</summary>
internal static class Diagnostics
{
    private const string Category = "Odyssey";

    public static readonly DiagnosticDescriptor FinanceDependsOnJournal = new(
        "ODY0001",
        "Finance must not depend on Journal",
        "Finance code names '{0}' from Odyssey.Core.Journal; Journal depends on Finance, never the reverse",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Journal imports Odyssey.Core.Finance explicitly so the direction stays visible. A Finance need that Journal can serve is an interface in Finance with the implementation in Journal (IContactLookup).");

    public static readonly DiagnosticDescriptor HandRolledApiErrorToast = new(
        "ODY0002",
        "An API error toast goes through ApiInteropExtensions",
        "This toast interpolates an ApiResult's Error by hand; use OrToast, Toast or ValueOrToast",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The helpers give every surface one wording and the requireInteraction handling a failed write needs (WCAG 2.2.1, issue #517).");

    public static readonly DiagnosticDescriptor PositionalDtoRecord = new(
        "ODY0003",
        "DTOs are not positional records",
        "'{0}' is a positional record; a DTO declares {{ get; set; }} properties with the entity's annotations",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Blazor form binding needs settable properties, and the data annotations that enforce the entity's limits sit on properties. The older positional records predate the rule and are suppressed where they stand.");
}
