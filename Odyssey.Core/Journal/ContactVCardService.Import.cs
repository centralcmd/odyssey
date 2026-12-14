using Odyssey.Dtos;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Dtos.Journal;
using Odyssey.Core.Journal.Interop;
using Odyssey.Core.Locations;

namespace Odyssey.Core.Journal;

public partial class ContactVCardService
{
    // ---------------------------------------------------------------- Import

    public async Task<VCardImportResult> ImportAsync(
        Stream file, long contentLength, string? contentType, CancellationToken cancellationToken = default,
        LocationClaims? claims = null, string? userId = null) =>
        (await ImportWithOutcomeAsync(file, contentLength, contentType, cancellationToken, claims, userId)).Result;

    /// <summary>
    /// <see cref="ImportAsync"/>, plus the ids of the contacts whose type the import changed and of
    /// those whose type change was refused (issue #335 §7.5). The ids ride a Core-internal wrapper, never
    /// <see cref="VCardImportResult"/>: that is the wire type, and the lists exist only so the controller —
    /// which holds the principal — can write the actor-bearing audit lines.
    /// </summary>
    /// <param name="claims">
    /// The importer's location claims (issue #380 §8.4). <c>locations.create</c> is checked once for the whole
    /// file: without it every <c>ADR</c> is skipped and counted in
    /// <see cref="VCardImportResult.SkippedAddressCount"/>, and the contact is still imported — and an update keeps
    /// the contact's existing addresses rather than deleting them. Null is no capability at all; a trusted,
    /// non-HTTP caller passes <see cref="LocationClaims.Trusted"/> explicitly.
    /// </param>
    /// <param name="userId">The acting user, attributed on any place the import creates.</param>
    public async Task<VCardImportOutcome> ImportWithOutcomeAsync(
        Stream file, long contentLength, string? contentType, CancellationToken cancellationToken = default,
        LocationClaims? claims = null, string? userId = null)
    {
        var typeChanges = new TypeChangeIds();
        var addresses = new AddressImport(claims ?? LocationClaims.None, userId);
        if (!IsAcceptedContentType(contentType))
        {
            throw new DomainValidationException("The uploaded file must be a vCard file (text/vcard).");
        }

        var cap = await limits.GetAsync(cancellationToken);
        var maxImportBytes = cap.ContactVCardMaxImportBytes;
        var maxVCardEntries = cap.ContactVCardMaxImportEntries ?? int.MaxValue;

        // Resolved ONCE for the whole file, like the repeatable-property bound above, so a concurrent
        // admin write cannot change the avatar cap between two entries of the same import.
        var effectiveMaxAvatarBytes = await avatarService.GetEffectiveMaxBytesAsync(cancellationToken);

        if (contentLength > maxImportBytes)
        {
            throw new DomainValidationException($"The .vcf file exceeds the {maxImportBytes / (1024 * 1024)} MB limit.");
        }

        using var reader = ImportFileReader.OpenBoundedTextReader(file, maxImportBytes, ".vcf");

        var created = 0;
        var updated = 0;
        var skipped = new ImportSkipCollector(cap.ImportMaxSamplesPerSkipReason);
        var blockCount = 0;

        // SplitBlocksAsync yields each BEGIN:VCARD/END:VCARD block as it's found in the stream, so the
        // entry-count cap is enforced WHILE STREAMING — an over-cap file is rejected at the entry that
        // crosses the limit, not after every block has been read and materialized (issue #343 §5, sec
        // 3-3): the whole file is never held as one in-memory list of blocks.
        await foreach (var block in SplitBlocksAsync(reader, cancellationToken))
        {
            blockCount++;
            if (blockCount > maxVCardEntries)
            {
                throw new DomainValidationException($"The file contains more than {maxVCardEntries} vCard entries.");
            }

            var props = ParseProperties(block);
            var (sampleName, outcome, reason) = await ImportOneAsync(
                props, skipped, cap.ContactVCardMaxRepeatablePropertiesPerEntry, effectiveMaxAvatarBytes,
                typeChanges, addresses, cancellationToken);
            switch (outcome)
            {
                case ImportOutcome.Created:
                    created++;
                    break;
                case ImportOutcome.Updated:
                    updated++;
                    break;
                case ImportOutcome.Skipped:
                    skipped.Add(reason!, sampleName);
                    break;
            }
        }

        if (blockCount == 0)
        {
            throw new DomainValidationException("The file could not be parsed as a valid vCard (.vcf) file.");
        }

        var result = new VCardImportResult
        {
            CreatedCount = created,
            UpdatedCount = updated,
            Skipped = skipped.ToGroups((reason, count, samples) => new VCardImportSkipGroup
            {
                Reason = reason,
                Count = count,
                SampleNames = samples,
            }),
            AddressesLinked = addresses.Linked,
            // AddressesLinked − PlacesCreated is the number of addresses that matched an existing place,
            // which only a locations.read holder may learn (v8-L3).
            PlacesCreated = addresses.Claims.LocationsRead ? addresses.Created : null,
            SkippedAddressCount = addresses.Skipped,
        };

        return new VCardImportOutcome(result, typeChanges.Converted, typeChanges.Blocked);
    }

