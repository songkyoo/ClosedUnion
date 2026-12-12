using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using static Macaron.Union.ClosedUnionDiagnostics;
using static Macaron.Union.ClosedUnionGeneratedNames;
using static Microsoft.CodeAnalysis.CSharp.SyntaxKind;
using static Microsoft.CodeAnalysis.SymbolDisplayFormat;

namespace Macaron.Union;

using FactoryNameAnalysisResult = Result<FactoryName, Diagnostic>;
using UnionAnalysisResult = Result<UnionGenerationModel, ImmutableArray<Diagnostic>>;

internal static class ClosedUnionAnalyzer
{
    private const string DefaultFactorySuffix = "Factory";
    private const string FactorySuffixPropertyName = "FactorySuffix";

    private static readonly SymbolDisplayFormat NamespaceFormat = FullyQualifiedFormat.WithGlobalNamespaceStyle(
        SymbolDisplayGlobalNamespaceStyle.Omitted
    );

    public static UnionAnalysisResult? AnalyzeUnion(
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var root = (INamedTypeSymbol)context.TargetSymbol;

        if (root.TypeKind != TypeKind.Class)
        {
            return null;
        }

        var attribute = context.Attributes[0];
        var firstAttribute = root.GetAttributes().First(candidate =>
            SymbolEqualityComparer.Default.Equals(candidate.AttributeClass, attribute.AttributeClass)
        );
        var attributeLocation = attribute.ApplicationSyntaxReference;
        var firstLocation = firstAttribute.ApplicationSyntaxReference;

        if (attributeLocation?.SyntaxTree != firstLocation?.SyntaxTree
            || attributeLocation?.Span != firstLocation?.Span
        )
        {
            return null;
        }

        var enclosingUnion = FindEnclosingClosedUnion(root, attribute.AttributeClass);

        if (enclosingUnion is not null)
        {
            var location = attributeLocation?.GetSyntax(cancellationToken).GetLocation()
                ?? ((TypeDeclarationSyntax)context.TargetNode).Identifier.GetLocation();
            var diagnostic = CreateNestedClosedUnion(
                location,
                typeName: root.Name,
                enclosingUnionName: enclosingUnion.Name
            );

            return new UnionAnalysisResult.Failure(ImmutableArray.Create(diagnostic));
        }

        if (context.TargetNode is not RecordDeclarationSyntax)
        {
            var declaration = (ClassDeclarationSyntax)context.TargetNode;
            var diagnostic = CreateNonRecordRoot(declaration.Identifier.GetLocation(), root.Name);

            return new UnionAnalysisResult.Failure(ImmutableArray.Create(diagnostic));
        }

        if (root.ContainingType is not null)
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var union = AnalyzeRecord(
            root,
            compilation,
            diagnostics,
            canCache: EmptyCaseCache.IsEnabled(attribute),
            cancellationToken
        );

        if (diagnostics.Count > 0)
        {
            return new UnionAnalysisResult.Failure(diagnostics.ToImmutable());
        }

        if (union is null || union.Cases.IsEmpty)
        {
            return null;
        }

        var factoryNameResult = AnalyzeFactoryName(root, attribute, context, cancellationToken);

        if (factoryNameResult is FactoryNameAnalysisResult.Failure failure)
        {
            return new UnionAnalysisResult.Failure(ImmutableArray.Create(failure.Error));
        }

        var factory = ((FactoryNameAnalysisResult.Success)factoryNameResult).Value;
        var model = new UnionGenerationModel(HintNameHelper.GetTypeHintName(root), union, factory);

        return new UnionAnalysisResult.Success(model);
    }

    private static INamedTypeSymbol? FindEnclosingClosedUnion(INamedTypeSymbol type, INamedTypeSymbol? attributeType)
    {
        var comparer = SymbolEqualityComparer.Default;
        var enclosingType = type.ContainingType;

        while (enclosingType is not null)
        {
            if (enclosingType.GetAttributes().Any(attribute => comparer.Equals(attribute.AttributeClass, attributeType)))
            {
                return enclosingType;
            }

            enclosingType = enclosingType.ContainingType;
        }

        return null;
    }

