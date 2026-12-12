using Microsoft.CodeAnalysis;

namespace Macaron.Union;

internal static class ClosedUnionDiagnostics
{
    #region Fields
    private static readonly DiagnosticDescriptor MustBePartial = new(
        id: "MCU0001",
        title: "Closed union record must be partial",
        messageFormat: "Closed union record '{0}' must be declared partial.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor LeafMustBeNonGeneric = new(
        id: "MCU0002",
        title: "Closed union leaf must be non-generic",
        messageFormat: "Closed union leaf '{0}' must not declare type parameters.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ReservedDispatchName = new(
        id: "MCU0003",
        title: "Name reserved for closed union dispatch",
        messageFormat: "The name '{0}' is reserved for generated closed union methods on '{1}'.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ConflictingCallbackParameterName = new(
        id: "MCU0004",
        title: "Closed union callback parameter name conflicts",
        messageFormat: "Case '{0}' generates the callback parameter name '{1}', which conflicts with {2} on '{3}'.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ConflictingFactoryName = new(
        id: "MCU0005",
        title: "Closed union factory type name conflicts",
        messageFormat: "The factory type name '{0}' conflicts with {1}.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor UnsupportedRootDeclaration = new(
        id: "MCU0006",
        title: "Unsupported closed union root declaration",
        messageFormat: "Closed union root '{0}' {1}.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor NestedClosedUnion = new(
        id: "MCU0007",
        title: "ClosedUnion cannot be applied inside another closed union",
        messageFormat: "Type '{0}' cannot declare ClosedUnion inside closed union '{1}'.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor InvalidFactoryName = new(
        id: "MCU0008",
        title: "Invalid closed union factory type name",
        messageFormat: "The factory type name '{0}' is not a valid C# identifier.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor InaccessibleCase = new(
        id: "MCU0009",
        title: "Closed union case is inaccessible from its factory",
        messageFormat: "Closed union case '{0}' must be accessible from its generated factory.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ConflictingFactoryParameterName = new(
        id: "MCU0010",
        title: "Closed union factory parameter name conflicts",
        messageFormat: "Parameter '{0}' of case '{1}' generates the factory parameter name '{2}', which conflicts with another parameter.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    private static readonly DiagnosticDescriptor ShadowedTypeParameter = new(
        id: "MCU0011",
        title: "Closed union branch hides an enclosing type parameter",
        messageFormat: "Type parameter '{0}' of branch '{1}' hides a type parameter of enclosing record '{2}'.",
        category: "Usage",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
    #endregion

    #region Methods
    public static Diagnostic CreateMissingPartial(Location location, string recordName)
    {
        return Diagnostic.Create(MustBePartial, location, recordName);
    }

    public static Diagnostic CreateGenericLeaf(Location location, string recordName)
    {
        return Diagnostic.Create(LeafMustBeNonGeneric, location, recordName);
    }

    public static Diagnostic CreateReservedDispatchName(Location location, string reservedName, string recordName)
    {
        return Diagnostic.Create(ReservedDispatchName, location, reservedName, recordName);
    }

    public static Diagnostic CreateCallbackParameterNameConflict(
        Location location,
        string caseName,
        string parameterName,
        string recordName,
        bool conflictsWithState
    )
    {
        var conflict = conflictsWithState ? "the state parameter" : "another case";
        return Diagnostic.Create(
            ConflictingCallbackParameterName,
            location,
            caseName,
            parameterName,
            conflict,
            recordName
        );
    }

    public static Diagnostic CreateExistingFactoryNameConflict(FactoryName factory, INamespaceOrTypeSymbol existingMember)
    {
        var conflictingDeclaration = existingMember is INamespaceSymbol ? "an existing namespace" : "an existing type";
        return CreateFactoryNameConflict(factory, conflictingDeclaration);
    }

    public static Diagnostic CreateGeneratedFactoryNameConflict(FactoryName factory)
    {
        return CreateFactoryNameConflict(factory, "another generated factory");
    }

    public static Diagnostic CreateNonRecordRoot(Location location, string typeName)
    {
        return Diagnostic.Create(UnsupportedRootDeclaration, location, typeName, "must be declared as a record class");
    }

    public static Diagnostic CreateFileLocalRoot(Location location, string typeName)
    {
        return Diagnostic.Create(UnsupportedRootDeclaration, location, typeName, "cannot be file-local");
    }

    public static Diagnostic CreateNestedClosedUnion(Location location, string typeName, string enclosingUnionName)
    {
        return Diagnostic.Create(NestedClosedUnion, location, typeName, enclosingUnionName);
    }

    public static Diagnostic CreateInvalidFactoryName(Location location, string factoryName)
    {
        return Diagnostic.Create(InvalidFactoryName, location, factoryName);
    }

    public static Diagnostic CreateInaccessibleCase(Location location, string caseName)
    {
        return Diagnostic.Create(InaccessibleCase, location, caseName);
    }

    public static Diagnostic CreateFactoryParameterNameConflict(
        Location location,
        string caseName,
        string originalName,
        string parameterName
    )
    {
        return Diagnostic.Create(ConflictingFactoryParameterName, location, originalName, caseName, parameterName);
    }

    public static Diagnostic CreateShadowedTypeParameter(
        Location location,
        string parameterName,
        string branchName,
        string enclosingRecordName
    )
    {
        return Diagnostic.Create(ShadowedTypeParameter, location, parameterName, branchName, enclosingRecordName);
    }

    private static Diagnostic CreateFactoryNameConflict(FactoryName factory, string conflictingDeclaration)
    {
        return Diagnostic.Create(
            descriptor: ConflictingFactoryName,
            location: factory.NameLocation,
            messageArgs:
            [
                factory.QualifiedName,
                conflictingDeclaration
            ]
        );
    }
    #endregion
}
