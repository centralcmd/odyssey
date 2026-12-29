using System.Xml;

namespace Odyssey.Core.Internet.News.Parsing;

/// <summary>
/// A name table that fails the document past a number of distinct names or their total length. The reader keeps every
/// name for the whole document, so <see cref="NewsItemBudgetReader"/>'s per-item bound does not cover them.
/// </summary>
internal sealed class CappedNameTable(int maxNames, int maxCharacters) : NameTable
{
    private int names;
    private long characters;

    public override string Add(string key) => Get(key) ?? base.Add(Admit(key, key.Length));

    public override string Add(char[] key, int start, int len)
    {
        if (Get(key, start, len) is { } known)
        {
            return known;
        }

        Admit(key, len);
        return base.Add(key, start, len);
    }

    private T Admit<T>(T key, int length)
    {
        names++;
        characters += length;
        return names <= maxNames && characters <= maxCharacters
            ? key
            : throw new XmlException($"The feed has more than {maxNames} distinct names, or names longer than {maxCharacters} characters together.");
    }
}