    private static FactoryNameAnalysisResult AnalyzeFactoryName(
        INamedTypeSymbol root,
        AttributeData attribute,
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken
    )
    {
        var suffixArgument = attribute.NamedArguments.FirstOrDefault(argument =>
        {
            return argument.Key == FactorySuffixPropertyName;
        });
        var suffix = suffixArgument.Value.Value as string;
        var factoryName = root.Name + (string.IsNullOrEmpty(suffix) ? DefaultFactorySuffix : suffix);
        var factoryNameLocation = ((RecordDeclarationSyntax)context.TargetNode).Identifier.GetLocation();

        if (!string.IsNullOrEmpty(suffix)
            && attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is AttributeSyntax
            {
                ArgumentList: { } argumentList,
            }
        )
        {
            var suffixSyntax = argumentList.Arguments.FirstOrDefault(argument =>
            {
                return argument.NameEquals?.Name.Identifier.ValueText == FactorySuffixPropertyName;
            });

            if (suffixSyntax is not null)
            {
                factoryNameLocation = suffixSyntax.Expression.GetLocation();
            }
        }

        if (!SyntaxFacts.IsValidIdentifier(factoryName))
        {
            var diagnostic = CreateInvalidFactoryName(factoryNameLocation, factoryName);

            return new FactoryNameAnalysisResult.Failure(diagnostic);
        }

        var factoryIdentifier = UnionRecord.EscapeIdentifier(factoryName);
        var containingNamespace = root.ContainingNamespace;
        var namespaceName = containingNamespace.IsGlobalNamespace
            ? null
            : containingNamespace.ToDisplayString(NamespaceFormat);
        var factorySimpleName = SyntaxFactory.ParseToken(factoryIdentifier).ValueText;
        var factoryQualifiedName = namespaceName is null ? factorySimpleName : $"{namespaceName}.{factorySimpleName}";
        var typeArgumentList = root.Arity == 0 ? "" : $"<{new string(',', root.Arity - 1)}>";
        var metadataName = root.Arity == 0 ? factorySimpleName : $"{factorySimpleName}`{root.Arity}";
        var factory = new FactoryName(
            NamespaceName: namespaceName,
            Identifier: factoryIdentifier,
            QualifiedName: factoryQualifiedName + typeArgumentList,
            NameLocation: factoryNameLocation
        );

        var compilation = context.SemanticModel.Compilation;
        var compilationNamespace = compilation.GetCompilationNamespace(containingNamespace) ?? containingNamespace;
        var existingMember = compilationNamespace.GetMembers(factorySimpleName).FirstOrDefault(member =>
        {
            return member is INamespaceSymbol
                || member is INamedTypeSymbol existingType
                && existingType.MetadataName == metadataName
                && compilation.IsSymbolAccessibleWithin(existingType, compilation.Assembly);
        });

        if (existingMember is not null)
        {
            var diagnostic = CreateExistingFactoryNameConflict(factory, existingMember);

            return new FactoryNameAnalysisResult.Failure(diagnostic);
        }

        return new FactoryNameAnalysisResult.Success(factory);
    }

    private static UnionRecord? AnalyzeRecord(
        INamedTypeSymbol type,
        Compilation compilation,
        ImmutableArray<Diagnostic>.Builder diagnostics,
        bool canCache,
        CancellationToken cancellationToken
    )
    {
        var declarations = type
            .DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax(cancellationToken))
            .OfType<RecordDeclarationSyntax>()
            .ToArray();

        foreach (var declaration in declarations)
        {
            if (!declaration.Modifiers.Any(PartialKeyword))
            {
                diagnostics.Add(CreateMissingPartial(declaration.Identifier.GetLocation(), type.Name));
            }
        }

