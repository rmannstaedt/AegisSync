using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AegisSync.Architecture.Tests;

// Measurements prompt independent inspection. No metric alone decides whether a design is sound.
internal sealed class DesignSignals
{
    private readonly Dictionary<string, int> _metrics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _bodies = new(StringComparer.Ordinal);

    public void Add(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
        foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            string owner = string.Join(".", type.AncestorsAndSelf().Reverse().Select(node => node switch
            {
                BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                TypeDeclarationSyntax declaration => declaration.Identifier.ValueText,
                _ => null
            }).OfType<string>());
            if (type is InterfaceDeclarationSyntax)
                Accumulate($"Interface members | {owner}", type.Members.Count);
            if (type is ClassDeclarationSyntax)
            {
                Accumulate($"Class lines | {owner}", type.GetLocation().GetLineSpan().Span.End.Line -
                    type.GetLocation().GetLineSpan().Span.Start.Line + 1);
                int parameters = type.Members.OfType<ConstructorDeclarationSyntax>()
                    .Select(ctor => ctor.ParameterList.Parameters.Count)
                    .Append(type.ParameterList?.Parameters.Count ?? 0).Max();
                Maximum($"Constructor parameters | {owner}", parameters);
            }

            foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
                MeasureMethod(owner, method);
        }
    }

    private void MeasureMethod(string owner, MethodDeclarationSyntax method)
    {
        var body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
        if (body is null)
            return;
        int branches = body.DescendantNodes().Count(n => n is IfStatementSyntax or ConditionalExpressionSyntax
            or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or CatchClauseSyntax
            or SwitchExpressionArmSyntax or CaseSwitchLabelSyntax || n.IsKind(SyntaxKind.LogicalAndExpression)
            || n.IsKind(SyntaxKind.LogicalOrExpression));
        Maximum($"Method branches | {owner}.{method.Identifier.ValueText}", branches);

        // Identical substantial bodies in distinct owners can be copies of the same policy.
        var tokens = body.DescendantTokens().Select(t => t.Text).ToArray();
        if (tokens.Length < 100)
            return;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0", tokens))));
        if (!_bodies.TryGetValue(key, out var owners))
            _bodies[key] = owners = new(StringComparer.Ordinal);
        owners.Add(owner);
    }

    public SortedDictionary<string, int> Report()
    {
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, value) in _metrics)
        {
            int threshold = key.Split('|')[0].Trim() switch
            {
                "Class lines" => 400,
                "Constructor parameters" => 8,
                "Interface members" => 12,
                "Method branches" => 20,
                _ => throw new InvalidOperationException(key)
            };
            if (value > threshold)
                result[key] = value;
        }
        foreach (var (hash, owners) in _bodies.Where(e => e.Value.Count > 1))
            result[$"Identical body {hash[..12]} | {string.Join(", ", owners.Order(StringComparer.Ordinal))}"] = owners.Count;
        return result;
    }

    private void Accumulate(string key, int value) => _metrics[key] = _metrics.GetValueOrDefault(key) + value;
    private void Maximum(string key, int value) => _metrics[key] = Math.Max(value, _metrics.GetValueOrDefault(key));
}
