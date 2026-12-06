using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using static Macaron.Union.ClosedUnionGeneratedNames;
using static Microsoft.CodeAnalysis.SpecialType;
using static Microsoft.CodeAnalysis.SymbolDisplayFormat;
using static Microsoft.CodeAnalysis.SymbolDisplayMiscellaneousOptions;
using static Microsoft.CodeAnalysis.SymbolDisplayParameterOptions;

namespace Macaron.Union;

internal readonly record struct FactoryParameter(string Declaration, string Argument)
{
    private static readonly SymbolDisplayFormat DeclarationFormat = FullyQualifiedFormat
        .WithMiscellaneousOptions(FullyQualifiedFormat.MiscellaneousOptions | IncludeNullableReferenceTypeModifier)
        .WithParameterOptions(IncludeType | IncludeName | IncludeParamsRefOut);

    public static FactoryParameter Create(IParameterSymbol parameter)
    {
        var identifier = UnionRecord.EscapeIdentifier(GetCamelCaseName(parameter.Name));
        var declarationParts = parameter
            .ToDisplayParts(DeclarationFormat)
            .Select(part => part.Kind == SymbolDisplayPartKind.ParameterName ? identifier : part.ToString());
        var declaration = string.Concat(declarationParts);

        if (parameter.HasExplicitDefaultValue)
        {
            declaration += $" = {FormatDefaultValue(parameter)}";
        }

        return new FactoryParameter(
            Declaration: declaration,
            Argument: identifier
        );
    }

    private static string FormatDefaultValue(IParameterSymbol parameter)
    {
        var value = parameter.ExplicitDefaultValue;

        if (value is null)
        {
            return "default";
        }

        // 원본 파일의 별칭이나 상수 이름 없이, 바인딩된 값을 팩토리 선언에 기록한다.
        var literal = value switch
        {
            decimal number => number.ToString(CultureInfo.InvariantCulture) + "m",
            float number => FormatFloatingPoint(
                number,
                roundTripLiteral: number.ToString("R", CultureInfo.InvariantCulture),
                keyword: "float",
                suffix: "f"
            ),
            double number => FormatFloatingPoint(
                number,
                roundTripLiteral: number.ToString("R", CultureInfo.InvariantCulture),
                keyword: "double",
                suffix: "d"
            ),
            _ => SymbolDisplay.FormatPrimitive(
                value,
                quoteStrings: true,
                useHexadecimalNumbers: false
            ),
        };

        var parameterType = parameter.Type;
        var type = parameterType is INamedTypeSymbol { OriginalDefinition.SpecialType: System_Nullable_T } nullableType
            ? nullableType.TypeArguments[0]
            : parameterType;

        return type.TypeKind == TypeKind.Enum ? $"({type.ToDisplayString(FullyQualifiedFormat)}){literal}" : literal;
    }

    private static string FormatFloatingPoint(double value, string roundTripLiteral, string keyword, string suffix)
    {
        if (double.IsNaN(value))
        {
            return $"{keyword}.NaN";
        }

        if (double.IsPositiveInfinity(value))
        {
            return $"{keyword}.PositiveInfinity";
        }

        if (double.IsNegativeInfinity(value))
        {
            return $"{keyword}.NegativeInfinity";
        }

        return roundTripLiteral + suffix;
    }
}