        var fileLocalDeclaration = declarations.FirstOrDefault(declaration =>
        {
            return declaration.Modifiers.Any(modifier => modifier.Text == "file");
        });

        if (fileLocalDeclaration is not null)
        {
            if (type.ContainingType is null)
            {
                diagnostics.Add(CreateFileLocalRoot(fileLocalDeclaration.Identifier.GetLocation(), type.Name));
            }

            return null;
        }

        var canCacheSubtree = canCache && EmptyCaseCache.AllowsCaching(type, declarations, cancellationToken);
        var caseTypes = type
            .GetTypeMembers()
            .Where(static nestedType => nestedType is
            {
                IsRecord: true,
                TypeKind: TypeKind.Class,
            })
            .ToArray();
        var cases = ImmutableArray.CreateBuilder<UnionRecord>();
        var hasUnsupportedCase = false;

        foreach (var caseType in caseTypes)
        {
            var unionCase = AnalyzeRecord(
                caseType,
                compilation,
                diagnostics,
                canCacheSubtree,
                cancellationToken
            );

            if (unionCase is null)
            {
                hasUnsupportedCase = true;

                continue;
            }

            cases.Add(unionCase);
        }

        if (caseTypes.Length > 0)
        {
            ReportShadowedTypeParameters(type, diagnostics);
            ReportReservedDispatchNames(type, diagnostics);
            ReportConflictingCallbackParameterNames(type, caseTypes, diagnostics);
        }

        var accessibilityDeclaration = declarations.FirstOrDefault(declaration => declaration.Modifiers.Any(modifier =>
        {
            return modifier.Kind()
                is PublicKeyword
                or InternalKeyword
                or PrivateKeyword
                or ProtectedKeyword;
        }));
        var isCase = type.ContainingType is not null;
        var isInaccessibleFromFactory = type.DeclaredAccessibility
            is Accessibility.Private
            or Accessibility.Protected
            or Accessibility.ProtectedAndInternal;

        if (isCase && accessibilityDeclaration is not null && isInaccessibleFromFactory)
        {
            diagnostics.Add(CreateInaccessibleCase(accessibilityDeclaration.Identifier.GetLocation(), type.Name));
        }

        if (isCase && caseTypes.Length == 0 && type.Arity != 0)
        {
            diagnostics.Add(CreateGenericLeaf(type.Locations[0], type.Name));
            return null;
        }

        if (hasUnsupportedCase)
        {
            return null;
        }

        var addsAccessibilityModifier = accessibilityDeclaration is null;

        // 접근 제한자를 생략한 케이스는 네임스페이스의 팩토리에서 참조할 수 있도록 공개한다.
        var isPublic = (isCase && addsAccessibilityModifier) || type.DeclaredAccessibility == Accessibility.Public;
        var parameters = isCase && cases.Count == 0
            ? AnalyzeFactoryParameters(type.Name, declarations, compilation, diagnostics, cancellationToken)
            : ImmutableArray<FactoryParameter>.Empty;

