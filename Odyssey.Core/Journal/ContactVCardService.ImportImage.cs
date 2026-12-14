using Odyssey.Core.Imaging;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Locations;
using Odyssey.Core.Journal.Interop;
using Odyssey.Core.Locations;

namespace Odyssey.Core.Journal;

public partial class ContactVCardService
{
    // ── Imported contact image (issue #86 §9) ─────────────────────────────────────────────────────

    /// <summary>Property names carrying a contact image. Both are accepted on both contact types.</summary>
    private static readonly string[] ImageProperties = ["PHOTO", "LOGO"];

    /// <summary>What an entry's image amounted to.</summary>
    private enum ImageOutcome
    {
        /// <summary>No PHOTO/LOGO on the entry. An existing avatar is left UNCHANGED — never cleared.</summary>
        Absent,

        /// <summary>A valid image was decoded and attached.</summary>
        Attached,

        /// <summary>The entry had an image the importer would not take. The entry itself still imports.</summary>
        Skipped,
    }

    /// <summary>
    /// Resolves, validates and attaches an entry's image inside the entry's own transaction.
    ///
    /// <para>
    /// <b>An entry carrying no image leaves an existing avatar unchanged.</b> Import is an upsert on
    /// <c>ExternalUid</c>, and most address books do not round-trip images — so treating "no PHOTO" as
    /// "clear the picture" would silently strip every avatar on the first re-import.
    /// </para>
    ///
    /// <para>
    /// A failed image never fails the entry: one bad photo must not cost a user the contact. The
    /// failure becomes a skip-reason sample in the existing import summary instead.
    /// </para>
    /// </summary>
    private async Task<(ImageOutcome Outcome, string? Reason)> ApplyImportedImageAsync(
        Guid contactId, Dictionary<string, List<VCardProperty>> props, long effectiveMaxBytes,
        int maxRepeatableProperties, CancellationToken cancellationToken)
    {
        var candidates = ImageProperties.SelectMany(name => Properties(props, name)).ToList();
        if (candidates.Count == 0)
        {
            return (ImageOutcome.Absent, null);
        }

        // At most ONE image per entry; the first valid one wins and any further occurrence counts
        // against the repeatable-property bound like any other repeated property.
        var considered = candidates.Take(Math.Max(1, maxRepeatableProperties)).ToList();

        string? lastReason = null;
        foreach (var candidate in considered)
        {
            var (bytes, contentType, reason) = DecodeImageProperty(candidate, effectiveMaxBytes);
            if (bytes is null)
            {
                lastReason ??= reason;
                continue;
            }

            ValidatedImage validated;
            try
            {
                // The IDENTICAL pipeline an upload runs: allow-list, magic bytes, byte cap, dimension
                // cap, animation check, metadata strip, output re-validation.
                validated = avatarService.ValidateForImport(bytes, contentType, effectiveMaxBytes);
            }
            catch (DomainValidationException ex)
            {
                lastReason ??= ex.Message;
                continue;
            }

            var contact = await context.Contacts.FirstOrDefaultAsync(c => c.ContactId == contactId, cancellationToken);
            if (contact is null)
            {
                return (ImageOutcome.Skipped, "The contact could not be loaded to attach its image.");
            }

            // A valid image REPLACES an existing one — and that replace applies the shared release rule
            // like any other, so the outgoing file is deleted unless it is not avatar-legal.
            try
            {
                // The write first, then the release of the outgoing image, staged together (issue #448).
                await avatarService.StageReplaceAsync(contact, validated, userId: null, "vcard-import", cancellationToken);
            }
            catch (Exception ex) when (ex is FileStorage.FileStorageUnavailableException or FileStorage.FileStorageFullException)
            {
                // A storage fault never fails the import (issue #448 §3.3): the contact keeps no new image and the image
                // is reported skipped. A failed write stages nothing (the row is added only after the bytes are stored), so nothing is left for a later save.
                return (ImageOutcome.Skipped, "File storage isn't available, so the image wasn't saved.");
            }

            await context.SaveChangesAsync(cancellationToken);

            return (ImageOutcome.Attached, null);
        }

        return (ImageOutcome.Skipped, lastReason ?? "The entry's image could not be read.");
    }