    /// <summary>
    /// The fixed skip reason for an entry whose type change a type-restricted link refused (issue #335
    /// §5.4). Never the exception's message: skips group by reason, so a per-entry count would split the
    /// groups, and it would disclose link counts to the importer.
    /// </summary>
    internal const string TypeChangeBlockedReason = "Contact type change blocked by existing links.";

    private enum ImportOutcome { Created, Updated, Skipped }

    /// <summary>The import's location claims and its address counts (issue #380 §8.4).</summary>
    private sealed class AddressImport(LocationClaims claims, string? userId)
    {
        public LocationClaims Claims { get; } = claims;

        public string? UserId { get; } = userId;

        public int Linked { get; set; }

        public int Created { get; set; }

        public int Skipped { get; set; }
    }

    private sealed class TypeChangeIds
    {
        public List<Guid> Converted { get; } = [];

        public List<Guid> Blocked { get; } = [];
    }

    private async Task<(string SampleName, ImportOutcome Outcome, string? Reason)> ImportOneAsync(
        Dictionary<string, List<VCardProperty>> props, ImportSkipCollector skipped,
        int maxRepeatableProperties, long effectiveMaxAvatarBytes, TypeChangeIds typeChanges,
        AddressImport addresses, CancellationToken cancellationToken)
    {
        var uid = TextValue(props, "UID");
        var nRaw = RawValue(props, "N");
        var orgRaw = RawValue(props, "ORG");
        var kind = TextValue(props, "KIND");

        ContactType type;
        if (string.Equals(kind, "org", StringComparison.OrdinalIgnoreCase) || (orgRaw is not null && nRaw is null))
        {
            type = ContactType.Organization;
        }
        else if (nRaw is not null)
        {
            type = ContactType.Person;
        }
        else
        {
            return (UnnamedContact, ImportOutcome.Skipped, "Could not determine contact type (no N or ORG).");
        }

        var firstName = "";
        var lastName = "";
        var legalName = "";

        var middleName = "";

        if (type == ContactType.Person)
        {
            var comps = nRaw is null ? [] : SplitUnescaped(nRaw);
            lastName = comps.Count > 0 ? UnescapeText(comps[0]).Trim() : "";
            firstName = comps.Count > 1 ? UnescapeText(comps[1]).Trim() : "";
            // Component 3 (issue #48 §9). FN and N will legitimately DISAGREE on it: FN comes from
            // ResolvedDisplayName, which by design excludes the middle name, while N now carries it.
            // Accepted — FN is authoritative in vCard 4.0 and stays consistent with what Odyssey shows.
            middleName = comps.Count > 2 ? UnescapeText(comps[2]).Trim() : "";
        }
        else
        {
            var comps = orgRaw is null ? [] : SplitUnescaped(orgRaw);
            legalName = comps.Count > 0 ? UnescapeText(comps[0]).Trim() : "";
        }

        var personName = CollapseWhitespace($"{firstName} {lastName}");
        var sampleName = type == ContactType.Person
            ? (personName.Length > 0 ? personName : UnnamedContact)
            : (legalName.Length > 0 ? legalName : UnnamedContact);

        var fn = TextValue(props, "FN");
        var fallback = type == ContactType.Person
            ? CollapseWhitespace($"{firstName} {lastName}")
            : CollapseWhitespace(legalName);
        var displayNameOverride = fn is { Length: > 0 } && !string.Equals(fn, fallback, StringComparison.Ordinal) ? fn : null;

        var newContact = new NewContact
        {
            Type = type,
            DisplayName = displayNameOverride,
            Notes = TextValue(props, "NOTE"),
            // Applies to a CREATE only: an update overwrites this with the target's own status below.
            Archived = TextValue(props, ArchivedProperty) is not null,
            ExternalUid = uid,
        };

        if (type == ContactType.Person)
        {
            var orgComps = orgRaw is null ? [] : SplitUnescaped(orgRaw);
            var company = orgComps.Count > 0 ? UnescapeText(orgComps[0]).Trim() : null;

            newContact.PersonDetails = new PersonDetailsDto
            {
                FirstName = firstName,
                LastName = lastName,
                MiddleName = EmptyToNull(middleName),
                DateOfBirth = ParseBirthday(TextValue(props, "BDAY")),
                // Same lenient posture BDAY already has: an unparseable date reads as absent rather
                // than skipping the whole entry (issue #48 §11).
                DateOfDeath = ParseVCardDate(TextValue(props, "DEATHDATE")),
                Sex = ParseGender(TextValue(props, "GENDER")),
                Title = EmptyToNull(TextValue(props, "TITLE")),
                Company = EmptyToNull(company),
            };
        }
        else
        {
            newContact.OrganizationDetails = new OrganizationDetailsDto
            {
                LegalName = legalName,
                OrganizationNumber = EmptyToNull(TextValue(props, "X-ODYSSEY-ORG-NUMBER")),
                Website = ValidateHttpUrl(TextValue(props, "URL")),
                EstablishedDate = ParseVCardDate(TextValue(props, "X-ODYSSEY-ESTABLISHED")),
                DissolvedDate = ParseVCardDate(TextValue(props, "X-ODYSSEY-DISSOLVED")),
            };
        }

        var existingId = uid is null ? null : await contactService.FindIdByExternalUid(uid, cancellationToken);

        try
        {
            // The contact write and its wholesale contact-collection replace must succeed or fail
            // together: ContactService's Create/Update/child-CRUD methods each commit with their
            // own SaveChangesAsync, so without an explicit transaction a mid-sequence failure (or crash)
            // could leave existing addresses/emails/phones deleted with nothing to replace them (issue
            // #338 review). CreateExecutionStrategy() is required rather than a bare BeginTransactionAsync
            // because OdysseyContext runs with EnableRetryOnFailure() in production — an ambient
            // transaction opened without it throws there (see DatabaseExtension.cs).
            var strategy = context.Database.CreateExecutionStrategy();
            var typeChanged = false;
            var (contactId, isUpdate) = await strategy.ExecuteAsync(async () =>
            {
                // This transaction is the owner ContactService.Update joins, so the retry is ours: start
                // each attempt from a clean tracker, or a retry would re-enter Update with the contact a
                // failed attempt already re-typed, see no type change, and skip the blocker check
                // (issue #335 §3.2). Earlier entries have committed, so nothing staged is lost.
                context.ChangeTracker.Clear();
                await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

                Guid id;
                bool updated;
                if (existingId is { } existing)
                {
                    var existingRow = (await contactService.Get(existing, cancellationToken))!;
                    newContact.Archived = existingRow.Archived is not null; // vCard import never touches Archived (§9)
                    typeChanged = existingRow.Type != newContact.Type;
                    await contactService.Update(existing, newContact, cancellationToken);
                    id = existing;
                    updated = true;
                }
                else
                {
                    var createdRow = await contactService.Create(newContact, cancellationToken);
                    id = createdRow.ContactId;
                    updated = false;

                    if (newContact.Archived)
                    {
                        await RestoreArchiveDateAsync(id, TextValue(props, ArchivedProperty), cancellationToken);
                    }
                }

                await ReplaceContactCollections(
                    id, type, props, updated, sampleName, skipped, maxRepeatableProperties, addresses, cancellationToken);

                // The image rides the SAME transaction as the contact and its collections, so an entry
                // never commits half-imported. A failure here is recorded and the entry still imports:
                // one bad photo must not cost a user the contact.
                var (imageOutcome, imageReason) = await ApplyImportedImageAsync(
                    id, props, effectiveMaxAvatarBytes, maxRepeatableProperties, cancellationToken);
                if (imageOutcome == ImageOutcome.Skipped && imageReason is not null)
                {
                    skipped.Add(imageReason, sampleName);
                }

                await transaction.CommitAsync(cancellationToken);
                return (id, updated);
            });

            if (typeChanged)
            {
                typeChanges.Converted.Add(contactId);

                // Written at commit, so a later entry or a cancellation that aborts the import cannot
                // leave this committed change without a record. Ids only; the controller adds the actor.
                logger.LogInformation("vCard import changed the type of contact {ContactId}.", contactId);
            }

            return (sampleName, isUpdate ? ImportOutcome.Updated : ImportOutcome.Created, null);
        }
        catch (ContactTypeChangeBlockedException)
        {
            context.ChangeTracker.Clear();
            typeChanges.Blocked.Add(existingId!.Value);
            return (sampleName, ImportOutcome.Skipped, TypeChangeBlockedReason);
        }
        // DomainException, not DomainValidationException: the contact-method label scope check rejects
        // with DomainUnprocessableException (issue #47 §9), which would otherwise escape this catch and
        // abort the whole import with a 500 and a dirty change tracker.
        catch (DomainException ex)
        {
            // A validation failure partway through Create/Update can leave a partially-mutated tracked
            // entity in the change tracker without ever reaching SaveChangesAsync. Since one long-lived
            // scoped OdysseyContext processes every entry in the import, that stale entity would
            // otherwise get flushed as a side effect of a LATER entry's SaveChangesAsync — clear it so a
            // skipped entry never leaks a partial write. The transaction above is never committed in
            // this path either, so no partial write reaches the database in the first place.
            context.ChangeTracker.Clear();
            return (sampleName, ImportOutcome.Skipped, ex.Message);
        }
    }

