using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Odyssey.Analyzers;

/// <summary>
/// ODY0002: a call to <c>MudBlazor.ISnackbar.Add</c> whose message interpolates the <c>Error</c> of an
/// <c>Odyssey.ApiClient.ApiResult</c> is a hand-rolled API error toast. <c>ApiInteropExtensions</c>, which implements
/// the helpers, is the one place that may write one. Razor markup compiles to generated code, which analyzers skip;
/// review covers the C# in a <c>.razor</c> file.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HandRolledApiErrorToastAnalyzer : DiagnosticAnalyzer
{
    private const string Helpers = "Odyssey.Client.Services.ApiInteropExtensions";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Diagnostics.HandRolledApiErrorToast);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.InvocationExpression);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not InterpolatedStringExpressionSyntax message)
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol { Name: "Add" } method
            || method.ContainingType.ToDisplayString() != "MudBlazor.ISnackbar")
        {
            return;
        }

        if (context.ContainingSymbol?.ContainingType?.ToDisplayString() == Helpers)
        {
            return;
        }

        var interpolatesError = message.Contents
            .OfType<InterpolationSyntax>()
            .Any(hole => context.SemanticModel.GetSymbolInfo(hole.Expression, context.CancellationToken).Symbol is IPropertySymbol
            {
                Name: "Error",
                ContainingType: { ContainingNamespace: var ns, Name: "ApiResult" },
            } && ns.ToDisplayString() == "Odyssey.ApiClient");

        if (interpolatesError)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.HandRolledApiErrorToast, invocation.GetLocation()));
        }
    }
}
