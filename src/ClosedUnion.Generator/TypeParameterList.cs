using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

using static Macaron.Union.UnionRecord;
using static Microsoft.CodeAnalysis.SymbolDisplayFormat;
using static Microsoft.CodeAnalysis.SymbolDisplayMiscellaneousOptions;

namespace Macaron.Union;

internal sealed record TypeParameterList(
    ImmutableArray<string> Identifiers,
    ImmutableArray<string> Constraints
)
{
    private static readonly SymbolDisplayFormat ConstraintFormat = FullyQualifiedFormat
        .WithMiscellaneousOptions(FullyQualifiedFormat.MiscellaneousOptions | IncludeNullableReferenceTypeModifier);

    public static TypeParameterList Create(
        IEnumerable<ITypeParameterSymbol> parameters,
        IReadOnlyDictionary<ITypeParameterSymbol, string>? names = null
    )
    {
        var identifiers = ImmutableArray.CreateBuilder<string>();
        var clauses = ImmutableArray.CreateBuilder<string>();

        foreach (var parameter in parameters)
        {
            var identifier = names is null ? EscapeIdentifier(parameter.Name) : names[parameter];
            var constraints = GetConstraints(parameter, names).ToArray();

            identifiers.Add(identifier);

            if (constraints.Length > 0)
            {
                clauses.Add($"where {identifier} : {string.Join(", ", constraints)}");
            }
        }

        return new TypeParameterList(identifiers.ToImmutable(), clauses.ToImmutable());
    }

    public string Format(string? stateType = null, string? resultType = null)
    {
        var identifiers = Identifiers;

        if (stateType is not null)
        {
            identifiers = identifiers.Add(stateType);
        }

        if (resultType is not null)
        {
            identifiers = identifiers.Add(resultType);
        }

        return identifiers.IsEmpty ? "" : $"<{string.Join(", ", identifiers)}>";
    }

    public static string FormatType(
        ITypeSymbol type,
        IReadOnlyDictionary<ITypeParameterSymbol, string>? names
    )
    {
        // 형제 분기의 동명 매개변수는 서로 다른 기호다. 제약 안의 타입 인자도 같은 기호를 기준으로 바꾼다.
        var parts = type.ToDisplayParts(ConstraintFormat).Select(part =>
        {
            if (names is not null
                && part.Symbol is ITypeParameterSymbol parameter
                && names.TryGetValue(parameter, out var identifier)
            )
            {
                return identifier;
            }

            return part.ToString();
        });

        return string.Concat(parts);
    }

    private static IEnumerable<string> GetConstraints(
        ITypeParameterSymbol parameter,
        IReadOnlyDictionary<ITypeParameterSymbol, string>? names
    )
    {
        if (parameter.HasUnmanagedTypeConstraint)
        {
            yield return "unmanaged";
        }
        else if (parameter.HasValueTypeConstraint)
        {
            yield return "struct";
        }
        else if (parameter.HasReferenceTypeConstraint)
        {
            yield return parameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated
                ? "class?"
                : "class";
        }
        else if (parameter.HasNotNullConstraint)
        {
            yield return "notnull";
        }

        foreach (var type in parameter.ConstraintTypes)
        {
            yield return FormatType(type, names);
        }

        if (parameter.HasConstructorConstraint)
        {
            yield return "new()";
        }
    }
}
