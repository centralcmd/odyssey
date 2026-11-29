using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsArticleExtractionBar
{
    [Parameter, EditorRequired] public Guid ArticleId { get; set; }

    /// <summary>The open card's extraction state (the copies' hosts).</summary>
    [Parameter, EditorRequired] public NewsArticleExtraction Extraction { get; set; } = default!;

    [Parameter, EditorRequired] public NewsExtractionBarModel Model { get; set; } = default!;

    /// <summary>The article's link, whose host names the site when a copy carries none.</summary>
    [Parameter] public string? Link { get; set; }

    /// <summary>The card heading's id: the bar is a group named by the article (§6.2).</summary>
    [Parameter] public string? LabelledById { get; set; }

    [Parameter] public EventCallback<NewsExtractionView> OnView { get; set; }

    [Parameter] public EventCallback OnExtract { get; set; }

    /// <summary>Extract with AI…: the id of the control the consent dialog returns focus to.</summary>
    [Parameter] public EventCallback<string> OnExtractAi { get; set; }

    [Parameter] public EventCallback<NewsExtractionMethod> OnShowReady { get; set; }

    [Parameter] public EventCallback<NewsExtractionMethod> OnRetryRead { get; set; }

    /// <summary>The wrapper of the standard button: the focus target when Try again or Retry goes away (A11y#6).</summary>
    public static string StandardHostId(Guid id) => $"nwa-extract-std-{id}";

    /// <summary>The wrapper of Extract with AI…: the consent dialog's return-focus target when the bar opened it.</summary>
    public static string AiHostId(Guid id) => $"nwa-extract-ai-{id}";

    private IReadOnlyList<OdsSegmentedOption> VersionOptions =>
        [.. Model.Versions.Select(v => new OdsSegmentedOption { Value = v.View.ToString(), Label = v.Label })];

    /// <summary>Always one of the options, so the radiogroup keeps its tab stop (A11y#6).</summary>
    private string SwitchValue => Model.Versions.Any(v => v.View == Extraction.View)
        ? Extraction.View.ToString()
        : nameof(NewsExtractionView.Feed);

    private Task OnSwitch(string value) =>
        Enum.TryParse<NewsExtractionView>(value, out var view) ? OnView.InvokeAsync(view) : Task.CompletedTask;

    private Task ExtractAsync() => Model.Standard is { Running: false } ? OnExtract.InvokeAsync() : Task.CompletedTask;

    private Task ExtractAiAsync() => Model.Ai is { Running: false } ? OnExtractAi.InvokeAsync(AiHostId(ArticleId)) : Task.CompletedTask;

    /// <summary>The host of the fetch that made the copy, else the link's, else a neutral phrase — always text.</summary>
    private string HostOf(NewsExtractionMethod method) =>
        Extraction.Of(method).Copy?.FetchedHost is { Length: > 0 } host ? host
        : OdsExternalLink.Target(Link) is { } uri ? uri.IdnHost
        : "the publisher’s site";

    private static RenderFragment When(DateTime? at) => builder =>
    {
        if (at is not { } value)
        {
            builder.AddContent(0, "earlier");
            return;
        }

        builder.OpenComponent<OdsRelativeTime>(1);
        builder.AddComponentParameter(2, nameof(OdsRelativeTime.Value), NewsArticleCard.Utc(value));
        builder.CloseComponent();
    };

    private static RenderFragment Day(DateTime? at) => builder =>
    {
        if (at is not { } value)
        {
            builder.AddContent(0, "an earlier day");
            return;
        }

        builder.OpenElement(1, "time");
        builder.AddAttribute(2, "datetime", DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        builder.AddContent(3, NewsArticleCard.Day(value));
        builder.CloseElement();
    };
}
