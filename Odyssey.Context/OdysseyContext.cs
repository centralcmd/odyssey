using Odyssey.Context.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Odyssey.Dtos;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos.Finance;

namespace Odyssey.Context;

/// <summary>
/// The single <see cref="DbContext"/> for the whole application: the former <c>FinanceContext</c>,
/// <c>JournalContext</c> and <c>OdysseyContext</c> merged into one model — finance, journal,
/// tasks, photos, calendars, the contact aggregate, and identity/auth with its profiles,
/// preferences, system settings and legal-acceptance logs.
/// </summary>
/// <remarks>
/// <para>
/// Each merge was about referential integrity, not tidiness. EF cannot declare a relationship whose
/// principal lives in another model, so every reference across a context boundary was a bare key
/// validated by a lookup service and swept by a guard on delete, with nothing stopping a write path
/// that skipped both. Folding finance and journal together turned ten such columns into real foreign
/// keys (see <c>ConfigureCrossModuleForeignKeys</c>); folding identity in turned the
/// user-attribution columns into real foreign keys too (see <c>ConfigureUserAttribution</c>),
/// which is what finally lets a user deletion resolve them inside the transaction that deletes the
/// account.
/// </para>
/// <para>
/// The lookup services remain: they still serve read-path projections and the write-time 400/409
/// messages, which a raw FK violation cannot produce, and the EF InMemory provider enforces no
/// foreign keys at all, so they are the only implementation the fast test tiers ever see.
/// </para>
/// </remarks>
public class OdysseyContext : IdentityDbContext<ApplicationUser>
{
    public OdysseyContext(DbContextOptions<OdysseyContext> options) : base(options)
    {
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RotateJobRunGenerations();
        ApplyNewUserDefaults();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RotateJobRunGenerations();
        await ApplyNewUserDefaultsAsync(cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Every write to a <see cref="JobRun"/> bumps its <see cref="JobRun.Generation"/> (issue #409 §3.3 step 2), here
    /// rather than at each call site so no writer can forget: the save is then conditional on the value the writer
    /// read, and a second writer of the same row loses instead of overwriting.
    /// </summary>
    private void RotateJobRunGenerations()
    {
        foreach (var entry in ChangeTracker.Entries<JobRun>())
        {
            if (entry.State == EntityState.Added && entry.Entity.Generation == Guid.Empty
                || entry.State == EntityState.Modified && !entry.Property(run => run.Generation).IsModified)
            {
                entry.Entity.Generation = Guid.NewGuid();
            }
        }

        // The instrument-price source counter (issue #446 §4.4) uses the same rotate-on-save token, so two replicas
        // reserving a request slot at once cannot both win.
        foreach (var entry in ChangeTracker.Entries<InstrumentPriceSourceState>())
        {
            if (entry.State == EntityState.Added && entry.Entity.Version == Guid.Empty
                || entry.State == EntityState.Modified && !entry.Property(state => state.Version).IsModified)
            {
                entry.Entity.Version = Guid.NewGuid();
            }
        }
    }

    // The require-admin-approval rule (issue #349) moved from static config (RegistrationOptions,
    // now removed) into a live read of the SystemSetting row — no cache, since registration volume
    // is far below the threshold the cached settings lookups exist to protect, and a stale read here
    // would be a security-relevant gap, not a cosmetic one. Split sync/async so the synchronous
    // SaveChanges() override (this repo's own tests call it directly — NewUserApprovalTests,
    // RegistrationGrantsNoPrivilegeTests, TestContextFactory) gets a genuine synchronous EF query
    // rather than sync-over-async.
    //
    // Both paths start with NewlyAddedUsers(), which short-circuits at zero — so the overwhelming
    // majority of saves through this context, which are domain writes with no ApplicationUser in the
    // change tracker, pay one ChangeTracker scan and nothing else.
    private void ApplyNewUserDefaults()
    {
        var newUsers = NewlyAddedUsers();
        if (newUsers.Count == 0)
        {
            return;
        }

        var requireAdminApproval = GetBoolSetting(
            SystemSettingsKeys.RegistrationRequireAdminApproval,
            SystemSettingsDefaults.RegistrationRequireAdminApproval);
        ApplyAdminApproval(newUsers, requireAdminApproval);
    }

    private async Task ApplyNewUserDefaultsAsync(CancellationToken cancellationToken)
    {
        var newUsers = NewlyAddedUsers();
        if (newUsers.Count == 0)
        {
            return;
        }

        var requireAdminApproval = await GetBoolSettingAsync(
            SystemSettingsKeys.RegistrationRequireAdminApproval,
            SystemSettingsDefaults.RegistrationRequireAdminApproval,
            cancellationToken);
        ApplyAdminApproval(newUsers, requireAdminApproval);
    }

    private List<ApplicationUser> NewlyAddedUsers() =>
        ChangeTracker.Entries<ApplicationUser>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .ToList();

    // With admin approval required, every new account starts disabled (permanent lockout) until an
    // administrator enables it — including the very first one. Registration order confers no privilege
    // and no exemption (issue #290): the initial administrator is seeded out of band by
    // Odyssey.MigrationService's BootstrapAdminSeeder, which clears this lockout on the one account it
    // creates.
    private static void ApplyAdminApproval(IReadOnlyList<ApplicationUser> newUsers, bool requireAdminApproval)
    {
        if (!requireAdminApproval)
        {
            return;
        }

        foreach (var user in newUsers)
        {
            user.LockoutEnabled = true;
            user.LockoutEnd = AccountLockout.DisabledLockoutEnd;
        }
    }

    private bool GetBoolSetting(string key, bool defaultValue) =>
        SystemSettingsReader.GetBool(this, key, defaultValue);

    private Task<bool> GetBoolSettingAsync(string key, bool defaultValue, CancellationToken cancellationToken) =>
        SystemSettingsReader.GetBoolAsync(this, key, defaultValue, cancellationToken);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // One IEntityTypeConfiguration per entity, under ModelConfiguration/ (issue #287 L5). The
        // key sets below stay here instead: each spans many entities and is reviewed as a set, so
        // scattering it across the per-entity files would hide the one rule each set exists to state.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OdysseyContext).Assembly);

        ConfigureCurrencyReferences(modelBuilder);
        ConfigureCrossModuleForeignKeys(modelBuilder);
        ConfigureLocationReferences(modelBuilder);
        ConfigureUserAttribution(modelBuilder);
    }

    /// <summary>Every currency-code column except the exchange-rate pair (issue #241).</summary>
    private static void ConfigureCurrencyReferences(ModelBuilder modelBuilder)
    {
        // Every currency-code column but the exchange-rate pair, which ExchangeRateConfiguration declares
        // (issue #241). Before these keys a currency could be deleted
        // out from under the rows recorded in it, leaving accounts that could not be edited and
        // budgets and statements that refused updates. RESTRICT, never CASCADE or SET NULL: a currency
        // is reference data, and neither destroying a ledger nor blanking its unit is an acceptable
        // side effect of removing one. CurrencyService.CountDeleteBlockers is the explaining pre-check
        // (and the only enforcement on the InMemory tiers); it names one clause per key declared here.
        // FileAnalysisCandidateTransactions.Currency is deliberately left without a key — it holds
        // unvetted extraction output, validated on import before it becomes a transaction.
        ConfigureCurrencyReference<Account>(modelBuilder, account => account.CurrencyCode);
        ConfigureCurrencyReference<Transaction>(modelBuilder, transaction => transaction.CurrencyCode);
        ConfigureCurrencyReference<Budget>(modelBuilder, budget => budget.BaseCurrencyCode);
        ConfigureCurrencyReference<TaxStatement>(modelBuilder, statement => statement.BaseCurrencyCode);
        ConfigureCurrencyReference<Property>(modelBuilder, property => property.CurrencyCode);
        ConfigureCurrencyReference<AccountEstimate>(modelBuilder, estimate => estimate.CurrencyCode);
        ConfigureCurrencyReference<PropertyEstimate>(modelBuilder, estimate => estimate.CurrencyCode);
        ConfigureCurrencyReference<Term>(modelBuilder, term => term.CurrencyCode);
    }

    /// <summary>The keys that cross between the Finance and Journal modules.</summary>
    private static void ConfigureCrossModuleForeignKeys(ModelBuilder modelBuilder)
    {
        // These were plain Guid columns for as long as finance and journal lived in separate contexts:
        // EF cannot declare a relationship whose principal is in another model, so the integrity was
        // reimplemented in application code (IContactLookup / IContactReferenceGuard / IFileLookup /
        // IPhotoLookup). One context makes them declarable again, and each is given the on-delete
        // behaviour the guard was imitating, so a write path that forgets to call the guard can no
        // longer leave a dangling reference.
        //
        // Declared here rather than as navigations on the entities: the modules stay one-directional in
        // the source (a Finance entity still has no Contact navigation to Include, and Mapster's
        // projections are unchanged), while the database gets the real constraint.

        // Contact ← Finance. Optional references null out with the contact, matching the pre-split
        // ON DELETE SET NULL and what IContactReferenceGuard.ClearAndCascadeReferencesAsync does.
        modelBuilder.Entity<Transaction>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(transaction => transaction.ContactId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Account>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(account => account.CustodianId)
            .OnDelete(DeleteBehavior.SetNull);

        // Issue #217. Explicit SetNull: EF's default for an optional relationship is ClientSetNull, which
        // emits RESTRICT and would make an association contact undeletable.
        modelBuilder.Entity<RealEstateDetails>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(details => details.HomeownerAssociationId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<AccountFile>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(accountFile => accountFile.IssuedBy)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ContractFile>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(contractFile => contractFile.IssuedBy)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<PropertyFile>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(propertyFile => propertyFile.IssuedBy)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<FileAnalysisCandidateTransaction>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(candidate => candidate.MatchedContactId)
            .OnDelete(DeleteBehavior.SetNull);

        // Contact → FileMetadata: the contact's one image (issue #86). SET NULL is explicit and
        // load-bearing — EF's default for an optional relationship is ClientSetNull, which emits
        // RESTRICT, and under RESTRICT deleting an avatar's file from the Files page would fail with a
        // raw FK violation instead of detaching the contact so it falls back to its type glyph.
        //
        // The opposite direction — contact deleted, avatar file deleted — is not expressible as a
        // foreign key at all and lives in ContactService.Delete's transaction, applying the shared
        // release rule. Because the EF InMemory provider enforces no foreign keys, the detach here also
        // needs its application-level counterpart on the file-delete path (ContactAvatarService), or
        // the fast test tiers exercise none of it.
        modelBuilder.Entity<Contact>()
            .HasOne<FileMetadata>()
            .WithMany()
            .HasForeignKey(contact => contact.AvatarFileId)
            .OnDelete(DeleteBehavior.SetNull);

        // A contract party IS its link to the counterparty, so it dies with the contact — the Cascade
        // the FK carried before the split, and what the guard deletes by hand today.
        modelBuilder.Entity<ContractParty>()
            .HasOne<Contact>()
            .WithMany()
            .HasForeignKey(party => party.ContactId)
            .OnDelete(DeleteBehavior.Cascade);

        // FileMetadata ← journal. Cascade matches how every in-module attachment row already
        // references the Files store (TransactionFile, AccountFile, TaxStatementFile, …): the link is
        // meaningless without its file. A photo owns its original on the object store and has no key here.

        modelBuilder.Entity<JournalEntryAttachment>()
            .HasOne<FileMetadata>()
            .WithMany()
            .HasForeignKey(attachment => attachment.FileId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<JournalTaskAttachment>()
            .HasOne<FileMetadata>()
            .WithMany()
            .HasForeignKey(attachment => attachment.FileId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    /// <summary>
    /// Every reference to a <see cref="Location"/> (issue #380 §4), reviewed as a set. Each is
    /// <c>RESTRICT</c>: the only delete path refuses a location that is still referenced, and the key backs
    /// that up so a guard bug fails the save instead of nulling references. Adding a sixth referencing table
    /// means extending the reference guard's counts too.
    /// </summary>
    private static void ConfigureLocationReferences(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CalendarEvent>()
            .HasOne<Location>()
            .WithMany()
            .HasForeignKey(calendarEvent => calendarEvent.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<RecurrencePattern>()
            .HasOne<Location>()
            .WithMany()
            .HasForeignKey(pattern => pattern.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<JournalEntry>()
            .HasOne<Location>()
            .WithMany()
            .HasForeignKey(entry => entry.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        // A contact address is a link row (ContactId, LocationId, Label, IsPrimary) since issue #380; the
        // navigation is how the read path projects today's address fields from the linked place.
        modelBuilder.Entity<Address>()
            .HasOne(address => address.Location)
            .WithMany()
            .HasForeignKey(address => address.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<RealEstateDetails>()
            .HasOne(details => details.Location)
            .WithMany()
            .HasForeignKey(details => details.LocationId)
            .OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>The user-attribution columns, all <c>SET NULL</c> to <c>AspNetUsers</c>.</summary>
    private static void ConfigureUserAttribution(ModelBuilder modelBuilder)
    {
        // The columns naming the user who created, updated, applied, attached, uploaded, requested or
        // reviewed a row; UserAttributionForeignKeyTests (Odyssey.IntegrationTests) holds the full set. They were bare strings for as long as identity lived in its own context, so
        // deleting a user left every one of them pointing at an account that no longer existed — the
        // gap UserAdministrationService.DeleteAsync used to record as "data in the other contexts".
        //
        // Every one is SET NULL, and the direction is not a default: this data is SHARED, not
        // user-owned. Restrict would make anyone who has ever created a journal entry, uploaded a file
        // or attached a document permanently undeletable; Cascade would destroy shared records — a
        // household's photos, journal and attachments — because one of the people who touched them left.
        // Nulling the attribution keeps the record and drops only the name, which is what the read path
        // already expects: IUserDisplayNameResolver takes a nullable id and answers "Unknown user".
        // TermsOfServiceVersion.PublishedByUserId is the same shape, and predates this block.
        //
        // Declared without navigations, matching the cross-module keys: the entities keep a plain
        // string and the Mapster projections are unchanged, while the database gets the constraint.
        // The columns are un-annotated for length so EF takes 255 from AspNetUsers.Id; a mismatched
        // width is refused outright by MariaDB (errno 150), which is why the previous 450 had to go.
        DeclareUserAttribution<Calendar>(modelBuilder, nameof(Calendar.CreatedByUserId), nameof(Calendar.UpdatedByUserId));
        DeclareUserAttribution<Location>(modelBuilder, nameof(Location.CreatedByUserId), nameof(Location.UpdatedByUserId));
        DeclareUserAttribution<WeatherPoint>(modelBuilder, nameof(WeatherPoint.CreatedByUserId), nameof(WeatherPoint.UpdatedByUserId));
        DeclareUserAttribution<WeatherPointSite>(modelBuilder, nameof(WeatherPointSite.AppliedByUserId));
        DeclareUserAttribution<CalendarEvent>(modelBuilder, nameof(CalendarEvent.CreatedByUserId), nameof(CalendarEvent.UpdatedByUserId));
        DeclareUserAttribution<JournalEntry>(modelBuilder, nameof(JournalEntry.CreatedByUserId), nameof(JournalEntry.UpdatedByUserId));
        DeclareUserAttribution<JournalTask>(modelBuilder, nameof(JournalTask.CreatedByUserId), nameof(JournalTask.UpdatedByUserId));
        DeclareUserAttribution<Photo>(modelBuilder, nameof(Photo.CreatedByUserId), nameof(Photo.UpdatedByUserId));
        DeclareUserAttribution<PhotoAlbum>(modelBuilder, nameof(PhotoAlbum.CreatedByUserId), nameof(PhotoAlbum.UpdatedByUserId));
        DeclareUserAttribution<Book>(modelBuilder, nameof(Book.CreatedByUserId), nameof(Book.UpdatedByUserId));
        DeclareUserAttribution<Recipe>(modelBuilder, nameof(Recipe.CreatedByUserId), nameof(Recipe.UpdatedByUserId));
        // AI recipe import (issue #602 §4): who started, cancelled, deleted, edited, accepted or discarded.
        DeclareUserAttribution<RecipeImport>(modelBuilder, nameof(RecipeImport.RequestedByUserId), nameof(RecipeImport.CancelledByUserId), nameof(RecipeImport.DeletedByUserId));
        DeclareUserAttribution<NewsArticleExtraction>(modelBuilder, nameof(NewsArticleExtraction.RequestedByUserId));
        // AI full-article extraction (issue #605 §4.5): the consent record keeps the send and drops the name.
        DeclareUserAttribution<NewsAiExtractionTransfer>(modelBuilder, nameof(NewsAiExtractionTransfer.RequestedByUserId));
        DeclareUserAttribution<RecipeImportDraft>(modelBuilder, nameof(RecipeImportDraft.UpdatedByUserId), nameof(RecipeImportDraft.AcceptedByUserId), nameof(RecipeImportDraft.DiscardedByUserId));
        DeclareUserAttribution<RecurrencePattern>(modelBuilder, nameof(RecurrencePattern.CreatedByUserId), nameof(RecurrencePattern.UpdatedByUserId));
        DeclareUserAttribution<RecurrenceExclusion>(modelBuilder, nameof(RecurrenceExclusion.CreatedByUserId));

        DeclareUserAttribution<AccountFile>(modelBuilder, nameof(AccountFile.AttachedByUserId));
        DeclareUserAttribution<ContractFile>(modelBuilder, nameof(ContractFile.AttachedByUserId));
        DeclareUserAttribution<PropertyFile>(modelBuilder, nameof(PropertyFile.AttachedByUserId));
        DeclareUserAttribution<TransactionFile>(modelBuilder, nameof(TransactionFile.AttachedByUserId));
        DeclareUserAttribution<TaxStatementFile>(modelBuilder, nameof(TaxStatementFile.AttachedByUserId));
        DeclareUserAttribution<OwnedEvent>(modelBuilder, nameof(OwnedEvent.CreatedByUserId));
        DeclareUserAttribution<Contract>(modelBuilder, nameof(Contract.CreatedByUserId));

        DeclareUserAttribution<FileMetadata>(modelBuilder, nameof(Odyssey.Context.FileMetadata.UploadedByUserId));
        DeclareUserAttribution<FileAnalysisJob>(modelBuilder, nameof(FileAnalysisJob.RequestedByUserId));
        DeclareUserAttribution<FileAnalysisCandidateTransaction>(modelBuilder, nameof(FileAnalysisCandidateTransaction.ReviewedByUserId));

        // Exchange-rate sync (issue #349): who last changed a currency's sync, and who started a run.
        DeclareUserAttribution<ExchangeRateSyncCurrency>(modelBuilder, nameof(ExchangeRateSyncCurrency.UpdatedByUserId));

        // Background-job runs (issue #409 §4.4): who asked for a manual run — the exchange-rate sync's declaration, moved.
        DeclareUserAttribution<JobRun>(modelBuilder, nameof(JobRun.RequestedByUserId));

        // Instruments and their prices (issue #446): shared records that outlive their author.
        DeclareUserAttribution<Instrument>(modelBuilder, nameof(Instrument.CreatedByUserId), nameof(Instrument.UpdatedByUserId));
        DeclareUserAttribution<InstrumentPrice>(modelBuilder, nameof(InstrumentPrice.CreatedByUserId));
        DeclareUserAttribution<InstrumentPriceSourceBinding>(modelBuilder, nameof(InstrumentPriceSourceBinding.UpdatedByUserId));
    }

    /// <summary>
    /// Declares one or more user-attribution columns on <typeparamref name="TEntity"/> as
    /// navigation-less foreign keys to <c>AspNetUsers</c> that null out when the account is deleted.
    /// </summary>
    /// <remarks>
    /// A helper rather than dozens of hand-written declarations because the on-delete behaviour is
    /// the whole point of the block: one of them silently written as <c>Cascade</c> would delete a
    /// household's shared records the next time somebody removed a user, and a reviewer comparing
    /// a long run of near-identical statements is exactly who misses that.
    /// </remarks>
    private static void DeclareUserAttribution<TEntity>(
        ModelBuilder modelBuilder,
        params string[] attributionColumns)
        where TEntity : class
    {
        foreach (var column in attributionColumns)
        {
            modelBuilder.Entity<TEntity>()
                .HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(column)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }

    /// <summary>
    /// Declares <paramref name="currencyColumn"/> on <typeparamref name="TEntity"/> as a
    /// navigation-less <c>RESTRICT</c> foreign key to <c>Currencies.CurrencyCode</c> (issue #241).
    /// </summary>
    private static void ConfigureCurrencyReference<TEntity>(
        ModelBuilder modelBuilder,
        System.Linq.Expressions.Expression<Func<TEntity, object?>> currencyColumn)
        where TEntity : class
    {
        modelBuilder.Entity<TEntity>()
            .HasOne<Currency>()
            .WithMany()
            .HasForeignKey(currencyColumn)
            .HasPrincipalKey(currency => currency.CurrencyCode)
            .OnDelete(DeleteBehavior.Restrict);
    }

    // ── Finance ───────────────────────────────────────────────────────────────────────────────
    public DbSet<Account> Accounts { get; set; }
    public DbSet<Term> Terms { get; set; }
    public DbSet<AccountEstimate> AccountEstimates { get; set; }
    public DbSet<AccountSmartTag> AccountSmartTags { get; set; }
    public DbSet<Transaction> Transactions { get; set; }
    public DbSet<Budget> Budgets { get; set; }
    public DbSet<BudgetItem> BudgetItems { get; set; }
    public DbSet<TransactionTag> TransactionTags { get; set; }
    public DbSet<TransactionTagLink> TransactionTagLinks { get; set; }
    public DbSet<Currency> Currencies { get; set; }
    public DbSet<ExchangeRate> ExchangeRates { get; set; }
    public DbSet<ExchangeRateSyncCurrency> ExchangeRateSyncCurrencies { get; set; }
    public DbSet<ExchangeRateProviderSeries> ExchangeRateProviderSeries { get; set; }
    public DbSet<TransactionFile> TransactionFiles { get; set; }
    public DbSet<AccountFile> AccountFiles { get; set; }
    public DbSet<FileMetadata> FileMetadata { get; set; }
    public DbSet<FileAnalysisJob> FileAnalysisJobs { get; set; }
    public DbSet<FileAnalysisCandidateTransaction> FileAnalysisCandidateTransactions { get; set; }
    public DbSet<FileAnalysisCandidateTag> FileAnalysisCandidateTags { get; set; }
    public DbSet<TaxStatement> TaxStatements { get; set; }
    public DbSet<TaxStatementTag> TaxStatementTags { get; set; }
    public DbSet<TaxStatementFile> TaxStatementFiles { get; set; }
    public DbSet<Contract> Contracts { get; set; }
    public DbSet<ContractParty> ContractParties { get; set; }
    public DbSet<ContractFile> ContractFiles { get; set; }
    public DbSet<ContractEvent> ContractEvents { get; set; }
    public DbSet<ContractSmartTag> ContractSmartTags { get; set; }

    // ── Properties (issue #167) ───────────────────────────────────────────────────────────────
    public DbSet<Property> Properties { get; set; }
    public DbSet<RealEstateDetails> RealEstateDetails { get; set; }
    public DbSet<VehicleDetails> VehicleDetails { get; set; }
    public DbSet<PropertyEstimate> PropertyEstimates { get; set; }
    public DbSet<PropertySmartTag> PropertySmartTags { get; set; }
    public DbSet<PropertyFile> PropertyFiles { get; set; }
    public DbSet<PropertyEvent> PropertyEvents { get; set; }

    // ── Journal, tasks, photos, calendars and contacts ────────────────────────────────────────
    public DbSet<JournalEntry> JournalEntries { get; set; }
    public DbSet<JournalTag> JournalTags { get; set; }
    public DbSet<JournalEntryTag> JournalEntryTags { get; set; }
    public DbSet<JournalEntryContact> JournalEntryContacts { get; set; }
    public DbSet<JournalEntryPhoto> JournalEntryPhotos { get; set; }
    public DbSet<JournalEntryAttachment> JournalEntryAttachments { get; set; }
    public DbSet<JournalTask> JournalTasks { get; set; }
    public DbSet<JournalTaskTag> JournalTaskTags { get; set; }
    public DbSet<JournalTaskTagLink> JournalTaskTagLinks { get; set; }
    public DbSet<JournalTaskAttachment> JournalTaskAttachments { get; set; }

    // Photo Library (issue #321), merged in.
    public DbSet<Photo> Photos { get; set; }
    public DbSet<PhotoTag> PhotoTags { get; set; }
    public DbSet<PhotoTagLink> PhotoTagLinks { get; set; }
    public DbSet<PhotoPerson> PhotoPeople { get; set; }
    public DbSet<PhotoAlbum> PhotoAlbums { get; set; }
    public DbSet<PhotoAlbumItem> PhotoAlbumItems { get; set; }

    // Books (issue #527), a Library-module feature.
    public DbSet<Book> Books { get; set; }
    public DbSet<BookContributor> BookContributors { get; set; }
    public DbSet<BookImage> BookImages { get; set; }
    public DbSet<BookAttachment> BookAttachments { get; set; }
    public DbSet<BookTag> BookTags { get; set; }
    public DbSet<BookTagLink> BookTagLinks { get; set; }
    // Recipes (issue #525): shared household recipes, their ordered children, photo and file links, and tags.
    public DbSet<Recipe> Recipes { get; set; }
    public DbSet<RecipeIngredient> RecipeIngredients { get; set; }
    public DbSet<RecipeStep> RecipeSteps { get; set; }
    public DbSet<RecipePhoto> RecipePhotos { get; set; }
    public DbSet<RecipeAttachment> RecipeAttachments { get; set; }
    public DbSet<RecipeTag> RecipeTags { get; set; }
    public DbSet<RecipeTagLink> RecipeTagLinks { get; set; }

    // AI recipe import (issue #602): the household's imports, their sources and draft recipes.
    public DbSet<RecipeImport> RecipeImports { get; set; }
    public DbSet<RecipeImportSource> RecipeImportSources { get; set; }
    public DbSet<RecipeImportDraft> RecipeImportDrafts { get; set; }

    // Calendar (issue #330), merged in.
    public DbSet<Calendar> Calendars { get; set; }

    // Household locations (issue #350).
    public DbSet<Location> Locations { get; set; }

    // Weather (issue #348). The four history tables and the sites are append-only; WeatherDays is derived.
    public DbSet<WeatherPoint> WeatherPoints { get; set; }
    public DbSet<WeatherPointSite> WeatherPointSites { get; set; }
    public DbSet<WeatherPointSchedule> WeatherPointSchedules { get; set; }
    public DbSet<WeatherForecastRun> WeatherForecastRuns { get; set; }
    public DbSet<WeatherForecastStep> WeatherForecastSteps { get; set; }
    public DbSet<WeatherStation> WeatherStations { get; set; }
    public DbSet<WeatherObservationStation> WeatherObservationStations { get; set; }
    public DbSet<WeatherObservation> WeatherObservations { get; set; }
    public DbSet<WeatherDay> WeatherDays { get; set; }
    public DbSet<WeatherPointHistoryWindow> WeatherPointHistoryWindows { get; set; }
    public DbSet<WeatherObservationCoverage> WeatherObservationCoverages { get; set; }

    // Weather point feeds (issue #696). The three bulk tables reference the point with RESTRICT, like runs and days.
    public DbSet<WeatherFeedSchedule> WeatherFeedSchedules { get; set; }
    public DbSet<WeatherAlertArchiveMonth> WeatherAlertArchiveMonths { get; set; }
    public DbSet<WeatherAlert> WeatherAlerts { get; set; }
    public DbSet<WeatherAlertReference> WeatherAlertReferences { get; set; }
    public DbSet<WeatherAstronomyDay> WeatherAstronomyDays { get; set; }
    public DbSet<WeatherAirQualityStep> WeatherAirQualitySteps { get; set; }

    // Hourly measured history (issue #724). The hours reference the point with RESTRICT; the stations, candidates and
    // coverage cascade. The pause and the cap gate are the two weather tables not keyed on a point.
    public DbSet<WeatherObservationHour> WeatherObservationHours { get; set; }
    public DbSet<WeatherHourlyStation> WeatherHourlyStations { get; set; }
    public DbSet<WeatherHourlyStationCandidate> WeatherHourlyStationCandidates { get; set; }
    public DbSet<WeatherObservationHourCoverage> WeatherObservationHourCoverages { get; set; }
    public DbSet<WeatherProviderPause> WeatherProviderPauses { get; set; }
    public DbSet<WeatherCapGate> WeatherCapGates { get; set; }
    public DbSet<CalendarEvent> CalendarEvents { get; set; }
    public DbSet<RecurrencePattern> RecurrencePatterns { get; set; }
    public DbSet<RecurrenceExclusion> RecurrenceExclusions { get; set; }

    // Calendar event attachments (issue #521). CalendarLinkService is their only writer.
    public DbSet<CalendarEventAttachment> CalendarEventAttachments { get; set; }
    public DbSet<CalendarEventPhoto> CalendarEventPhotos { get; set; }
    public DbSet<RecurrencePatternAttachment> RecurrencePatternAttachments { get; set; }
    public DbSet<RecurrencePatternPhoto> RecurrencePatternPhotos { get; set; }

    // Contact aggregate (issue #325).
    public DbSet<Contact> Contacts { get; set; }
    public DbSet<PersonDetails> PersonDetails { get; set; }
    public DbSet<OrganizationDetails> OrganizationDetails { get; set; }
    public DbSet<ContactAlias> ContactAliases { get; set; }
    public DbSet<Address> Addresses { get; set; }
    public DbSet<EmailAddress> EmailAddresses { get; set; }
    public DbSet<PhoneNumber> PhoneNumbers { get; set; }

    // ── Identity, profiles, preferences, settings and legal ───────────────────────────────────
    // The seven sets from the former ApplicationContext; IdentityDbContext<ApplicationUser> supplies
    // Users, Roles, UserRoles, UserClaims, UserLogins, UserTokens and RoleClaims on top of these.
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();

    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();

    /// <summary>
    /// A user's one profile picture (issue #94). Deliberately NOT in the domain file store: the pair
    /// below shares no relationship with <see cref="FileMetadata"/> in either
    /// direction, which is what keeps a face out of reach of every <c>files.*</c> claim and out of the
    /// admin file export.
    /// </summary>
    public DbSet<UserProfileImage> UserProfileImages => Set<UserProfileImage>();

    /// <inheritdoc cref="UserProfileImages" />
    public DbSet<UserProfileImageBlob> UserProfileImageBlobs => Set<UserProfileImageBlob>();

    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    /// <summary>
    /// The filesystem object store (issue #346): the deploy-time volumes, the objects in them, the disk
    /// reconciliation's orphan sightings and the maintenance job's lease. See <see cref="StoredObject"/>.
    /// </summary>
    public DbSet<FileStorageVolume> FileStorageVolumes => Set<FileStorageVolume>();

    /// <inheritdoc cref="FileStorageVolumes" />
    public DbSet<StoredObject> StoredObjects => Set<StoredObject>();

    /// <inheritdoc cref="FileStorageVolumes" />
    public DbSet<FileStorageOrphanSighting> FileStorageOrphanSightings => Set<FileStorageOrphanSighting>();

    /// <inheritdoc cref="FileStorageVolumes" />
    public DbSet<FileStorageMaintenanceLease> FileStorageMaintenanceLeases => Set<FileStorageMaintenanceLease>();

    /// <inheritdoc cref="FileStorageVolumes" />
    public DbSet<FileStorageWorkerVerdict> FileStorageWorkerVerdicts => Set<FileStorageWorkerVerdict>();

    /// <summary>
    /// Photo thumbnails (issue #362): the renditions, the durable job queue, the bucket counter, the breaker's
    /// incidents and the workers' heartbeats. Derived data, out of scope for every export.
    /// </summary>
    public DbSet<PhotoThumbnail> PhotoThumbnails => Set<PhotoThumbnail>();

    /// <inheritdoc cref="PhotoThumbnails" />
    public DbSet<PhotoThumbnailJobEntry> PhotoThumbnailJobs => Set<PhotoThumbnailJobEntry>();

    /// <inheritdoc cref="PhotoThumbnails" />
    public DbSet<PhotoThumbnailBucket> PhotoThumbnailBuckets => Set<PhotoThumbnailBucket>();

    /// <inheritdoc cref="PhotoThumbnails" />
    public DbSet<PhotoThumbnailIncident> PhotoThumbnailIncidents => Set<PhotoThumbnailIncident>();

    /// <inheritdoc cref="PhotoThumbnails" />
    public DbSet<PhotoThumbnailWorkerHeartbeat> PhotoThumbnailWorkerHeartbeats => Set<PhotoThumbnailWorkerHeartbeat>();

    /// <summary>
    /// Photo originals on the object store (issue #428): the per-year bucket counter. The originals themselves are <see cref="StoredObjects"/> named by <c>Photo.StoredObjectId</c>.
    /// </summary>
    public DbSet<PhotoOriginalBucket> PhotoOriginalBuckets => Set<PhotoOriginalBucket>();


    /// <summary>
    /// Files on the object store (issue #448): the per-feature bucket counter. The files themselves are <see cref="StoredObjects"/> named by one of <see cref="Odyssey.Context.FileMetadata"/>'s
    /// three stored-object columns.
    /// </summary>
    public DbSet<StoredFileBucket> StoredFileBuckets => Set<StoredFileBucket>();

    /// <summary>
    /// The background-job run log (issue #409): one TPH table for every job's runs, bursts and held periods, and
    /// each process's last tick per job. Operational, out of scope for every export. Reach a job's own rows with
    /// <c>Set&lt;TRun&gt;()</c>.
    /// </summary>
    public DbSet<JobRun> JobRuns => Set<JobRun>();

    /// <inheritdoc cref="JobRuns" />
    public DbSet<JobHeartbeat> JobHeartbeats => Set<JobHeartbeat>();

    // ── Instrument prices (issue #446) ─────────────────────────────────────────────────────────
    public DbSet<Instrument> Instruments => Set<Instrument>();
    public DbSet<InstrumentPrice> InstrumentPrices => Set<InstrumentPrice>();
    public DbSet<InstrumentPriceSourceBinding> InstrumentPriceSourceBindings => Set<InstrumentPriceSourceBinding>();
    public DbSet<InstrumentPriceSourceState> InstrumentPriceSourceStates => Set<InstrumentPriceSourceState>();

    // ── News reader (issue #470) ───────────────────────────────────────────────────────────────
    // Shared household data with no user ids. Articles' bodies, sources and images are files on the NewsArticles
    // storage feature; NewsArticleFiles is its one referencing table.
    public DbSet<NewsFeed> NewsFeeds => Set<NewsFeed>();
    public DbSet<NewsFeedFetchState> NewsFeedFetchStates => Set<NewsFeedFetchState>();
    public DbSet<NewsFeedCounter> NewsFeedCounters => Set<NewsFeedCounter>();
    public DbSet<NewsStorageTotal> NewsStorageTotals => Set<NewsStorageTotal>();
    public DbSet<NewsFeedBucket> NewsFeedBuckets => Set<NewsFeedBucket>();
    public DbSet<NewsHostThrottle> NewsHostThrottle => Set<NewsHostThrottle>();
    public DbSet<NewsArticle> NewsArticles => Set<NewsArticle>();
    public DbSet<NewsArticleIdentity> NewsArticleIdentities => Set<NewsArticleIdentity>();
    public DbSet<NewsArticleRevision> NewsArticleRevisions => Set<NewsArticleRevision>();
    public DbSet<NewsArticleFile> NewsArticleFiles => Set<NewsArticleFile>();
    public DbSet<NewsArticleImage> NewsArticleImages => Set<NewsArticleImage>();
    public DbSet<NewsTag> NewsTags => Set<NewsTag>();
    public DbSet<NewsFeedTag> NewsFeedTags => Set<NewsFeedTag>();
    public DbSet<NewsArticleTag> NewsArticleTags => Set<NewsArticleTag>();
    public DbSet<NewsFeedCrashEvent> NewsFeedCrashEvents => Set<NewsFeedCrashEvent>();
    public DbSet<NewsArticleExtraction> NewsArticleExtractions => Set<NewsArticleExtraction>();

    public DbSet<NewsAiExtractionTransfer> NewsAiExtractionTransfers => Set<NewsAiExtractionTransfer>();

    public DbSet<NewsAiExtractionUsage> NewsAiExtractionUsage => Set<NewsAiExtractionUsage>();

    /// <summary>A feed's one uploaded image (issue #647); its bytes are on the NewsFeedCustomImages storage feature.</summary>
    public DbSet<NewsFeedCustomImage> NewsFeedCustomImages => Set<NewsFeedCustomImage>();

    // ── Podcasts (issue #556) ───────────────────────────────────────────────────────────────────
    // A podcast is a news feed of kind Podcast; an episode extends its NewsArticle 1:1. Audio and artwork are files on
    // the PodcastAudio and PodcastArtwork storage features.
    public DbSet<PodcastFeedDetails> PodcastFeedDetails => Set<PodcastFeedDetails>();
    public DbSet<PodcastEpisode> PodcastEpisodes => Set<PodcastEpisode>();
    public DbSet<PodcastEpisodeAudio> PodcastEpisodeAudio => Set<PodcastEpisodeAudio>();
    public DbSet<PodcastChapter> PodcastChapters => Set<PodcastChapter>();
    public DbSet<PodcastArtwork> PodcastArtwork => Set<PodcastArtwork>();
    public DbSet<PodcastArtworkFile> PodcastArtworkFiles => Set<PodcastArtworkFile>();
    public DbSet<PodcastArtworkIncident> PodcastArtworkIncidents => Set<PodcastArtworkIncident>();

    /// <summary>
    /// Encrypted secret settings (issue #444). A deliberately SEPARATE set from
    /// <see cref="SystemSettings"/>: every enumeration of that one projects onto the read DTO, so
    /// ciphertext sharing the table would ride along on the wire unless somebody remembered a filter.
    /// It carries no <c>HasData</c> seed and no compiled default — an absent row is a secret's correct
    /// initial state, and that is the one place CLAUDE.md's "adding a setting" recipe does not apply.
    /// </summary>
    public DbSet<Secrets.SystemSettingSecret> SystemSettingSecrets => Set<Secrets.SystemSettingSecret>();

    public DbSet<LicenseAcceptance> LicenseAcceptances => Set<LicenseAcceptance>();

    public DbSet<TermsOfServiceVersion> TermsOfServiceVersions => Set<TermsOfServiceVersion>();

    public DbSet<TermsOfServiceAcceptance> TermsOfServiceAcceptances => Set<TermsOfServiceAcceptance>();
}
