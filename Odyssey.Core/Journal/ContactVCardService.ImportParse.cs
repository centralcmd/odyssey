using Odyssey.Dtos;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Locations;
using Odyssey.Core.Journal.Interop;
using Odyssey.Core.Locations;

namespace Odyssey.Core.Journal;

public partial class ContactVCardService
{
    /// <summary>The grouped label property carrying an alias's free-text label (issue #48 §9).</summary>
    private const string AliasLabelProperty = "X-ODYSSEY-ALIAS-LABEL";

    /// <summary>
    /// Adds the card's aliases to the contact, never removing one.
    ///
    /// <para>
    /// An incoming value that already exists is left <b>alone, its stored label included</b>. The cap
    /// counts the contact's total, and the excess is a counted reason group rather than a skip — the
    /// contact still imports (§11).
    /// </para>
    /// </summary>
    private async Task MergeAliasesAsync(
        Guid contactId, Dictionary<string, List<VCardProperty>> props, string sampleName,
        ImportSkipCollector skipped, CancellationToken cancellationToken)
    {
        var candidates = ParseAliases(props);
        if (candidates.Count == 0)
        {
            return;
        }

        var existing = await contactService.GetAliases(contactId, cancellationToken) ?? [];
        var kept = existing.Select(a => a.Value).ToList();
        var dropped = 0;

        foreach (var candidate in candidates)
        {
            if (kept.Any(value => AliasValueEquals(value, candidate.Value)))
            {
                continue; // already present — its stored label wins
            }

            if (kept.Count >= ContactAliasRules.MaxPerContact)
            {
                dropped++;
                continue;
            }

            try
            {
                await contactService.CreateAlias(contactId, candidate, cancellationToken);
                kept.Add(candidate.Value);
            }
            catch (DomainException ex) when (ex is DomainValidationException or DomainConflictException or DomainUnprocessableException)
            {
                // Same posture as the three collections below: one bad repeatable property is dropped
                // and reported, not escalated into a whole-entry skip.
                skipped.Add($"Alias dropped: {ex.Message}", sampleName);
            }
        }

        if (dropped > 0)
        {
            skipped.Add(
                $"Aliases dropped: more than {ContactAliasRules.MaxPerContact} in one entry — the rest were not imported.",
                sampleName);
        }
    }

    /// <summary>
    /// The card's aliases, in document order, de-duplicated case- and accent-insensitively with the
    /// first occurrence (and its label) winning.
    ///
    /// <para>
    /// Pairing is on the <b>group</b>: a <c>NICKNAME</c> takes the label from an
    /// <c>X-ODYSSEY-ALIAS-LABEL</c> sharing its group. The comma split is conditioned on
    /// <i>"our label is present"</i>, NOT on <i>"the property is grouped"</i> — grouping is a general
    /// vCard mechanism and an Apple-style <c>item1.NICKNAME:Kari,KH</c> with no label beside it must
    /// still split into two aliases.
    /// </para>
    ///
    /// <para>
    /// Four edge cases, so a mis-attached label cannot mislabel a maiden name: an ungrouped label is
    /// ignored; a group with two labels takes the first; a group with two <c>NICKNAME</c>s labels the
    /// first only; a label-only group creates no alias.
    /// </para>
    /// </summary>
    private static List<NewContactAlias> ParseAliases(Dictionary<string, List<VCardProperty>> props)
    {
        var labelsByGroup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in Properties(props, AliasLabelProperty))
        {
            // An ungrouped label belongs to no alias — ignored rather than applied to the first one.
            if (prop.Group is not { Length: > 0 } group || labelsByGroup.ContainsKey(group))
            {
                continue; // first label in a group wins
            }

            labelsByGroup[group] = UnescapeText(prop.RawValue);
        }

