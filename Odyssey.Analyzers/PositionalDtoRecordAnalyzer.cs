using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Odyssey.Analyzers;

/// <summary>ODY0003: a record in an <c>Odyssey.Dtos</c> namespace declares no primary-constructor parameter list.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PositionalDtoRecordAnalyzer : DiagnosticAnalyzer
{
    private const string Dtos = "Odyssey.Dtos";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Diagnostics.PositionalDtoRecord);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.RecordDeclaration, SyntaxKind.RecordStructDeclaration);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var record = (RecordDeclarationSyntax)context.Node;
        if (record.ParameterList is null)
        {
            return;
        }

        var ns = context.SemanticModel.GetDeclaredSymbol(record, context.CancellationToken)?.ContainingNamespace?.ToDisplayString();
        if (ns is not null && (ns == Dtos || ns.StartsWith(Dtos + ".", StringComparison.Ordinal)))
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.PositionalDtoRecord, record.Identifier.GetLocation(), record.Identifier.Text));
        }
    }
}
