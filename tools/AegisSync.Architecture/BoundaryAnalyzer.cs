using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace AegisSync.Architecture;

// Resolve symbols in the actual compilation, including aliases, static imports and linked host sources.
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BoundaryAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Layer = Rule("AEGIS001", "Forbidden project dependency");
    private static readonly DiagnosticDescriptor Ownership = Rule("AEGIS002", "Misplaced responsibility");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Layer, Ownership];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            string project = start.Compilation.AssemblyName == "aegissync"
                ? "AegisSync.Cli" : start.Compilation.AssemblyName ?? "";
            start.RegisterCompilationEndAction(end => CheckReferences(end, project));
            if (project is LayerPolicy.Application or LayerPolicy.Presentation or LayerPolicy.Desktop)
                start.RegisterOperationAction(CheckStreamPath, OperationKind.ObjectCreation);
            if (project is LayerPolicy.Domain or LayerPolicy.Application or LayerPolicy.Infrastructure
                or LayerPolicy.Presentation or LayerPolicy.Desktop)
                start.RegisterSyntaxNodeAction(node => CheckUse(node, project),
                    SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        });
    }

    // Wrapping a supplied stream is normal. A path overload makes the caller open a file itself.
    private static void CheckStreamPath(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Constructor is not { } ctor || ctor.Parameters.Length == 0 ||
            ctor.Parameters[0].Type.SpecialType != SpecialType.System_String ||
            ctor.ContainingType.Name is not ("StreamReader" or "StreamWriter") ||
            ctor.ContainingNamespace.ToDisplayString() != "System.IO")
            return;
        context.ReportDiagnostic(Diagnostic.Create(Ownership, creation.Syntax.GetLocation(),
            context.ContainingSymbol.Name, ctor.ToDisplayString(), "Open the file through a filesystem adapter"));
    }

    private static void CheckReferences(CompilationAnalysisContext context, string project)
    {
        if (!LayerPolicy.Known(project))
            context.ReportDiagnostic(Diagnostic.Create(Layer, Location.None, project, "unknown assembly",
                "Declare the production role in LayerPolicy"));
        foreach (var reference in context.Compilation.ReferencedAssemblyNames)
        {
            if ((reference.Name.StartsWith("AegisSync.", StringComparison.OrdinalIgnoreCase) ||
                reference.Name == "aegissync") && !LayerPolicy.Allows(project, reference.Name))
                context.ReportDiagnostic(Diagnostic.Create(Layer, Location.None, project, reference.Name,
                    "Use an inward dependency"));
        }
    }

    private static void CheckUse(SyntaxNodeAnalysisContext context, string project)
    {
        // A named argument refers to a parameter. Its constructor or method is checked separately.
        if (context.Node.Parent is NameColonSyntax { Parent: ArgumentSyntax })
            return;
        var symbol = context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken).Symbol;
        var target = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
        if (target is null || target.SpecialType != SpecialType.None)
            return;

        var owner = context.ContainingSymbol as INamedTypeSymbol ?? context.ContainingSymbol?.ContainingType;
        // Restrictions follow the outer owner. A nested type or generic namesake cannot inherit its exceptions.
        string? directOwner = owner?.ContainingType is { } parent
            ? parent.ToDisplayString() + "+" + owner.MetadataName : owner?.ToDisplayString();
        while (owner?.ContainingType is { } enclosing)
            owner = enclosing;
        // A type in a base list or primary constructor may have a namespace as its enclosing symbol.
        string name = owner?.Name ?? context.Node.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.ValueText ?? "";
        // Check a qualified call at the member so the operation is known and the diagnostic occurs once.
        var qualifier = context.Node.Parent is MemberAccessExpressionSyntax qualified && qualified.Name == context.Node
            ? qualified : context.Node;
        if (symbol is INamedTypeSymbol && qualifier.Parent is MemberAccessExpressionSyntax access &&
            access.Expression == qualifier && context.SemanticModel.GetSymbolInfo(access,
                context.CancellationToken).Symbol?.ContainingType is { } memberType &&
            SymbolEqualityComparer.Default.Equals(memberType, target))
            return;
        var reason = OwnershipPolicy.Violation(project, name, target.ContainingNamespace.ToDisplayString(),
            target.Name, symbol?.Name, directOwner);
        if (reason is not null)
            context.ReportDiagnostic(Diagnostic.Create(Ownership, context.Node.GetLocation(),
                name.Length == 0 ? project : name, target.ToDisplayString(), reason));
    }

    private static DiagnosticDescriptor Rule(string id, string title) =>
        new(id, title, "{0} cannot depend on {1}. {2}", "Architecture", DiagnosticSeverity.Error, true,
            customTags: [WellKnownDiagnosticTags.NotConfigurable]);
}
