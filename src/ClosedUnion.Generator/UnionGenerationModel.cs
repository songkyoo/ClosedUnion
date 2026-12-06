using Microsoft.CodeAnalysis;

namespace Macaron.Union;

internal sealed record UnionGenerationModel(
    string HintName,
    UnionRecord Root,
    FactoryName Factory
);
