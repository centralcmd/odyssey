using System.Xml;

namespace Odyssey.Core.Internet.News.Parsing;

/// <summary>
/// Bounds how much of an XML feed one item may be. The document cap does not bound memory by itself: one item is
/// materialised whole, and markup such as <c>&lt;a/&gt;</c> costs over twenty times its size as objects. Sitting below
/// the <see cref="XmlReader"/>, it throws the <see cref="XmlException"/> before the reader or the tree holds the excess,
/// whatever the shape: one text node, one attribute, or millions of elements.
/// </summary>
internal sealed class NewsItemBudgetReader(TextReader inner, long budget) : TextReader
{
    private long used;

    /// <summary>Starts a new item.</summary>
    public void StartItem() => used = 0;

    public override int Peek() => inner.Peek();

    public override int Read()
    {
        var next = inner.Read();
        if (next >= 0)
        {
            Spend(1);
        }

        return next;
    }

    public override int Read(char[] buffer, int index, int count) => Spend(inner.Read(buffer, index, count));

    public override int Read(Span<char> buffer) => Spend(inner.Read(buffer));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Spend(int read)
    {
        used += read;
        return used <= budget ? read : throw new XmlException($"One item is longer than {budget} characters.");
    }
}
