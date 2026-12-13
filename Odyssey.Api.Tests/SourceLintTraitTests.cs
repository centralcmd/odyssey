using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Keeps the source-text tier visible (issue #719 OT-4): a test class that reads the checked-in tree through one of
/// the shared locators carries <c>[Trait("Category", "SourceLint")]</c>, and no other class does, so the tier can be
/// counted and filtered (<c>--filter Category=SourceLint</c>). The trait is per class: a class that mixes behaviour and
/// source-text tests is in the tier whole, until it is split.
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
        ["SourceTree", "ClientSource", "RepositoryFiles", "DesignSystemSource", "SourceLint", "SortedSnapshot"];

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
        var missing = ScanTestProjects()
            .Where(found => found.ReadsTree && !found.Tagged)
            .Select(found => found.Name)
            .ToList();

        Assert.True(missing.Count == 0,
            $"Add {Trait} to these test classes, which read the source tree:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void Only_a_test_class_that_reads_the_source_tree_carries_the_SourceLint_trait()
    {
        var stray = ScanTestProjects()
            .Where(found => found.Tagged && !found.ReadsTree)
            .Select(found => found.Name)
            .ToList();

        Assert.True(stray.Count == 0,
            $"Remove {Trait} from these classes, which hold no test that reads the source tree:\n" + string.Join('\n', stray));
    }

    private sealed record ScannedClass(string Name, bool ReadsTree, bool Tagged);

    private static IEnumerable<ScannedClass> ScanTestProjects() =>
        Directory.EnumerateDirectories(SourceTree.Root, "Odyssey.*Tests*")
            .SelectMany(project => SourceTree.Files(project))
            .Where(file => !Locators.Contains(Path.GetFileNameWithoutExtension(file)))
            .SelectMany(file => Scan(Path.GetRelativePath(SourceTree.Root, file), File.ReadAllText(file)));

    /// <summary>
    /// Every class in <paramref name="source"/>: whether its body (nested types included) names a
    /// locator and holds a test, and whether the class carries the trait. Bodies are found by matching braces in the
    /// text with comments and string contents blanked, so a brace or a declaration inside a literal cannot end one.
    /// </summary>
    private static IEnumerable<ScannedClass> Scan(string path, string source)
    {
        var withStrings = SourceLint.StripComments(source);
        var code = SourceLint.StripCommentsAndStrings(source);
        foreach (Match declaration in ClassDeclaration.Matches(code))
        {
            // A body-less declaration (a primary constructor ending in ';') holds no test, but may still carry a stray trait.
            var body = BodyOf(code, declaration.Index + declaration.Length) is { } span ? code[span.Start..span.End] : string.Empty;
            yield return new ScannedClass(
                $"{path}: {declaration.Groups[2].Value}",
                LocatorUse.IsMatch(body) && TestAttribute.IsMatch(body),
                AttributesAbove(withStrings, declaration.Index).Any(line => line.Contains(Trait, StringComparison.Ordinal)));
        }
    }

    /// <summary>The span of the braces that open after <paramref name="from"/>, or null for a body-less declaration.</summary>
    private static (int Start, int End)? BodyOf(string code, int from)
    {
        var parens = 0;
        for (var i = from; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '(':
                    parens++;
                    break;
                case ')':
                    parens--;
                    break;
                case ';' when parens == 0:
                    return null;
                case '{' when parens == 0:
                    var depth = 0;
                    for (var j = i; j < code.Length; j++)
                    {
                        if (code[j] == '{')
                        {
                            depth++;
                        }
                        else if (code[j] == '}' && --depth == 0)
                        {
                            return (i, j + 1);
                        }
                    }

                    return (i, code.Length);
            }
        }

        return null;
    }

    [Fact]
    public void The_scan_judges_each_class_by_its_own_body()
    {
        const string sample =
            "public class Untagged\n{\n    [Fact]\n    public void Reads() => Assert.NotEmpty(SourceTree.ReadAllText(\"CLAUDE.md\"));\n}\n";

        Assert.Equal([new ScannedClass("sample: Untagged", ReadsTree: true, Tagged: false)], Scan("sample", sample));
        Assert.Equal([new ScannedClass("sample: Untagged", ReadsTree: true, Tagged: true)], Scan("sample", Trait + "\n" + sample));

        // A nested helper inside a test class is judged by its own body, not by the tests that follow it.
        var nested = "public class Outer\n{\n    private sealed class Helper\n    {\n    }\n\n    [Fact]\n    public void Reads() => Assert.NotEmpty(SourceTree.ReadAllText(\"CLAUDE.md\"));\n}\n";
        Assert.Equal(
            [new ScannedClass("sample: Outer", ReadsTree: true, Tagged: false), new ScannedClass("sample: Helper", ReadsTree: false, Tagged: false)],
            Scan("sample", nested));

        var bodiless = Trait + "\npublic class Factory(string name) : Base(name);\n";
        Assert.Equal([new ScannedClass("sample: Factory", ReadsTree: false, Tagged: true)], Scan("sample", bodiless));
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
