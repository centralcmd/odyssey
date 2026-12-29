using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>What a files surface needs in a component test: the details editor, its feed, and quiet stand-ins.</summary>
internal static class FileDetailsTestServices
{
    /// <summary>
    /// Registers the real <see cref="FileDetailsEditor"/> and its feed. Whatever it needs that the test did not register
    /// itself is a stand-in, so call this last.
    /// </summary>
    public static IServiceCollection AddFileDetails(this IServiceCollection services, params ExistingContact[] contacts)
    {
        services.TryAddScoped<FileUpdateFeed>();
        services.TryAddTransient<IFileDetailsEditor, FileDetailsEditor>();
        services.TryAddSingleton(Mock.Of<IFilesApiClient>());
        services.TryAddSingleton(ReferenceData(contacts).Object);
        services.TryAddSingleton(ContactCreator().Object);
        // bUnit registers a placeholder that throws, so "nothing registered" is not what tells.
        if (services.LastOrDefault(d => d.ServiceType == typeof(AuthenticationStateProvider)) is not { } auth
            || auth.ImplementationType?.Assembly == typeof(BunitContext).Assembly
            || auth.ImplementationInstance?.GetType().Assembly == typeof(BunitContext).Assembly)
        {
            services.AddSingleton(SignedInWith());
        }

        return services;
    }

    public static Mock<IReferenceDataCache> ReferenceData(params ExistingContact[] contacts)
    {
        var cache = new Mock<IReferenceDataCache>();
        cache.Setup(r => r.ContactsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(contacts);
        cache.Setup(r => r.ContactsLoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceDataLoad<ExistingContact>(contacts, false));
        return cache;
    }

    public static Mock<IContactQuickCreate> ContactCreator()
    {
        var creator = new Mock<IContactQuickCreate>();
        creator.SetupAllProperties();
        creator.Setup(c => c.Resolve(It.IsAny<string?>())).Returns((string? id) => id);
        creator.Setup(c => c.WhenSettledAsync()).Returns(Task.CompletedTask);
        return creator;
    }

    public static AuthenticationStateProvider SignedInWith(params string[] permissions) => new FixedAuth(permissions);

    public static ExistingContact Contact(Guid id, string name, bool archived = false) => new()
    {
        ContactId = id,
        DisplayName = name,
        ResolvedDisplayName = name,
        NormalizedName = name.ToUpperInvariant(),
        ExternalUid = id.ToString(),
        Archived = archived ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
    };

    public static FileMetadataResponse Metadata(Guid id, string name, FileType type = FileType.Other) => new()
    {
        Id = id,
        FileName = name,
        ContentType = "application/pdf",
        SizeBytes = 25_800,
        Sha256Hash = "hash",
        UploadedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
        FileType = type,
    };

    public static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    /// <summary>The labels of the open row menu, read off the label span: an item's own text also holds its icon ligature.</summary>
    public static IReadOnlyList<string> MenuLabels(IRenderedComponent<MudPopoverProvider> popover) =>
        [.. popover.FindAll(".odc-menu-item-body > span:first-child").Select(e => e.TextContent.Trim())];

    /// <summary>Opens the only file row's menu and returns its labels in order.</summary>
    public static IReadOnlyList<string> OpenFileMenu<T>(IRenderedComponent<T> host, IRenderedComponent<MudPopoverProvider> popover)
        where T : class, IComponent
    {
        host.Find("button[aria-label^='Actions for file']").Click();
        popover.WaitForElement("div.mud-menu-item");
        return MenuLabels(popover);
    }

    public static void ClickFileAction<T>(IRenderedComponent<T> host, IRenderedComponent<MudPopoverProvider> popover, string label)
        where T : class, IComponent
    {
        var labels = OpenFileMenu(host, popover);
        Assert.Contains(label, labels);
        popover.FindAll("div.mud-menu-item")[labels.ToList().IndexOf(label)].Click();
    }

    public static IReadOnlyList<string> Toasts(BunitContext ctx) =>
        [.. ctx.Services.GetRequiredService<ISnackbar>().ShownSnackbars.Select(s => s.Message ?? string.Empty)];

    private sealed class FixedAuth(string[] permissions) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                permissions.Select(p => new Claim(PermissionClaims.Type, p)), permissions.Length > 0 ? "test" : null))));
    }
}

/// <summary>A scripted <see cref="IFileDetailsEditor"/>, for the components that only consume one.</summary>
internal sealed class FakeFileDetailsEditor : IFileDetailsEditor
{
    public bool CanEdit { get; set; } = true;

    public IReadOnlyList<ExistingContact> Contacts { get; set; } = [];

    public OdsContactsState ContactsState { get; set; } = OdsContactsState.Ready;

    public Func<string, string, OdsOption?>? CreateContact { get; set; }

    public OdsFailedContact? FailedContact { get; set; }

    public bool ToastOnSave { get; set; } = true;

    public event Action? Changed;

    public event Action<FileMetadataResponse>? FileUpdated;

    public Func<OdsFileLoad> OnLoad { get; set; } = () => new OdsFileLoad(null);

    public Func<OdsFileEdit, OdsFileSaveResult> OnSave { get; set; } = _ => new OdsFileSaveResult();

    /// <summary>Holds a read or a save open until the test completes it.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public List<OdsFileEdit> Saves { get; } = [];

    public int Loads { get; private set; }

    public int ContactLoads { get; private set; }

    public void RaiseChanged() => Changed?.Invoke();

    public void Publish(FileMetadataResponse file) => FileUpdated?.Invoke(file);

    public Task InitializeAsync() => Task.CompletedTask;

    public Task LoadContactsAsync()
    {
        ContactLoads++;
        return Task.CompletedTask;
    }

    public Task<string?> ResolveIssuerAsync(string? issuedBy) => Task.FromResult(issuedBy);

    public async Task<OdsFileLoad> LoadAsync(Guid fileId)
    {
        Loads++;
        await Gate;
        return OnLoad();
    }

    public async Task<OdsFileSaveResult> SaveAsync(Guid fileId, OdsFileEdit read, OdsFileEdit edit)
    {
        Saves.Add(edit);
        await Gate;
        return OnSave(edit);
    }
}
