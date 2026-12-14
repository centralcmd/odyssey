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
        if (!IsInNamespace(DeclaredNamespace(context.SemanticModel, name, context.CancellationToken), Finance))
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

    /// <summary>
    /// The full namespace the code sits in, however its declarations are nested. A using above a file-scoped
    /// namespace sits in the global namespace syntactically but governs that namespace, so it takes the file's.
    /// </summary>
    private static string? DeclaredNamespace(SemanticModel model, SyntaxNode node, System.Threading.CancellationToken cancellationToken)
    {
        var declaration = node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>() ?? FirstNamespaceInFile(node, cancellationToken);
        return declaration is null
            ? null
            : model.GetDeclaredSymbol(declaration, cancellationToken)?.ToDisplayString();
    }

    /// <summary>
    /// For a using above every namespace declaration: the file's first namespace, descending into its first nested
    /// declaration, so a using above <c>namespace Odyssey.Core { namespace Finance { … } }</c> resolves to Finance.
    /// </summary>
    private static BaseNamespaceDeclarationSyntax? FirstNamespaceInFile(SyntaxNode node, System.Threading.CancellationToken cancellationToken)
    {
        var current = node.SyntaxTree.GetRoot(cancellationToken).ChildNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        while (current?.Members.OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } nested)
        {
            current = nested;
        }

        return current;
    }

    private static bool IsInNamespace(string? candidate, string root) =>
        candidate is not null && (candidate == root || candidate.StartsWith(root + ".", StringComparison.Ordinal));
}
