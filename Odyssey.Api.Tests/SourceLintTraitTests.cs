using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Keeps the source-text tier visible (issue #719 OT-4): a test class that reads the checked-in tree through one of
/// the shared locators carries <c>[Trait("Category", "SourceLint")]</c>, so the tier can be counted and filtered
/// (<c>--filter Category=SourceLint</c>, or <c>Category!=SourceLint</c> for behaviour only).
/// </summary>
/// <remarks>
/// A class qualifies when its own body names a locator and holds a test. The rule is textual by design: a class
/// that reads the tree some other way is not caught, so new source-reading tests should use the locators.
/// </remarks>
[Trait("Category", "SourceLint")]
public class SourceLintTraitTests
{
    public const string Trait = "[Trait(\"Category\", \"SourceLint\")]";

    /// <summary>The shared locators. Their own files define them and hold no tests.</summary>
    private static readonly string[] Locators =
        ["SourceTree", "ClientSource", "RepositoryFiles", "DesignSystemSource", "SourceLint"];

    private static readonly Regex LocatorUse = new(
        $@"\b({string.Join('|', Locators)})\.[A-Z]", RegexOptions.Compiled);

    private static readonly Regex TestAttribute = new(
        @"^\s*\[(Skippable)?(Fact|Theory)\b", RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex ClassDeclaration = new(
        @"^([ \t]*)(?:(?:public|internal|private|protected|sealed|static|abstract|partial|file)\s+)*class\s+(\w+)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void Every_test_class_that_reads_the_source_tree_carries_the_SourceLint_trait()
    {
        var missing = new List<string>();
        foreach (var project in Directory.EnumerateDirectories(SourceTree.Root, "Odyssey.*Tests*"))
        {
            foreach (var file in SourceTree.Files(project))
            {
                if (Locators.Contains(Path.GetFileNameWithoutExtension(file)))
                {
                    continue;
                }

                var text = SourceLint.StripComments(File.ReadAllText(file));
                var declarations = ClassDeclaration.Matches(text);
                for (var i = 0; i < declarations.Count; i++)
                {
                    var declaration = declarations[i];
                    var indent = declaration.Groups[1].Length;
                    var end = declarations.Skip(i + 1).FirstOrDefault(next => next.Groups[1].Length <= indent)?.Index
                        ?? text.Length;
                    var body = text[declaration.Index..end];
                    if (!LocatorUse.IsMatch(body) || !TestAttribute.IsMatch(body))
                    {
                        continue;
                    }

                    if (!AttributesAbove(text, declaration.Index).Any(line => line.Contains(Trait, StringComparison.Ordinal)))
                    {
                        missing.Add($"{Path.GetRelativePath(SourceTree.Root, file)}: {declaration.Groups[2].Value}");
                    }
                }
            }
        }

        Assert.True(missing.Count == 0,
            $"Add {Trait} to these test classes, which read the source tree:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void The_rule_finds_a_class_that_reads_the_tree_without_the_trait()
    {
        // One escaped line, so this file's own scan does not see the sample's declaration as a class.
        const string sample =
            "public class Untagged\n{\n    [Fact]\n    public void Reads() => Assert.NotEmpty(SourceTree.ReadAllText(\"CLAUDE.md\"));\n}\n";

        var declaration = ClassDeclaration.Match(sample);

        Assert.True(LocatorUse.IsMatch(sample) && TestAttribute.IsMatch(sample));
        Assert.DoesNotContain(AttributesAbove(sample, declaration.Index), line => line.Contains(Trait, StringComparison.Ordinal));

        var tagged = Trait + "\n" + sample;
        Assert.Contains(AttributesAbove(tagged, ClassDeclaration.Match(tagged).Index), line => line.Contains(Trait, StringComparison.Ordinal));
    }

    /// <summary>The attribute and blank lines directly above a declaration (comments are already blanked).</summary>
    private static IEnumerable<string> AttributesAbove(string text, int declarationIndex)
    {
        var lines = text[..declarationIndex].Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (!line.StartsWith('['))
            {
                yield break;
            }

            yield return line;
        }
    }
}
