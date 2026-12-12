using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CSharp;

using static Microsoft.CodeAnalysis.CSharp.SyntaxKind;

namespace Macaron.Union;

internal sealed record UnionRecord(
    string Name,
    string QualifiedName,
    TypeParameterList TypeParameters,
    DispatchSignature? Dispatch,
    bool AddAccessibilityModifier,
    bool IsPublic,
    ImmutableArray<UnionRecord> Cases,
    bool CacheInstance,
    ImmutableArray<FactoryParameter> Parameters
)
{
    public string Identifier => EscapeIdentifier(Name);

    public static string EscapeIdentifier(string name)
    {
        return SyntaxFacts.GetKeywordKind(name) != None || SyntaxFacts.GetContextualKeywordKind(name) != None
            ? $"@{name}"
            : name;
    }
}
