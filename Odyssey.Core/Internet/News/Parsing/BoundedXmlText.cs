using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Odyssey.Core.Internet.News.Parsing;

/// <summary>
/// Serialises feed markup up to a length. Unbounded serialisation amplifies: a namespace declared once in the document
/// is written again on every element that needs it, so a few hundred compressed bytes can become gigabytes.
/// </summary>
internal static class BoundedXmlText
{
    /// <summary>The element's markup, cut at <paramref name="maxLength"/> characters; <c>Complete</c> says whether it was cut.</summary>
    public static (string Markup, bool Complete) Serialize(XElement element, int maxLength)
    {
        var text = new BoundedWriter(maxLength);
        try
        {
            using var writer = XmlWriter.Create(text, new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                // As the feed's reader: a stray control character is kept here and removed with the text's other controls.
                CheckCharacters = false,
                NamespaceHandling = NamespaceHandling.OmitDuplicates,
            });
            element.WriteTo(writer);
        }
        catch (LengthReachedException)
        {
            return (text.ToString(), false);
        }

        return (text.ToString(), !text.Full);
    }

    /// <summary>What <see cref="Serialize"/> gives, without the element's own start and end tags. Cut markup is returned as it is.</summary>
    public static string SerializeContent(XElement element, int maxLength)
    {
        var (markup, complete) = Serialize(element, maxLength);
        if (!complete)
        {
            return markup;
        }

        // The writer escapes '>' in attribute values, so the first one ends the start tag.
        var start = markup.IndexOf('>', StringComparison.Ordinal) + 1;
        var end = markup.LastIndexOf('<');
        return end >= start ? markup[start..end] : string.Empty;
    }

    private sealed class LengthReachedException : Exception;

    private sealed class BoundedWriter(int maxLength) : TextWriter(CultureInfo.InvariantCulture)
    {
        private readonly StringBuilder text = new();

        public bool Full { get; private set; }

        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value) => Write([value]);

        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

        public override void Write(string? value) => Write(value.AsSpan());

        public override void Write(ReadOnlySpan<char> buffer)
        {
            // Disposing the XmlWriter flushes once more after the throw; that write is dropped.
            if (Full)
            {
                return;
            }

            var room = maxLength - text.Length;
            if (buffer.Length <= room)
            {
                text.Append(buffer);
                return;
            }

            text.Append(buffer[..room]);
            Full = true;
            throw new LengthReachedException();
        }

        public override string ToString() => text.ToString();
    }
}
