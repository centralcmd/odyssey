using Bunit;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>What the time field's input tells assistive technology about its state.</summary>
public class OdsTimeFieldStateTests : IAsyncLifetime
{
    private readonly BunitContext _ctx = new();

    public Task InitializeAsync()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Render<MudPopoverProvider>();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _ctx.DisposeAsync();

    /// <summary>The picker marks unreadable text itself, so a form that sets no Error must not lose that.</summary>
    [Fact]
    public void Unreadable_text_is_marked_invalid_without_an_error_from_the_form()
    {
        var cut = _ctx.Render<OdsTimeField>(p => p.Add(f => f.Label, "Starts"));
        Assert.Equal("false", cut.Find("input").GetAttribute("aria-invalid"));

        cut.Find("input").Change("abc");

        Assert.Equal("true", cut.Find("input").GetAttribute("aria-invalid"));
    }

    [Fact]
    public void The_input_is_described_by_the_help_the_error_and_the_hosts_own_text()
    {
        var cut = _ctx.Render<OdsTimeField>(p => p
            .Add(f => f.Id, "t").Add(f => f.Help, "Help.").Add(f => f.Error, "Wrong.").Add(f => f.DescribedBy, "zone"));

        var input = cut.Find("input");
        Assert.Equal("t-help t-help-error zone", input.GetAttribute("aria-describedby"));
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public void Required_reaches_the_input(bool required, string expected)
    {
        var cut = _ctx.Render<OdsTimeField>(p => p.Add(f => f.Required, required));

        Assert.Equal(expected, cut.Find("input").GetAttribute("aria-required"));
    }
}
