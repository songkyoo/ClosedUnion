using System.Text;
using Microsoft.CodeAnalysis;

using static Microsoft.CodeAnalysis.SymbolDisplayFormat;

namespace Macaron.Union;

internal static class HintNameHelper
{
    public static string GetTypeHintName(INamedTypeSymbol typeSymbol)
    {
        var assemblyName = typeSymbol.ContainingAssembly?.ToString();
        var qualifiedName = typeSymbol.ToDisplayString(FullyQualifiedFormat);
        var identity = string.IsNullOrWhiteSpace(assemblyName)
            ? qualifiedName
            : $"{assemblyName}, {qualifiedName}";

        const uint fnvPrime = 16777619;
        const uint offsetBasis = 2166136261;

        var hash = offsetBasis;

        foreach (var value in Encoding.UTF8.GetBytes(identity))
        {
            hash = unchecked((hash ^ value) * fnvPrime);
        }

        return $"{typeSymbol.Name}_{typeSymbol.Arity}.{hash:x8}.g.cs";
    }
}
