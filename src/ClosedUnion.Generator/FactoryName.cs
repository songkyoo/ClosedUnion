using Microsoft.CodeAnalysis;

namespace Macaron.Union;

internal sealed record FactoryName(
    string? NamespaceName,
    string Identifier,
    string QualifiedName,
    Location NameLocation
);
