using System.Text;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Core.Tests.Internet;

/// <summary>
/// The worker's 2 GB <c>mem_limit</c> gives .NET a 1.5 GiB heap: whatever a feed at the body cap holds, parsing it must
/// stay well inside that.
/// </summary>
[Collection(MemoryProbeCollection.Name)]
public class NewsFeedParserMemoryTests
{
    private const int BodyCap = (int)NewsBodyReader.MaxFeedBodyBytes;
    private const string Xhtml = "<content type=\"xhtml\"><div xmlns=\"http://www.w3.org/1999/xhtml\">";
    private const string JsonStart = "{\"version\":\"https://jsonfeed.org/version/1.1\",";

    [SkippableTheory]
    [Trait(PerfTier.TraitName, PerfTier.TraitValue)]
    [InlineData("ordinary", NewsFeedParseOutcome.Ok)]
    [InlineData("last item all elements", NewsFeedParseOutcome.Ok)]
    [InlineData("xhtml elements", NewsFeedParseOutcome.Ok)]
    [InlineData("xhtml long namespace", NewsFeedParseOutcome.Ok)]
    [InlineData("distinct names", NewsFeedParseOutcome.ParseError)]
    [InlineData("json invalid title", NewsFeedParseOutcome.ParseError)]
    [InlineData("json invalid items", NewsFeedParseOutcome.ParseError)]
    public void A_feed_stays_inside_the_workers_heap(string shape, NewsFeedParseOutcome expected)
    {
        PerfTier.SkipUnlessRequested();
        var body = Body(shape);
        var peak = 0L;
        using var done = new CancellationTokenSource();
        var sampler = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
                peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: false));
                Thread.Sleep(100);
            }
        });

        var result = NewsFeedParser.Parse(body, new Uri("https://news.example.com/feed.xml"));
        done.Cancel();
        sampler.GetAwaiter().GetResult();

        Assert.Equal(expected, result.Outcome);
        Assert.InRange(peak, body.Length, 1280L * 1024 * 1024);
    }

    private static byte[] Body(string shape)
    {
        var body = new MemoryStream(BodyCap);
        const int mib = 1024 * 1024;
        switch (shape)
        {
            case "ordinary":
            case "last item all elements":
                Write(body, "<rss><channel>");
                var last = shape == "ordinary" ? 0 : NewsFeedParser.MaxItemLength - 32_768;
                while (body.Length < BodyCap - last - mib)
                {
                    Write(body, "<item><title>t</title><description>");
                    Fill(body, "word "u8, 20_000);
                    Write(body, "</description></item>");
                }

                Write(body, "<item>");
                Fill(body, "<a/>"u8, last);
                Write(body, "</item></channel></rss>");
                break;
            case "xhtml elements":
                Write(body, "<feed xmlns=\"http://www.w3.org/2005/Atom\">");
                while (body.Length < BodyCap - (16 * mib))
                {
                    Write(body, "<entry>" + Xhtml);
                    Fill(body, "<br/>"u8, 15 * mib);
                    Write(body, "</div></content></entry>");
                }

                Write(body, "</feed>");
                break;
            case "xhtml long namespace":
                Write(body, $"<feed xmlns=\"http://www.w3.org/2005/Atom\" xmlns:a=\"urn:{new string('n', 100_000)}\"><entry>{Xhtml}");
                Fill(body, "<a:x/>"u8, 200_000);
                Write(body, "</div></content></entry></feed>");
                break;
            case "distinct names":
                Write(body, "<rss><channel>");
                for (var i = 0; body.Length < BodyCap - 64; i++)
                {
                    Write(body, $"<n{i:x}/>");
                }

                Write(body, "</channel></rss>");
                break;
            case "json invalid title":
                Write(body, JsonStart + "\"title\":\"");
                Fill(body, [0xFF], BodyCap - 1024);
                Write(body, "\",\"items\":[]}");
                break;
            case "json invalid items":
                Write(body, JsonStart + "\"items\":[{}");
                while (body.Length < BodyCap - mib)
                {
                    Write(body, ",{\"id\":\"1\",\"content_text\":\"");
                    Fill(body, [0xFF], 300_000);
                    Write(body, "\"}");
                }

                Write(body, "]}");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }

        return body.ToArray();
    }

    private static void Write(MemoryStream body, string text) => body.Write(Encoding.ASCII.GetBytes(text));

    private static void Fill(MemoryStream body, ReadOnlySpan<byte> unit, int length)
    {
        for (var written = 0; written + unit.Length <= length; written += unit.Length)
        {
            body.Write(unit);
        }
    }
}
