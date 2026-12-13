using System;
using System.Linq;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Odyssey.Analyzers;

/// <summary>
/// ODY0001: code in an <c>Odyssey.Core.Finance</c> namespace binds no symbol from <c>Odyssey.Core.Journal</c>, whether
/// through a using, a qualified name or an alias. Bound symbols, not text, so <c>Odyssey.Dtos.Journal</c> and a
/// comment that mentions Journal are not matches.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FinanceDependsOnJournalAnalyzer : DiagnosticAnalyzer
{
    private const string Finance = "Odyssey.Core.Finance";
    private const string Journal = "Odyssey.Core.Journal";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Diagnostics.FinanceDependsOnJournal);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.IdentifierName);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var name = (IdentifierNameSyntax)context.Node;
        if (!IsInNamespace(DeclaredNamespace(name), Finance))
        {
            return;
        }

        var symbol = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol;
        var home = symbol switch
        {
            null => null,
            INamespaceSymbol ns => ns,
            IAliasSymbol alias => alias.Target as INamespaceSymbol ?? alias.Target.ContainingNamespace,
            _ => (symbol.OriginalDefinition as ITypeSymbol ?? symbol.ContainingType)?.ContainingNamespace,
        };

        if (home is not null && IsInNamespace(home.ToDisplayString(), Journal))
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.FinanceDependsOnJournal, name.GetLocation(), symbol!.Name));
        }
    }

    /// <summary>The namespace the file declares: usings above a file-scoped namespace belong to it too.</summary>
    private static string? DeclaredNamespace(SyntaxNode node)
    {
        var enclosing = node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()
            ?? node.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or NamespaceDeclarationSyntax)
                .OfType<BaseNamespaceDeclarationSyntax>()
                .FirstOrDefault();
        return enclosing?.Name.ToString();
    }

    private static bool IsInNamespace(string? candidate, string root) =>
        candidate is not null && (candidate == root || candidate.StartsWith(root + ".", StringComparison.Ordinal));
}