        var result = new List<NewContactAlias>();
        var labelledGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in Properties(props, "NICKNAME"))
        {
            string? label = null;
            if (prop.Group is { Length: > 0 } group
                && labelsByGroup.TryGetValue(group, out var groupLabel)
                && labelledGroups.Add(group))
            {
                label = groupLabel;
            }

            // A labelled NICKNAME is one alias: its label describes that whole value, so splitting it
            // would attach one label to several unrelated names.
            var values = label is null
                ? SplitUnescapedOn(prop.RawValue, ',').Select(UnescapeText)
                : [UnescapeText(prop.RawValue)];

            foreach (var raw in values)
            {
                var value = CollapseWhitespace(StripControlCharacters(raw));
                if (value.Length == 0)
                {
                    continue;
                }

                if (value.Length > ContactAliasRules.MaxValueLength)
                {
                    value = value[..ContactAliasRules.MaxValueLength];
                }

                if (result.Any(a => AliasValueEquals(a.Value, value)))
                {
                    continue;
                }

                var cleanedLabel = CollapseWhitespace(StripControlCharacters(label ?? ""));
                // Truncated rather than rejected — the informative part survives, matching the
                // "drop this one field" posture the rest of the import takes (§9).
                if (cleanedLabel.Length > ContactAliasRules.MaxLabelLength)
                {
                    cleanedLabel = cleanedLabel[..ContactAliasRules.MaxLabelLength];
                }

                result.Add(new NewContactAlias { Value = value, Label = EmptyToNull(cleanedLabel) });
            }
        }

        return result;
    }

    private static bool AliasValueEquals(string left, string right) =>
        string.Compare(left, right, CultureInfo.InvariantCulture,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;

    /// <summary>
    /// Strips C0 control characters and DEL rather than rejecting them (issue #48 §9).
    ///
    /// <para>
    /// <see cref="UnescapeText"/> turns an escaped newline into a real <c>U+000A</c> before the value
    /// reaches <c>ContactService</c>, so a <c>NICKNAME</c> carrying one would otherwise throw and cost the
    /// user the whole card — or, worse, persist a control character that feeds straight back into the
    /// next export. The HTTP path still <b>rejects</b> the same characters; stripping here is the
    /// import's truncate-don't-reject posture, not a relaxation of the rule.
    /// </para>
    /// </summary>
    private static string StripControlCharacters(string value) =>
        value.Any(char.IsControl) ? new string([.. value.Where(ch => !char.IsControl(ch))]) : value;

    /// <summary>
    /// One <c>ADR</c>, plus whether a GEO grouped with it had to be left out. Line 2 is the extended-address
    /// component; when that is empty, a multi-line street (Apple's shape) splits at its first newline. The
    /// country is resolved from a name or code (<see cref="VCardCountry"/>).
    /// </summary>
    private static (NewAddress? Address, bool GeocodeDropped) ParseAddress(
        VCardProperty prop, ContactType contactType, Dictionary<string, List<VCardProperty>> props)
    {
        var comps = SplitUnescaped(prop.RawValue);
        string Get(int i) => comps.Count > i ? UnescapeText(comps[i]).Trim() : "";

        var extended = Get(1);
        var street = Get(2);
        var city = Get(3);
        var region = Get(4);
        var postal = Get(5);
        var country = VCardCountry.Resolve(Get(6));

        var streetLines = street.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line1 = streetLines.Length > 0 ? streetLines[0] : "";
        // Extra street lines are never dropped: with an extended address too, they come first, then it.
        var line2 = string.Join(", ", streetLines.Skip(1)
            .Append(CollapseWhitespace(extended.Replace('\n', ' ')))
            .Where(part => part.Length > 0));

        if (line1.Length == 0 || city.Length == 0 || country is null)
        {
            return (null, false);
        }

        var (geocode, geocodeDropped) = ParseGroupedGeocode(prop.Group, props);

        return (new NewAddress
        {
            Label = ContactLabelScope.Clamp(
                ExtensionLabel<AddressLabel>(prop.Params) ?? ExtractTypeToken(prop.Params, "home", "work", "billing") switch
                {
                    "home" => AddressLabel.Home,
                    "work" => AddressLabel.Work,
                    "billing" => AddressLabel.Billing,
                    _ => AddressLabel.Other,
                },
                contactType),
            IsPrimary = HasPref(prop.Params),
            Line1 = line1,
            Line2 = EmptyToNull(line2),
            City = city,
            Region = EmptyToNull(region),
            PostalCode = EmptyToNull(postal),
            CountryCode = country,
            // Applied only if this address CREATES a place; a match on the address key links the existing
            // place unchanged, so an import never overwrites coordinates someone curated (issue #380 §5.3a).
            Latitude = geocode?.Latitude,
            Longitude = geocode?.Longitude,
            TimeZoneId = geocode?.TimeZoneId,
            Source = geocode is null ? null : LocationSource.Manual,
        }, geocodeDropped);
    }

    /// <summary>
    /// The GEO and TZ sharing an <c>ADR</c>'s group, validated by the same rules a request's geocode meets
    /// (<see cref="LocationGeocode.From"/>). An ungrouped GEO describes the contact rather than an address
    /// and is ignored. A GEO that cannot be used — no TZ, a malformed value, out of range — is dropped and
    /// reported, never allowed to cost the address.
    /// </summary>
    private static (LocationGeocode? Geocode, bool Dropped) ParseGroupedGeocode(
        string? group, Dictionary<string, List<VCardProperty>> props)
    {
        if (group is null)
        {
            return (null, false);
        }

        var geo = Properties(props, "GEO").FirstOrDefault(p => string.Equals(p.Group, group, StringComparison.OrdinalIgnoreCase));
        if (geo.RawValue is null)
        {
            return (null, false);
        }

        var tz = Properties(props, "TZ").FirstOrDefault(p => string.Equals(p.Group, group, StringComparison.OrdinalIgnoreCase));
        var zone = tz.RawValue is null ? null : UnescapeText(tz.RawValue).Trim();

        if (!TryParseGeo(geo.RawValue, out var latitude, out var longitude))
        {
            return (null, true);
        }

        try
        {
            return (LocationGeocode.From(latitude, longitude, zone, LocationSource.Manual, sourceReference: null), false);
        }
        catch (DomainException)
        {
            return (null, true);
        }
    }

    /// <summary>A vCard 4.0 <c>geo:lat,lon[;…]</c> URI, or vCard 3.0's <c>lat;lon</c>.</summary>
    private static bool TryParseGeo(string raw, out decimal latitude, out decimal longitude)
    {
        latitude = 0;
        longitude = 0;
        var value = raw.Trim();
        string[] parts;
        if (value.StartsWith("geo:", StringComparison.OrdinalIgnoreCase))
        {
            var coordinates = value[4..];
            var semicolon = coordinates.IndexOf(';');
            parts = (semicolon >= 0 ? coordinates[..semicolon] : coordinates).Split(',');
        }
        else
        {
            parts = value.Split(';');
        }

        return parts.Length >= 2
            && decimal.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
            && decimal.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out longitude);
    }

    private static NewEmailAddress? ParseEmail(VCardProperty prop, ContactType contactType)
    {
        var value = UnescapeText(prop.RawValue).Trim();
        if (value.Length == 0 || !EmailValidator.IsValid(value))
        {
            return null;
        }

        return new NewEmailAddress
        {
            Label = ContactLabelScope.Clamp(
                ExtensionLabel<EmailLabel>(prop.Params) ?? ExtractTypeToken(prop.Params, "home", "work") switch
                {
                    "home" => EmailLabel.Home,
                    "work" => EmailLabel.Work,
                    _ => EmailLabel.Other,
                },
                contactType),
            IsPrimary = HasPref(prop.Params),
            Value = value,
        };
    }

    private static NewPhoneNumber? ParsePhone(VCardProperty prop, ContactType contactType)
    {
        var raw = UnescapeText(prop.RawValue).Trim();
        var value = raw.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ? raw[4..] : raw;
        if (value.Length == 0 || !PhoneValidator.IsValid(value))
        {
            return null;
        }

        return new NewPhoneNumber
        {
            Label = ContactLabelScope.Clamp(
                ExtensionLabel<PhoneLabel>(prop.Params) ?? ExtractTypeToken(prop.Params, "home", "work", "cell", "mobile") switch
                {
                    "home" => PhoneLabel.Home,
                    "work" => PhoneLabel.Work,
                    "cell" or "mobile" => PhoneLabel.Mobile,
                    _ => PhoneLabel.Other,
                },
                contactType),
            IsPrimary = HasPref(prop.Params),
            Value = value,
        };
    }

    private static readonly EmailAddressAttribute EmailValidator = new();
    private static readonly PhoneAttribute PhoneValidator = new();

    private static string? ExtractTypeToken(IReadOnlyDictionary<string, string> parameters, params string[] known)
    {
        if (!parameters.TryGetValue("TYPE", out var raw))
        {
            return null;
        }

        return raw.Trim('"').Split(',')
            .Select(t => t.Trim().ToLowerInvariant())
            .FirstOrDefault(t => known.Contains(t));
    }

    /// <summary>
    /// Resolves this property's <c>X-ODYSSEY-LABEL</c> parameter, or <see langword="null"/> when it is
    /// absent or does not name a member — in which case the caller falls back to the standard
    /// <c>TYPE</c> token.
    ///
    /// <para><b>Matched against <see cref="Enum.GetNames{TEnum}()"/>, never with
    /// <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/></b>: <c>TryParse</c> returns
    /// <see langword="true"/> for arbitrary numeric strings <i>and</i> for comma-separated name lists
    /// (<c>"Home,Work"</c> → ordinal 3), either of which would persist a value no member names. The
    /// parameter is fully attacker-controlled, and a value that does not match is discarded silently —
    /// never stored, echoed, logged, or reported through <c>ImportSkipCollector</c> (issue #47 §10.4,
    /// §10.7).</para>
    /// </summary>
    private static TLabel? ExtensionLabel<TLabel>(IReadOnlyDictionary<string, string> parameters)
        where TLabel : struct, Enum
    {
        if (!parameters.TryGetValue(ExtensionLabelParamName, out var raw))
        {
            return null;
        }

        var name = Enum.GetNames<TLabel>()
            .FirstOrDefault(n => string.Equals(n, raw.Trim(), StringComparison.OrdinalIgnoreCase));

        return name is null ? null : Enum.Parse<TLabel>(name);
    }

    private static bool HasPref(IReadOnlyDictionary<string, string> parameters) => parameters.ContainsKey("PREF");

    private static DateTime? ParseBirthday(string? value) => ParseVCardDate(value);

    /// <summary>
    /// A vCard date property in either basic (<c>yyyyMMdd</c>) or extended (<c>yyyy-MM-dd</c>) form.
    /// An unparseable value reads as <b>absent</b>, never as an error — the posture <c>BDAY</c>
    /// already had and which <c>DEATHDATE</c>, <c>X-ODYSSEY-ESTABLISHED</c> and
    /// <c>X-ODYSSEY-DISSOLVED</c> inherit (issue #48 §11): one malformed property must not cost the
    /// user a whole card.
    /// </summary>
    private static DateTime? ParseVCardDate(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return DateTime.TryParseExact(
            value, ["yyyyMMdd", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt
            : null;
    }

    private static Sex? ParseGender(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var first = SplitUnescaped(value).FirstOrDefault() ?? value;
        return UnescapeText(first).Trim().ToUpperInvariant() switch
        {
            "M" => Sex.Male,
            "F" => Sex.Female,
            _ => null,
        };
    }

    // Dropped (not skipped) if the value isn't a well-formed http/https URL (§9) — the contact-level
    // service-side Website check throws on a bad scheme, which would otherwise turn this into a
    // whole-entry skip instead of the "drop this one field" behavior the spec calls for.
    private static string? ValidateHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme is "http" or "https" ? value : null;
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string CollapseWhitespace(string value) =>
        string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
}
