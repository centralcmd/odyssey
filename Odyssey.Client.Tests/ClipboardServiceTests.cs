using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using MudBlazor;
using Odyssey.Client.Services;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The shared copy-to-clipboard flow: the success toast, the generic failure toast, and the
/// three-argument overload whose failure copy a surface names itself (News "Copy link").
/// </summary>
public class ClipboardServiceTests
{
    private static (ClipboardService Service, Mock<ISnackbar> Snackbar) Create(bool blocked)
    {
        var js = new Mock<IJSRuntime>();
        var setup = js.Setup(j => j.InvokeAsync<IJSVoidResult>("navigator.clipboard.writeText", It.IsAny<object?[]?>()));
        if (blocked)
        {
            setup.ThrowsAsync(new JSException("Write permission denied."));
        }
        else
        {
            setup.ReturnsAsync(Mock.Of<IJSVoidResult>());
        }

        var snackbar = new Mock<ISnackbar>();
        return (new ClipboardService(js.Object, snackbar.Object), snackbar);
    }

    private static void VerifyToast(Mock<ISnackbar> snackbar, string message, Severity severity) =>
        snackbar.Verify(s => s.Add(message, severity, It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Once);

    [Fact]
    public async Task A_successful_copy_toasts_the_success_message()
    {
        var (service, snackbar) = Create(blocked: false);

        Assert.True(await service.CopyAsync("x", "Copied", "Couldn't copy"));

        VerifyToast(snackbar, "Copied", Severity.Success);
        snackbar.Verify(s => s.Add(It.IsAny<string>(), Severity.Error, It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task A_blocked_copy_without_a_failure_message_toasts_the_generic_error()
    {
        var (service, snackbar) = Create(blocked: true);

        Assert.False(await service.CopyAsync("x", "Copied"));

        VerifyToast(snackbar, "Unable to copy: Write permission denied.", Severity.Error);
    }

    [Fact]
    public async Task A_blocked_copy_with_a_failure_message_toasts_that_message_instead()
    {
        var (service, snackbar) = Create(blocked: true);

        Assert.False(await service.CopyAsync("x", "Copied", "Couldn’t copy the link. Select it and copy it yourself."));

        VerifyToast(snackbar, "Couldn’t copy the link. Select it and copy it yourself.", Severity.Error);
        snackbar.Verify(s => s.Add(It.Is<string>(m => m.StartsWith("Unable to copy", StringComparison.Ordinal)), It.IsAny<Severity>(), It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Never);
    }
}