    /// <summary>
    /// Replaces the archive timestamp <see cref="ContactService.Create"/> stamped (now) with the one the card
    /// carries, inside the entry's transaction. A value that does not parse keeps the contact archived as of
    /// now; a future one is clamped to now, since a contact cannot have been archived later than it was
    /// imported, and one before <see cref="EarliestArchiveDate"/> is clamped up to it, so a year-1 card can
    /// never reach the database as a DATETIME outside its range and abort the whole import.
    /// </summary>
    private async Task RestoreArchiveDateAsync(Guid contactId, string? value, CancellationToken cancellationToken)
    {
        if (!DateTime.TryParseExact(
                value, ["yyyyMMdd'T'HHmmss'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyyMMdd", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var archivedAt))
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var clamped = archivedAt > now ? now : archivedAt < EarliestArchiveDate ? EarliestArchiveDate : archivedAt;
        var contact = await context.Contacts.FirstAsync(c => c.ContactId == contactId, cancellationToken);
        contact.Archived = DateTime.SpecifyKind(clamped, DateTimeKind.Utc);
        await context.SaveChangesAsync(cancellationToken);
    }

    // A UID-matched update replaces Addresses/EmailAddresses/PhoneNumbers wholesale with the vCard's
    // contents (§9) rather than merging; a fresh create simply has nothing to replace yet. An individual
    // repeatable block that fails validation is dropped rather than skipping the whole entry, but the
    // drop is still recorded in the shared ImportSkipCollector so it surfaces in VCardImportResult instead of
    // silently vanishing (issue #338 review) — the entry itself is still reported Created/Updated.
    private async Task ReplaceContactCollections(
        Guid contactId, ContactType contactType, Dictionary<string, List<VCardProperty>> props, bool isUpdate,
        string sampleName, ImportSkipCollector skipped, int maxRepeatableProperties, AddressImport addresses,
        CancellationToken cancellationToken)
    {
        // Aliases MERGE rather than replace, unlike the three collections below (issue #48 §9): an
        // import must never delete an alias a person typed, and must never overwrite a label they
        // typed with a blank one.
        await MergeAliasesAsync(contactId, props, sampleName, skipped, cancellationToken);

        if (isUpdate)
        {
            // The replace is only a replace when the importer may re-create what it removes: without
            // locations.create every ADR below is skipped, so deleting first would leave the contact with no
            // addresses at all. Their existing ones stay instead (issue #380 security review, observation 1).
            var addressRows = addresses.Claims.LocationsCreate
                ? await contactService.GetAddresses(contactId, cancellationToken) ?? []
                : [];
            foreach (var address in addressRows)
            {
                await contactService.DeleteAddress(contactId, address.Id, cancellationToken);
            }

            foreach (var email in await contactService.GetEmails(contactId, cancellationToken) ?? [])
            {
                await contactService.DeleteEmail(contactId, email.Id, cancellationToken);
            }

            foreach (var phone in await contactService.GetPhones(contactId, cancellationToken) ?? [])
            {
                await contactService.DeletePhone(contactId, phone.Id, cancellationToken);
            }
        }

        foreach (var prop in CappedProperties(props, "ADR", "Address", sampleName, skipped, maxRepeatableProperties))
        {
            // A link-level skip, counted and never listed: the contact is still imported, and a skip group
            // would echo its name (v8-L4).
            if (!addresses.Claims.LocationsCreate)
            {
                addresses.Skipped++;
                continue;
            }

            var (address, geocodeDropped) = ParseAddress(prop, contactType, props);
            if (address is null)
            {
                // ParseAddress pre-filters (missing street/city/country) rather than throwing, but the
                // drop is just as real as one caught below — report it the same way (issue #338 review).
                skipped.Add("Address dropped: missing a required field (street/city/country).", sampleName);
                continue;
            }

            if (geocodeDropped)
            {
                // The address still imports; only its coordinates are left out.
                skipped.Add(
                    "Address coordinates dropped: GEO needs a valid latitude, longitude and IANA time zone (TZ).",
                    sampleName);
            }

            try
            {
                var (linked, placeCreated) = await contactService.CreateAddressCoreAsync(
                    contactId, address, addresses.Claims, addresses.UserId, cancellationToken);
                if (linked is not null)
                {
                    addresses.Linked++;
                    if (placeCreated)
                    {
                        addresses.Created++;
                    }
                }
            }
            catch (DomainException ex)
            {
                skipped.Add($"Address dropped: {ex.Message}", sampleName);
            }
        }

        foreach (var prop in CappedProperties(props, "EMAIL", "Email address", sampleName, skipped, maxRepeatableProperties))
        {
            var email = ParseEmail(prop, contactType);
            if (email is null)
            {
                skipped.Add("Email address dropped: missing or not a valid email address.", sampleName);
                continue;
            }

            try
            {
                await contactService.CreateEmail(contactId, email, cancellationToken);
            }
            catch (DomainException ex)
            {
                skipped.Add($"Email address dropped: {ex.Message}", sampleName);
            }
        }

        foreach (var prop in CappedProperties(props, "TEL", "Phone number", sampleName, skipped, maxRepeatableProperties))
        {
            var phone = ParsePhone(prop, contactType);
            if (phone is null)
            {
                skipped.Add("Phone number dropped: missing or not a valid phone number.", sampleName);
                continue;
            }

            try
            {
                await contactService.CreatePhone(contactId, phone, cancellationToken);
            }
            catch (DomainException ex)
            {
                skipped.Add($"Phone number dropped: {ex.Message}", sampleName);
            }
        }
    }
}