        return new UnionRecord(
            Name: type.Name,
            QualifiedName: type.ToDisplayString(FullyQualifiedFormat),
            TypeParameters: TypeParameterList.Create(type.TypeParameters),
            Dispatch: caseTypes.Length == 0 ? null : DispatchSignature.Create(type, caseTypes),
            AddAccessibilityModifier: addsAccessibilityModifier,
            IsPublic: isPublic,
            Cases: cases.ToImmutable(),
            CacheInstance: canCacheSubtree && isCase && cases.Count == 0 && parameters.IsEmpty,
            Parameters: parameters
        );
    }

    private static void ReportShadowedTypeParameters(
        INamedTypeSymbol branch,
        ImmutableArray<Diagnostic>.Builder diagnostics
    )
    {
        // partial 선언은 타입 매개변수 이름을 바꿀 수 없어 기반 타입에 바깥 매개변수를 적을 수 없다.
        foreach (var parameter in branch.TypeParameters)
        {
            for (var outer = branch.ContainingType; outer is not null; outer = outer.ContainingType)
            {
                if (outer.TypeParameters.Any(candidate => candidate.Name == parameter.Name))
                {
                    diagnostics.Add(CreateShadowedTypeParameter(
                        location: parameter.Locations[0],
                        parameterName: parameter.Name,
                        branchName: branch.Name,
                        enclosingRecordName: outer.Name
                    ));

                    break;
                }
            }
        }
    }

    private static void ReportReservedDispatchNames(
        INamedTypeSymbol type,
        ImmutableArray<Diagnostic>.Builder diagnostics
    )
    {
        if (type.ContainingType is null && type.Name is SwitchMethodName or MatchMethodName)
        {
            diagnostics.Add(CreateReservedDispatchName(
                location: type.Locations[0],
                reservedName: type.Name,
                recordName: type.Name
            ));
        }

        foreach (var member in type.GetMembers())
        {
            if (member.Name is not (SwitchMethodName or MatchMethodName))
            {
                continue;
            }

            var location = member.Locations.FirstOrDefault(static location => location.IsInSource);

            if (location is not null)
            {
                diagnostics.Add(CreateReservedDispatchName(
                    location,
                    reservedName: member.Name,
                    recordName: type.Name
                ));
            }
        }
    }

    private static void ReportConflictingCallbackParameterNames(
        INamedTypeSymbol type,
        INamedTypeSymbol[] caseTypes,
        ImmutableArray<Diagnostic>.Builder diagnostics
    )
    {
        var casesByParameterName = caseTypes.GroupBy(
            keySelector: caseType => GetCamelCaseName(caseType.Name),
            comparer:StringComparer.Ordinal
        );

        foreach (var matchingCases in casesByParameterName)
        {
            var parameterName = matchingCases.Key;
            var conflictsWithState = parameterName == StateParameterName;

            if (!conflictsWithState && matchingCases.Count() == 1)
            {
                continue;
            }

            foreach (var caseType in matchingCases)
            {
                diagnostics.Add(CreateCallbackParameterNameConflict(
                    location: caseType.Locations[0],
                    caseName: caseType.Name,
                    parameterName,
                    recordName: type.Name,
                    conflictsWithState
                ));
            }
        }
    }

    private static ImmutableArray<FactoryParameter> AnalyzeFactoryParameters(
        string caseName,
        RecordDeclarationSyntax[] declarations,
        Compilation compilation,
        ImmutableArray<Diagnostic>.Builder diagnostics,
        CancellationToken cancellationToken
    )
    {
        var parameterList = declarations
            .Select(declaration => declaration.ParameterList)
            .FirstOrDefault(list => list is not null);

        if (parameterList is null || parameterList.Parameters.Count == 0)
        {
            return ImmutableArray<FactoryParameter>.Empty;
        }

        var semanticModel = compilation.GetSemanticModel(parameterList.SyntaxTree);

        var parameters = parameterList.Parameters
            .Select(parameter => semanticModel.GetDeclaredSymbol(parameter, cancellationToken))
            .OfType<IParameterSymbol>()
            .ToArray();
        var parametersByName = parameters.GroupBy(
            keySelector: parameter => GetCamelCaseName(parameter.Name),
            comparer: StringComparer.Ordinal
        );

        foreach (var matchingParameters in parametersByName)
        {
            if (matchingParameters.Count() == 1)
            {
                continue;
            }

            foreach (var parameter in matchingParameters)
            {
                diagnostics.Add(CreateFactoryParameterNameConflict(
                    location: parameter.Locations[0],
                    caseName,
                    originalName: parameter.Name,
                    parameterName: matchingParameters.Key
                ));
            }
        }

        return parameters.Select(FactoryParameter.Create).ToImmutableArray();
    }
}
