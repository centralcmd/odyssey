using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Edit file dialog (design system · EditFileDialog, issue #794): every state it can be in, what it refuses before a
/// request is sent, where a refusal lands, and where focus goes.
/// </summary>
public class OdsFilesEditDialogTests
{
    static OdsFilesEditDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid FileId = Guid.Parse("51515151-0000-0000-0000-000000000001");
    private static readonly Guid IssuerId = Guid.Parse("51515151-0000-0000-0000-000000000002");

    private static readonly OdsFileEdit Stored = new()
    {
        Name = "policy.pdf",
        Description = "Home insurance",
        FileType = nameof(FileType.InsurancePolicy),
        ValidFrom = new DateTime(2026, 1, 1),
        ValidTo = new DateTime(2026, 12, 31),
        IssuedAt = new DateTime(2025, 12, 1),
        IssuedBy = IssuerId.ToString(),
    };

    private sealed record Harness(BunitContext Context, IRenderedComponent<DialogHost> Host, FakeFileDetailsEditor Editor)
    {
        public string Markup => Host.Markup;

        public List<FileMetadataResponse> Saved => Host.Instance.Saved;

        public bool IsOpen => Host.Instance.IsOpen;

        public void Submit() => Button("Save changes").Click();

        public AngleSharp.Dom.IElement Button(string label) =>
            Host.FindAll("button").Single(b => b.TextContent.Contains(label, StringComparison.Ordinal));

        public OdsDateField Date(string label) =>
            Host.FindComponents<OdsDateField>().Single(f => f.Instance.Label == label).Instance;

        public OdsField Name => Host.FindComponents<OdsField>().Single(f => f.Instance.Label == "File name").Instance;

        public OdsFileTypeSelect Type => Host.FindComponent<OdsFileTypeSelect>().Instance;

        public Task Set(Func<Task> change) => Host.InvokeAsync(change);

        /// <summary>The ids handed to <c>odsFocusById</c>, in order.</summary>
        public IReadOnlyList<string> Focused =>
            [.. Context.JSInterop.Invocations["odsFocusById"].Select(i => (string)i.Arguments[0]!)];
    }

    private static Harness Render(FakeFileDetailsEditor? editor = null, OdsFileEdit? file = null)
    {
        editor ??= new FakeFileDetailsEditor { OnLoad = () => new OdsFileLoad(file ?? Stored) };
        if (editor.Contacts.Count == 0)
        {
            editor.Contacts = [FileDetailsTestServices.Contact(IssuerId, "Gjensidige")];
        }

        var ctx = FileDetailsTestServices.NewContext();
        return new Harness(ctx, ctx.Render<DialogHost>(p => p.Add(h => h.Editor, editor)), editor);
    }

    private static OdsFileSaveResult Accepted(OdsFileEdit edit) =>
        new() { Saved = FileDetailsTestServices.Metadata(FileId, edit.Name) };

    [Fact]
    public void It_opens_on_the_file_read_fresh_and_says_the_edit_reaches_every_use()
    {
        var h = Render();

        Assert.Equal(1, h.Editor.Loads);
        Assert.Equal("policy.pdf", h.Name.Value);
        Assert.Equal(nameof(FileType.InsurancePolicy), h.Type.Value);
        Assert.Equal(new DateTime(2026, 12, 31), h.Date("Valid to").Value);
        Assert.Contains("Changes are saved right away and show everywhere this file is used.", h.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task While_the_file_loads_it_announces_so_and_cannot_be_submitted()
    {
        var gate = new TaskCompletionSource();
        var h = Render(new FakeFileDetailsEditor { Gate = gate.Task, OnLoad = () => new OdsFileLoad(Stored) });

        Assert.Contains("Loading file details", h.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(h.Host.FindAll(".odc-editfile-skel[aria-hidden=true]"));
        Assert.Empty(h.Host.FindComponents<OdsFileTypeSelect>());
        Assert.True(h.Button("Save changes").HasAttribute("disabled"));

        await h.Host.InvokeAsync(gate.SetResult);

        h.Host.WaitForAssertion(() => Assert.Single(h.Host.FindComponents<OdsFileTypeSelect>()));
        Assert.DoesNotContain("Loading file details", h.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_read_offers_a_retry_that_recovers()
    {
        var fail = true;
        var h = Render(new FakeFileDetailsEditor { OnLoad = () => fail ? new OdsFileLoad(null) : new OdsFileLoad(Stored) });

        Assert.Contains("Couldn’t load this file’s details.", h.Host.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.True(h.Button("Save changes").HasAttribute("disabled"));

        var opened = h.Context.JSInterop.Invocations["odsFocusDialog"].Count;
        fail = false;
        h.Button("Try again").Click();

        h.Host.WaitForAssertion(() => Assert.Equal("policy.pdf", h.Name.Value));
        Assert.Empty(h.Host.FindAll("[role=alert]"));
        Assert.Equal(opened + 1, h.Context.JSInterop.Invocations["odsFocusDialog"].Count);
    }

    /// <summary>A deleted file leaves only Close; the message takes focus and closing reports it once.</summary>
    [Fact]
    public void A_file_that_is_gone_leaves_only_close_and_is_reported_once()
    {
        var h = Render(new FakeFileDetailsEditor { OnLoad = () => new OdsFileLoad(null, Missing: true) });

        Assert.Contains("This file no longer exists.", h.Host.Find(".odc-editfile-top[tabindex='-1']").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain(h.Host.FindAll("button"), b => b.TextContent.Contains("Save changes", StringComparison.Ordinal));
        Assert.EndsWith("-missing", Assert.Single(h.Focused), StringComparison.Ordinal);

        h.Host.FindAll(".ods-modal-foot button").Single().Click();

        Assert.Equal(1, h.Host.Instance.MissingCount);
        Assert.False(h.IsOpen);
    }

    [Fact]
    public void Nothing_changed_closes_without_a_request()
    {
        var h = Render();

        h.Submit();

        h.Host.WaitForAssertion(() => Assert.False(h.IsOpen));
        Assert.Empty(h.Editor.Saves);
        Assert.Empty(h.Saved);
    }

    [Fact]
    public async Task A_save_sends_every_field_trimmed_and_closes()
    {
        var h = Render();
        h.Editor.OnSave = Accepted;

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("  policy-2026.pdf "));
        await h.Set(() => h.Type.ValueChanged.InvokeAsync(nameof(FileType.Signed)));
        await h.Set(() => h.Date("Valid to").ValueChanged.InvokeAsync(new DateTime(2147, 1, 1)));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.False(h.IsOpen));
        Assert.Equal(Stored with { Name = "policy-2026.pdf", FileType = nameof(FileType.Signed), ValidTo = new DateTime(2147, 1, 1) },
            Assert.Single(h.Editor.Saves));
        Assert.Single(h.Saved);
    }

    [Fact]
    public async Task Every_problem_is_said_on_its_own_field_and_the_first_one_takes_focus()
    {
        var h = Render();
        await h.Set(() => h.Name.ValueChanged.InvokeAsync("   "));
        await h.Set(() => h.Type.ValueChanged.InvokeAsync(string.Empty));
        await h.Set(() => h.Date("Valid from").ValueChanged.InvokeAsync(new DateTime(2027, 1, 1)));
        await h.Set(() => h.Date("Issued").ValueChanged.InvokeAsync(new DateTime(202, 1, 1)));

        h.Submit();

        Assert.Equal("File name is required.", h.Name.Error);
        Assert.Equal("Pick the document type.", h.Type.Error);
        Assert.Equal("“Valid to” can’t be before “Valid from”.", h.Date("Valid to").Error);
        Assert.Equal("Enter a year between 1000 and 9999.", h.Date("Issued").Error);
        Assert.EndsWith("-Name", h.Focused[^1], StringComparison.Ordinal);
        Assert.Empty(h.Editor.Saves);
        Assert.True(h.IsOpen);

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        Assert.Null(h.Name.Error);
    }

    [Fact]
    public async Task A_field_error_from_the_server_lands_on_its_field()
    {
        var h = Render();
        h.Editor.OnSave = _ => new OdsFileSaveResult
        {
            FieldErrors = new Dictionary<OdsFileField, string> { [OdsFileField.ValidTo] = "Out of range." },
        };

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.Equal("Out of range.", h.Date("Valid to").Error));
        Assert.EndsWith("-ValidTo", h.Focused[^1], StringComparison.Ordinal);
        Assert.Empty(h.Host.FindAll(".odc-editfile-top"));
        Assert.True(h.IsOpen);
        Assert.Equal("x.pdf", h.Name.Value);
    }

    /// <summary>A refusal that names no field is said at the top; what was typed stays, and a second try is possible.</summary>
    [Fact]
    public async Task A_refusal_without_a_field_is_said_at_the_top()
    {
        var h = Render();
        h.Editor.OnSave = _ => new OdsFileSaveResult { Message = "You don’t have permission to edit this file." };

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.Contains("You don’t have permission to edit this file.",
            h.Host.Find(".odc-editfile-top[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal("x.pdf", h.Name.Value);
        Assert.False(h.Button("Save changes").HasAttribute("disabled"));
    }

    [Fact]
    public async Task A_file_deleted_during_the_edit_ends_in_the_missing_state()
    {
        var h = Render();
        h.Editor.OnSave = _ => new OdsFileSaveResult { Missing = true };

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.Contains("This file no longer exists.", h.Markup, StringComparison.Ordinal));
        Assert.Empty(h.Host.FindComponents<OdsFileTypeSelect>());
    }

    [Fact]
    public async Task While_saving_a_second_submit_sends_nothing()
    {
        var h = Render();
        h.Editor.OnSave = Accepted;
        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        var gate = new TaskCompletionSource();
        h.Editor.Gate = gate.Task;

        h.Submit();
        h.Host.WaitForAssertion(() => Assert.Contains("Saving…", h.Markup, StringComparison.Ordinal));
        h.Host.FindAll(".ods-modal-foot button").Last().Click();

        await h.Host.InvokeAsync(gate.SetResult);
        h.Host.WaitForAssertion(() => Assert.False(h.IsOpen));
        Assert.Single(h.Editor.Saves);
    }

    // ── The issuer ──────────────────────────────────────────────────────────────

    /// <summary>Whoever can't see the issuer is told so, and a save sends it back as read rather than clearing it.</summary>
    [Theory]
    [InlineData(OdsContactsState.Withheld, true, "Issued by: contact hidden. Saving keeps it.")]
    [InlineData(OdsContactsState.Failed, true, "Contacts couldn’t be loaded. Saving keeps the issuer.")]
    [InlineData(OdsContactsState.Withheld, false, "Issued by: not set.")]
    public async Task Without_readable_contacts_the_issuer_is_a_sentence_and_is_kept(OdsContactsState state, bool issued, string sentence)
    {
        var file = issued ? Stored : Stored with { IssuedBy = null };
        var h = Render(new FakeFileDetailsEditor { ContactsState = state, OnLoad = () => new OdsFileLoad(file), OnSave = Accepted });

        Assert.Empty(h.Host.FindComponents<OdsContactSelect>());
        Assert.Equal(sentence, h.Host.Find(".odc-editfile-issuer").TextContent.Trim());

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.Equal(file.IssuedBy, Assert.Single(h.Editor.Saves).IssuedBy));
    }

    /// <summary>
    /// The stored issuer was deleted and the caller can't pick another: the dialog takes over the current one, says why
    /// at the top, and keeps the rest of the edit.
    /// </summary>
    [Fact]
    public async Task A_refused_hidden_issuer_is_read_again_and_said_at_the_top()
    {
        var h = Render(new FakeFileDetailsEditor
        {
            ContactsState = OdsContactsState.Withheld,
            OnLoad = () => new OdsFileLoad(Stored),
            OnSave = _ => new OdsFileSaveResult
            {
                FieldErrors = new Dictionary<OdsFileField, string> { [OdsFileField.IssuedBy] = "The contact no longer exists." },
                Reread = Stored with { IssuedBy = null },
            },
        });

        await h.Set(() => h.Name.ValueChanged.InvokeAsync("x.pdf"));
        h.Submit();

        h.Host.WaitForAssertion(() => Assert.Contains("The contact no longer exists.",
            h.Host.Find(".odc-editfile-top").TextContent, StringComparison.Ordinal));
        Assert.Equal("Issued by: not set.", h.Host.Find(".odc-editfile-issuer").TextContent.Trim());
        Assert.Equal("x.pdf", h.Name.Value);
    }

    [Fact]
    public async Task A_contact_whose_create_failed_leaves_the_field_with_its_reason()
    {
        var h = Render();
        var issuer = h.Host.FindComponent<OdsContactSelect>();
        await h.Set(() => issuer.Instance.ValueChanged.InvokeAsync("tmp-1"));

        h.Editor.FailedContact = new OdsFailedContact("tmp-1", "“Acme” couldn’t be added.");
        await h.Host.InvokeAsync(h.Editor.RaiseChanged);

        h.Host.WaitForAssertion(() => Assert.Equal("“Acme” couldn’t be added.", h.Host.FindComponent<OdsContactSelect>().Instance.Error));
        Assert.True(string.IsNullOrEmpty(h.Host.FindComponent<OdsContactSelect>().Instance.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_picker_offers_a_new_contact_only_to_whoever_may_create_one(bool canCreate)
    {
        var h = Render(new FakeFileDetailsEditor
        {
            OnLoad = () => new OdsFileLoad(Stored),
            CreateContact = canCreate ? (_, _) => null : null,
        });

        Assert.Equal(canCreate, h.Host.FindComponent<OdsContactSelect>().Instance.AllowCreate);
    }

    /// <summary>The dialog beside its providers: its body teleports, so all sit in one render tree.</summary>
    public sealed class DialogHost : ComponentBase
    {
        [Parameter] public IFileDetailsEditor Editor { get; set; } = default!;

        public bool IsOpen { get; private set; } = true;

        public int MissingCount { get; private set; }

        public List<FileMetadataResponse> Saved { get; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsFilesEditDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsFilesEditDialog.Editor), Editor);
            builder.AddComponentParameter(4, nameof(OdsFilesEditDialog.FileId), FileId);
            builder.AddComponentParameter(5, nameof(OdsFilesEditDialog.FileName), "policy.pdf");
            builder.AddComponentParameter(6, nameof(OdsFilesEditDialog.Open), IsOpen);
            builder.AddComponentParameter(7, nameof(OdsFilesEditDialog.OpenChanged), EventCallback.Factory.Create<bool>(this, open => IsOpen = open));
            builder.AddComponentParameter(8, nameof(OdsFilesEditDialog.OnSaved), EventCallback.Factory.Create<FileMetadataResponse>(this, Saved.Add));
            builder.AddComponentParameter(9, nameof(OdsFilesEditDialog.OnMissing), EventCallback.Factory.Create(this, () => MissingCount++));
            builder.CloseComponent();
        }
    }
}
