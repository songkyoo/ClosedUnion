using Microsoft.CodeAnalysis;

using static Macaron.Union.ClosedUnionGeneratedNames;
using static Macaron.Union.UnionRecord;

namespace Macaron.Union;

internal sealed record DispatchSignature(
    TypeParameterList TypeParameters,
    string StateType,
    string ResultType,
    string CaseValueName,
    DispatchSignature.DispatchCase[] Cases
)
{
    public sealed record DispatchCase(string TypeName, string CallbackParameterName);

    public static DispatchSignature Create(INamedTypeSymbol record, INamedTypeSymbol[] cases)
    {
        var usedNames = new HashSet<string>(StringComparer.Ordinal) { StateParameterName };

        for (var current = record; current is not null; current = current.ContainingType)
        {
            usedNames.UnionWith(current.TypeParameters.Select(parameter => parameter.Name));
        }

        usedNames.UnionWith(cases.Select(type => GetCamelCaseName(type.Name)));

        var stateType = AllocateName("TState");
        var resultType = AllocateName("TResult");
        var caseValueName = AllocateName("caseValue");
        var parameters = cases.SelectMany(type => type.TypeParameters).ToArray();
        var names = new Dictionary<ITypeParameterSymbol, string>(SymbolEqualityComparer.Default);

        foreach (var parameter in parameters)
        {
            names.Add(parameter, AllocateName(parameter.Name));
        }

        var dispatchCases = cases
            .Select(type => new DispatchCase(
                TypeName: TypeParameterList.FormatType(type, names),
                CallbackParameterName: EscapeIdentifier(GetCamelCaseName(type.Name))
            ))
            .ToArray();

        return new DispatchSignature(
            TypeParameterList.Create(parameters, names),
            stateType,
            resultType,
            caseValueName,
            dispatchCases
        );

        #region Local Functions
        string AllocateName(string name)
        {
            while (!usedNames.Add(name))
            {
                name += "_";
            }

            return EscapeIdentifier(name);
        }
        #endregion
    }
}
