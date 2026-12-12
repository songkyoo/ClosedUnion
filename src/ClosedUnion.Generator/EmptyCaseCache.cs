using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using static Microsoft.CodeAnalysis.CSharp.SyntaxKind;

namespace Macaron.Union;

internal static class EmptyCaseCache
{
    public static bool IsEnabled(AttributeData attribute)
    {
        return !attribute.NamedArguments.Any(argument =>
            argument.Key == "CacheEmptyCases" && argument.Value.Value is false
        );
    }

    public static bool AllowsCaching(
        INamedTypeSymbol record,
        RecordDeclarationSyntax[] declarations,
        CancellationToken cancellationToken
    )
    {
        if (!IsStateless(record, declarations))
        {
            return false;
        }

        // 중첩 케이스의 부모는 생성 전에는 BaseType에 나타나지 않을 수 있어 계층을 내려가며 검사한다.
        // 루트가 별도로 상속한 레코드만 여기서 따라간다.
        if (record.ContainingType is not null)
        {
            return true;
        }

        var baseType = record.BaseType;

        while (baseType is not null && baseType.SpecialType != SpecialType.System_Object)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!baseType.IsRecord || baseType.DeclaringSyntaxReferences.IsEmpty)
            {
                return false;
            }

            var baseDeclarations = baseType.DeclaringSyntaxReferences
                .Select(reference => reference.GetSyntax(cancellationToken))
                .OfType<RecordDeclarationSyntax>()
                .ToArray();

            if (!IsStateless(baseType, baseDeclarations))
            {
                return false;
            }

            baseType = baseType.BaseType;
        }

        return baseType is not null;
    }

    private static bool IsStateless(INamedTypeSymbol record, RecordDeclarationSyntax[] declarations)
    {
        // 자동 프로퍼티의 저장 필드는 기호로 보이지만 필드 형태 이벤트는 선언을 직접 검사해야 한다.
        if (record.GetMembers().Any(member => member is IFieldSymbol { IsStatic: false }))
        {
            return false;
        }

        foreach (var declaration in declarations)
        {
            if (declaration.ParameterList is { Parameters.Count: > 0 })
            {
                return false;
            }

            var passesBaseArguments = declaration.BaseList?.Types.Any(type =>
                type is PrimaryConstructorBaseTypeSyntax { ArgumentList.Arguments.Count: > 0 }
            );
            var hasInstanceEvent = declaration.Members
                .OfType<EventFieldDeclarationSyntax>()
                .Any(field => !field.Modifiers.Any(StaticKeyword));

            if (passesBaseArguments == true || hasInstanceEvent)
            {
                return false;
            }
        }

        // 인수 없는 주 생성자와 암시적 생성자만 허용한다. 선택적 인수나 params로 호출되는
        // 사용자 생성자는 매개변수가 없는 생성자가 없을 때만 선택된다.
        return declarations.Any(declaration => declaration.ParameterList is { Parameters.Count: 0 })
            || record.InstanceConstructors.Any(constructor =>
                constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty
            );
    }
}
