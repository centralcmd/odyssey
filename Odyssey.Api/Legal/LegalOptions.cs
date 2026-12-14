namespace Odyssey.Api.Legal;

/// <summary>Constants for the legal-acceptance feature (issue #354 §14).</summary>
/// <remarks>
/// <para>
/// Not a feature toggle — this feature has no kill-switch (docs/architecture/settings.md), and the admin authoring
/// surface is gated by the existing <c>users.manage</c> claim.
/// </para>
/// <para>
/// <strong>Not a bound options class.</strong> The pseudonymization secret lives in the encrypted
/// secret store as <c>SecretSettingKeys.LegalPseudonymizationSecret</c> (issue #445), and no
/// <c>Legal</c> configuration section is bound. What is here is the non-production stand-in, which is
/// not configuration at all: it is a compiled constant the pseudonymizer substitutes outside Production.
/// </para>
/// </remarks>
public static class LegalOptions
{
    /// <summary>Non-production stand-in. Deliberately obvious: it is not a secret and must never be used in Production.</summary>
    public const string DevelopmentPseudonymizationSecret = "odyssey-development-pseudonymization-secret-do-not-use-in-production";
}
