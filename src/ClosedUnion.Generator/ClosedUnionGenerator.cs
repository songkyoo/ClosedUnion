using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using static Macaron.Union.ClosedUnionDiagnostics;

namespace Macaron.Union;

using UnionAnalysisResult = Result<UnionGenerationModel, ImmutableArray<Diagnostic>>;

[Generator(LanguageNames.CSharp)]
public sealed class ClosedUnionGenerator : IIncrementalGenerator
{
    private const string AttributeMetadataName = "Macaron.Union.ClosedUnionAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var results = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: AttributeMetadataName,
            predicate: static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
            transform: ClosedUnionAnalyzer.AnalyzeUnion
        );

        var duplicateFactoryNames = results
            .Where(static result => result is UnionAnalysisResult.Success)
            .Select(static (result, _) => ((UnionAnalysisResult.Success)result!).Value.Factory.QualifiedName)
            .Collect()
            .Select(static (names, _) => names
                .GroupBy(name => name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToImmutableHashSet(StringComparer.Ordinal)
            );

        context.RegisterSourceOutput(results.Combine(duplicateFactoryNames), EmitUnion);
    }

    private static void EmitUnion(
        SourceProductionContext output,
        (UnionAnalysisResult? Result, ImmutableHashSet<string> ConflictingNames) input
    )
    {
        var (result, conflictingNames) = input;

        if (result is UnionAnalysisResult.Failure failure)
        {
            foreach (var diagnostic in failure.Error)
            {
                output.ReportDiagnostic(diagnostic);
            }

            return;
        }

        if (result is not UnionAnalysisResult.Success { Value: var model })
        {
            return;
        }

        if (conflictingNames.Contains(model.Factory.QualifiedName))
        {
            output.ReportDiagnostic(CreateGeneratedFactoryNameConflict(model.Factory));

            return;
        }

        var text = new ClosedUnionSourceWriter().Write(model);

        output.AddSource(model.HintName, text);
    }
}