    /// <summary>
    /// Decodes one <c>PHOTO</c>/<c>LOGO</c> property value. Handles both shapes in the wild: a vCard 4.0
    /// <c>data:</c> URI, and a vCard 3.0 <c>ENCODING=b</c> base64 property value — the latter being what
    /// most address books actually export.
    ///
    /// <para>
    /// <b>A URI reference is ignored and never dereferenced.</b> Fetching one would be a server-side
    /// request forgery primitive driven by an uploaded file: the attacker picks the URL, the server
    /// makes the request from inside the deployment, and the response lands in a contact record.
    /// </para>
    ///
    /// <para>
    /// <b>Bounds are checked before allocation.</b> The encoded length determines the decoded length
    /// arithmetically (3 bytes per 4 characters), so an over-cap image is rejected <i>without</i> being
    /// base64-decoded into memory. That matters because <c>ContactVCardMaxImportEntries</c> ships
    /// unlimited against an import byte cap sized for text.
    /// </para>
    /// </summary>
    private static (byte[]? Bytes, string? ContentType, string? Reason) DecodeImageProperty(
        VCardProperty property, long effectiveMaxBytes)
    {
        var raw = property.RawValue.Trim();
        if (raw.Length == 0)
        {
            return (null, null, "The entry's image was empty.");
        }

        string base64;
        string? contentType;

        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = raw.IndexOf(',');
            var meta = comma < 0 ? "" : raw[5..comma];
            if (comma < 0 || !meta.Contains("base64", StringComparison.OrdinalIgnoreCase))
            {
                return (null, null, "The entry's image is not a base64 data URI.");
            }

            contentType = meta.Split(';')[0].Trim();
            base64 = raw[(comma + 1)..];
        }
        else if (IsBase64Encoded(property))
        {
            contentType = ContentTypeFromTypeParameter(property);
            base64 = raw;
        }
        else
        {
            // Anything else is a URI reference — http(s) or otherwise. Skipped, never fetched.
            return (null, null, "The entry's image is a link rather than embedded data, so it was not imported.");
        }

        base64 = StripWhitespace(base64);
        if (base64.Length == 0)
        {
            return (null, null, "The entry's image was empty.");
        }

        // Arithmetic bound, BEFORE the decode allocates anything.
        var maximumDecoded = base64.Length / 4L * 3L;
        if (maximumDecoded > effectiveMaxBytes)
        {
            return (null, null,
                $"The entry's image exceeds the {Math.Round(effectiveMaxBytes / (1024d * 1024d), 1)} MB limit, so it was not imported.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return (null, null, "The entry's image could not be decoded.");
        }

        return (bytes, contentType, null);
    }

    /// <summary>vCard 3.0's <c>ENCODING=b</c> (and the older <c>ENCODING=BASE64</c>).</summary>
    private static bool IsBase64Encoded(VCardProperty property) =>
        property.Params.TryGetValue("ENCODING", out var encoding)
        && (encoding.Equals("b", StringComparison.OrdinalIgnoreCase)
            || encoding.Equals("base64", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// vCard 3.0 names the format in a <c>TYPE</c> parameter (<c>TYPE=JPEG</c>) rather than as a media
    /// type. It is only a hint — the magic-byte check in the shared pipeline is what actually decides,
    /// and a wrong hint is rejected there rather than trusted here.
    /// </summary>
    private static string? ContentTypeFromTypeParameter(VCardProperty property)
    {
        if (!property.Params.TryGetValue("TYPE", out var type))
        {
            return null;
        }

        return type.Trim().ToLowerInvariant() switch
        {
            "jpeg" or "jpg" or "image/jpeg" or "image/jpg" => "image/jpeg",
            "png" or "image/png" => "image/png",
            "webp" or "image/webp" => "image/webp",
            _ => null,
        };
    }

    /// <summary>Unfolded base64 can still carry the whitespace some producers pad it with.</summary>
    private static string StripWhitespace(string value) =>
        value.Any(char.IsWhiteSpace) ? new string([.. value.Where(c => !char.IsWhiteSpace(c))]) : value;
}
