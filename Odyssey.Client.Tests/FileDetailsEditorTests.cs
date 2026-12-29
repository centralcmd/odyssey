using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The service behind every Edit file dialog (issue #794): who may edit, what a save sends, and how each refusal of the
/// server reaches the dialog.
/// </summary>
public sealed class FileDetailsEditorTests : IAsyncDisposable
{
    private static readonly Guid FileId = Guid.Parse("53535353-0000-0000-0000-000000000001");
    private static readonly Guid IssuerId = Guid.Parse("53535353-0000-0000-0000-000000000002");

    private static readonly OdsFileEdit Read = new()
    {
        Name = "deed.pdf",
        Description = "Land registry copy",
        FileType = nameof(FileType.Deed),
        ValidFrom = new DateTime(2026, 1, 1),
        IssuedBy = IssuerId.ToString(),
    };

    private readonly BunitContext ctx = FileDetailsTestServices.NewContext();
    private readonly Mock<IFilesApiClient> files = new();
    private readonly Mock<IReferenceDataCache> contacts = FileDetailsTestServices.ReferenceData(FileDetailsTestServices.Contact(IssuerId, "Kartverket"));
    private readonly Mock<IContactQuickCreate> creator = FileDetailsTestServices.ContactCreator();

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    private IFileDetailsEditor Editor(params string[] permissions)
    {
        ctx.Services.AddSingleton(files.Object);
        ctx.Services.AddSingleton(contacts.Object);
        ctx.Services.AddSingleton(creator.Object);
        ctx.Services.AddSingleton(FileDetailsTestServices.SignedInWith(permissions));
        ctx.Services.AddFileDetails();
        return ctx.Services.GetRequiredService<IFileDetailsEditor>();
    }

    private Task<IFileDetailsEditor> EditorWithContactsAsync() => ReadyAsync(
        PermissionClaims.FilesRead, PermissionClaims.FilesUpdate, PermissionClaims.ContactsRead, PermissionClaims.ContactsCreate);

    private async Task<IFileDetailsEditor> ReadyAsync(params string[] permissions)
    {
        var editor = Editor(permissions);
        await editor.LoadContactsAsync();
        return editor;
    }

    private FileDetails? sent;

    private void UpdateReturns(ApiResult<FileMetadataResponse> result) =>
        files.Setup(f => f.UpdateMetadataAsync(FileId, It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, string? _, string _, FileDetails? d, CancellationToken _) => sent = d)
            .ReturnsAsync(result);

    private static ApiResult<FileMetadataResponse> Stored(Guid? issuedBy = null)
    {
        var file = FileDetailsTestServices.Metadata(FileId, "deed-2026.pdf", FileType.Deed);
        file.IssuedBy = issuedBy;
        return ApiResult<FileMetadataResponse>.Success(file, HttpStatusCode.OK);
    }

    private static ApiResult<FileMetadataResponse> Refused(HttpStatusCode status, ApiProblem? problem = null) =>
        ApiResult<FileMetadataResponse>.Failure(status, problem ?? new ApiProblem { Detail = "server detail" });

    private static ApiProblem Fields(string key, string message) =>
        new() { Errors = new Dictionary<string, string[]> { [key] = [message] } };

    // ── Claims ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task Edit_needs_files_update_and_files_read_and_nothing_else(bool update, bool read, bool canEdit)
    {
        string?[] claims = [update ? PermissionClaims.FilesUpdate : null, read ? PermissionClaims.FilesRead : null];
        var editor = Editor([.. claims.OfType<string>()]);

        await editor.InitializeAsync();

        Assert.Equal(canEdit, editor.CanEdit);
    }

    [Fact]
    public async Task Contacts_are_never_requested_without_contacts_read()
    {
        var editor = await ReadyAsync(PermissionClaims.FilesRead, PermissionClaims.ContactsCreate);

        Assert.Equal(OdsContactsState.Withheld, editor.ContactsState);
        Assert.Null(editor.CreateContact);
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_contact_read_is_a_state_without_a_toast_and_is_tried_again()
    {
        contacts.Setup(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceDataLoad<ExistingContact>([], true));
        var editor = await EditorWithContactsAsync();

        Assert.Equal(OdsContactsState.Failed, editor.ContactsState);
        Assert.Empty(FileDetailsTestServices.Toasts(ctx));

        await editor.LoadContactsAsync();
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Adding_a_contact_needs_contacts_create(bool create)
    {
        string?[] claims = [PermissionClaims.FilesRead, PermissionClaims.FilesUpdate, PermissionClaims.ContactsRead, create ? PermissionClaims.ContactsCreate : null];
        var editor = await ReadyAsync([.. claims.OfType<string>()]);

        Assert.Equal(OdsContactsState.Ready, editor.ContactsState);
        Assert.Equal(create, editor.CreateContact is not null);
    }

    /// <summary>An issuer another surface just created is not in the contacts this one read earlier.</summary>
    [Fact]
    public async Task An_unknown_issuer_from_another_surface_reads_the_contacts_again()
    {
        var editor = await EditorWithContactsAsync();
        var feed = ctx.Services.GetRequiredService<FileUpdateFeed>();
        void Listen(FileMetadataResponse _)
        {
        }

        editor.FileUpdated += Listen;
        feed.Publish(Stored(Guid.NewGuid()).Value!);
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));

        editor.FileUpdated -= Listen;
        feed.Publish(Stored(Guid.NewGuid()).Value!);
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ── Reading ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task A_read_tells_a_deleted_file_from_one_worth_trying_again(HttpStatusCode status, bool missing)
    {
        files.Setup(f => f.ReadMetadataAsync(FileId, It.IsAny<CancellationToken>())).ReturnsAsync(Refused(status));

        var load = await Editor().LoadAsync(FileId);

        Assert.Null(load.File);
        Assert.Equal(missing, load.Missing);
    }

    // ── Saving ──────────────────────────────────────────────────────────────────

    /// <summary>A rename leaves the details out, so it neither writes old values back nor fails on them.</summary>
    [Fact]
    public async Task A_rename_sends_no_details_and_keeps_the_description()
    {
        UpdateReturns(Stored());
        var editor = await EditorWithContactsAsync();

        var result = await editor.SaveAsync(FileId, Read, Read with { Name = "deed-2026.pdf" });

        Assert.NotNull(result.Saved);
        Assert.Null(sent);
        files.Verify(f => f.UpdateMetadataAsync(FileId, "Land registry copy", "deed-2026.pdf", null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_changed_detail_sends_all_five()
    {
        UpdateReturns(Stored());
        var editor = await EditorWithContactsAsync();

        await editor.SaveAsync(FileId, Read, Read with { FileType = nameof(FileType.Valuation) });

        Assert.Equal(new FileDetails { FileType = FileType.Valuation, ValidFrom = new DateTime(2026, 1, 1), IssuedBy = IssuerId }, sent);
    }

    /// <summary>One success toast, and every holder of a copy hears of the save.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_save_toasts_when_asked_to_and_always_reaches_the_other_surfaces(bool toast)
    {
        UpdateReturns(Stored());
        var editor = await EditorWithContactsAsync();
        editor.ToastOnSave = toast;
        var heard = new List<FileMetadataResponse>();
        ctx.Services.GetRequiredService<IFileDetailsEditor>().FileUpdated += heard.Add;

        await editor.SaveAsync(FileId, Read, Read with { Name = "deed-2026.pdf" });

        Assert.Equal("deed-2026.pdf", Assert.Single(heard).FileName);
        Assert.Equal(toast ? [FileDetailsEditor.SavedText] : [], FileDetailsTestServices.Toasts(ctx));
    }

    /// <summary>A contact made in the picker is stored under its real id, and the list is read again so the row names it.</summary>
    [Fact]
    public async Task A_new_contact_is_sent_by_its_real_id()
    {
        var real = Guid.NewGuid();
        creator.Setup(c => c.Resolve("tmp-1")).Returns(real.ToString());
        UpdateReturns(Stored(real));
        var editor = await EditorWithContactsAsync();

        await editor.SaveAsync(FileId, Read, Read with { IssuedBy = "tmp-1" });

        Assert.Equal(real, sent!.IssuedBy);
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task A_contact_whose_create_failed_stops_the_save()
    {
        creator.Setup(c => c.Resolve("tmp-1")).Returns((string?)null);
        var editor = await EditorWithContactsAsync();
        creator.Object.OnCreateFailedInPlace!("tmp-1", "“Acme” couldn’t be added.");

        var result = await editor.SaveAsync(FileId, Read, Read with { IssuedBy = "tmp-1" });

        Assert.Equal("“Acme” couldn’t be added.", result.FieldErrors[OdsFileField.IssuedBy]);
        files.Verify(f => f.UpdateMetadataAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Refusals ────────────────────────────────────────────────────────────────

    /// <summary>No failure toasts: the dialog is open and says it itself.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "You don’t have permission to edit this file.")]
    [InlineData(HttpStatusCode.InternalServerError, "Couldn’t save your changes. Try again.")]
    [InlineData(HttpStatusCode.BadRequest, "server detail")]
    public async Task A_refusal_is_a_message_for_the_dialog(HttpStatusCode status, string message)
    {
        UpdateReturns(Refused(status));
        var editor = await EditorWithContactsAsync();

        var result = await editor.SaveAsync(FileId, Read, Read with { Name = "x.pdf" });

        Assert.Null(result.Saved);
        Assert.Equal(message, result.Message);
        Assert.Empty(FileDetailsTestServices.Toasts(ctx));
    }

    [Fact]
    public async Task A_deleted_file_is_reported_as_missing()
    {
        UpdateReturns(Refused(HttpStatusCode.NotFound));

        Assert.True((await (await EditorWithContactsAsync()).SaveAsync(FileId, Read, Read with { Name = "x.pdf" })).Missing);
    }

    [Theory]
    [InlineData("ValidTo", OdsFileField.ValidTo)]
    [InlineData("Details.FileType", OdsFileField.FileType)]
    [InlineData("details.issuedAt", OdsFileField.IssuedAt)]
    [InlineData("FileName", OdsFileField.Name)]
    public async Task A_field_error_is_joined_to_its_field(string key, OdsFileField field)
    {
        UpdateReturns(Refused(HttpStatusCode.BadRequest, Fields(key, "Wrong.")));

        var result = await (await EditorWithContactsAsync()).SaveAsync(FileId, Read, Read with { Name = "x.pdf" });

        Assert.Equal("Wrong.", Assert.Single(result.FieldErrors, e => e.Key == field).Value);
    }

    [Fact]
    public async Task A_deleted_issuer_reads_the_contacts_again_for_whoever_can_pick_another()
    {
        UpdateReturns(Refused(HttpStatusCode.BadRequest, Fields("IssuedBy", "No such contact.")));
        var editor = await EditorWithContactsAsync();

        var result = await editor.SaveAsync(FileId, Read, Read with { FileType = nameof(FileType.Tax) });

        Assert.Null(result.Reread);
        contacts.Verify(c => c.InvalidateContacts(), Times.Once);
        contacts.Verify(c => c.ContactsLoadAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task A_deleted_issuer_is_replaced_by_the_stored_one_for_whoever_cannot()
    {
        UpdateReturns(Refused(HttpStatusCode.BadRequest, Fields("IssuedBy", "No such contact.")));
        files.Setup(f => f.ReadMetadataAsync(FileId, It.IsAny<CancellationToken>())).ReturnsAsync(Stored());
        var editor = await ReadyAsync(PermissionClaims.FilesRead, PermissionClaims.FilesUpdate);

        var result = await editor.SaveAsync(FileId, Read, Read with { FileType = nameof(FileType.Tax) });

        Assert.NotNull(result.Reread);
        Assert.Null(result.Reread!.IssuedBy);
    }
}
