using System.Collections.Concurrent;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Generators.State;

/// <summary>
/// Checks state declarations and collection exposure in domain entities and aggregate roots.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainStateAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "DomainState";

    private static readonly DiagnosticDescriptor AggregateState = new(
        "PDOMAIN001",
        "Aggregate state must use domain types",
        "Aggregate member '{0}' must store only value objects, strongly typed IDs, enumerations, or entities",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EntityState = new(
        "PDOMAIN002",
        "Entity state must use domain values",
        "Entity member '{0}' must store only value objects, strongly typed IDs, or enumerations",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WritableState = new(
        "PDOMAIN003",
        "Domain state must be encapsulated",
        "Domain member '{0}' {1}",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MutableCollection = new(
        "PDOMAIN004",
        "Public domain collections must use read-only types",
        "Public domain member '{0}' declares a mutable collection type",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnprotectedCollection = new(
        "PDOMAIN005",
        "Exposed domain collections must be protected",
        "Domain member '{0}' must expose collections through a standard read-only view, immutable collection, or frozen collection",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NestedAggregate = new(
        "PDOMAIN006",
        "Aggregate roots cannot store aggregate roots",
        "Aggregate member '{0}' must reference aggregate roots by ID",
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [AggregateState, EntityState, WritableState, MutableCollection, UnprotectedCollection, NestedAggregate];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var types = new DomainStateTypes(start.Compilation);
            if (!types.HasEntityContract)
            {
                return;
            }

            var protection = new DomainCollectionProtection(types);
            var reported = new ConcurrentDictionary<(Location Location, string Id, string Member), byte>();
            var sourceBases = new ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default);
            var pendingBaseViolations = new ConcurrentQueue<(ISymbol Member, Location Location)>();

            start.RegisterSymbolAction(symbol => AnalyzeType(symbol, types, sourceBases, reported), SymbolKind.NamedType);
            start.RegisterOperationAction(operation =>
                AnalyzeCollectionOperation(operation, types, protection, pendingBaseViolations, reported),
                OperationKind.Return, OperationKind.YieldReturn, OperationKind.FieldInitializer, OperationKind.PropertyInitializer,
                OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment, OperationKind.DeconstructionAssignment);
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var (member, location) in pendingBaseViolations)
                {
                    if (sourceBases.ContainsKey(member.ContainingType.OriginalDefinition))
                    {
                        ReportOnce(end.ReportDiagnostic, reported, UnprotectedCollection, location, member);
                    }
                }
            });
        });
    }

    private static void AnalyzeType(
        SymbolAnalysisContext context,
        DomainStateTypes types,
        ConcurrentDictionary<ISymbol, byte> sourceBases,
        ConcurrentDictionary<(Location Location, string Id, string Member), byte> reported)
    {
        if (context.Symbol is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } type
            || !types.IsEntity(type))
        {
            return;
        }

        var isAggregate = types.IsAggregateRoot(type);
        for (var current = type; current.BaseType is not null; current = current.BaseType)
        {
            var isSource = SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, context.Compilation.Assembly);
            if (isSource && !types.IsEntity(current))
            {
                sourceBases.TryAdd(current.OriginalDefinition, 0);
            }

            var members = current.GetMembers();
            var backedProperties = new HashSet<ISymbol>(
                members.OfType<IFieldSymbol>().Select(field => field.AssociatedSymbol).OfType<IPropertySymbol>(),
                SymbolEqualityComparer.Default);

            foreach (var member in members)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var displayMember = member is IFieldSymbol { AssociatedSymbol: IPropertySymbol property } ? property : member;
                var location = displayMember.Locations.FirstOrDefault(item => item.IsInSource)
                    ?? type.Locations.First(item => item.IsInSource);

                if (isSource && member is IFieldSymbol { IsStatic: false, AssociatedSymbol: not IEventSymbol } field)
                {
                    if (isAggregate && types.ContainsAggregateRoot(field.Type))
                    {
                        Report(NestedAggregate, location, displayMember);
                    }
                    else if (!types.IsAllowedState(field.Type, isAggregate))
                    {
                        Report(isAggregate ? AggregateState : EntityState, location, displayMember);
                    }
                }

                if (!member.IsImplicitlyDeclared)
                {
                    AnalyzeMember(member, backedProperties.Contains(member), isSource, location);
                }
            }
        }

        void AnalyzeMember(ISymbol member, bool hasBackingField, bool isSource, Location location)
        {
            switch (member)
            {
                case IFieldSymbol field:
                    if (!field.IsReadOnly && !field.IsConst && IsExposed(field))
                    {
                        Report(WritableState, location, field, "must not expose a writable field");
                    }

                    AnalyzeCollectionSignature(field, field.Type, field, location);
                    break;
                case IPropertySymbol property:
                    if (isSource && !property.IsStatic && (hasBackingField || property.SetMethod is not null)
                        && (property.GetMethod?.DeclaredAccessibility != Accessibility.Public
                            || property.SetMethod is not { DeclaredAccessibility: Accessibility.Private, IsInitOnly: false }))
                    {
                        Report(WritableState, location, property, "must have a public getter and an explicit private setter");
                    }
                    else if (property.SetMethod is { } setter && IsExposed(setter))
                    {
                        Report(WritableState, location, property, "must not expose a setter or init accessor");
                    }
                    else if (property is { ReturnsByRef: true, GetMethod: { } getter } && IsExposed(getter))
                    {
                        Report(WritableState, location, property, "must not return a writable reference");
                    }

                    if (property.GetMethod is { } readAccessor)
                    {
                        AnalyzeCollectionSignature(property, property.Type, readAccessor, location);
                    }

                    break;
                case IMethodSymbol method when IsValueReturningMethod(method):
                    if (method.ReturnsByRef && IsExposed(method))
                    {
                        Report(WritableState, location, method, "must not return a writable reference");
                    }

                    AnalyzeCollectionSignature(method, method.ReturnType, method, location);
                    break;
            }
        }

        void AnalyzeCollectionSignature(ISymbol member, ITypeSymbol type, ISymbol access, Location location)
        {
            if (access.DeclaredAccessibility == Accessibility.Public && types.ContainsMutableCollection(type))
            {
                Report(MutableCollection, location, member);
            }
        }

        void Report(DiagnosticDescriptor descriptor, Location location, ISymbol member, string? reason = null)
        {
            ReportOnce(context.ReportDiagnostic, reported, descriptor, location, member, reason);
        }
    }

    private static void AnalyzeCollectionOperation(
        OperationAnalysisContext context,
        DomainStateTypes types,
        DomainCollectionProtection protection,
        ConcurrentQueue<(ISymbol Member, Location Location)> pendingBaseViolations,
        ConcurrentDictionary<(Location Location, string Id, string Member), byte> reported)
    {
        switch (context.Operation)
        {
            case IReturnOperation { ReturnedValue: { } value }
                when context.ContainingSymbol is IMethodSymbol method && IsExposed(method)
                    && (method.MethodKind == MethodKind.PropertyGet || IsValueReturningMethod(method))
                    && !IsWithinNestedCallable(context.Operation):
                Analyze(method.AssociatedSymbol ?? method, value);
                break;
            case IFieldInitializerOperation initializer:
                foreach (var field in initializer.InitializedFields.Where(IsExposed))
                {
                    Analyze(field, initializer.Value);
                }

                break;
            case IPropertyInitializerOperation initializer:
                foreach (var property in initializer.InitializedProperties.Where(HasExposedGetter))
                {
                    Analyze(property, initializer.Value);
                }

                break;
            case IAssignmentOperation assignment:
                var info = assignment is IDeconstructionAssignmentOperation
                    ? assignment.SemanticModel.GetDeconstructionInfo((AssignmentExpressionSyntax)assignment.Syntax)
                    : default;
                AnalyzeAssignment(assignment.Target, assignment.Value, assignment.Value.Type, info, assignment.Value.Syntax.GetLocation());
                break;
        }

        void AnalyzeAssignment(IOperation target, IOperation? value, ITypeSymbol? valueType, DeconstructionInfo info, Location location)
        {
            if (target is not ITupleOperation targetTuple)
            {
                var member = GetExposedStorage(target);
                if (member is not null && (value is not null || valueType is not null))
                {
                    if (value is not null)
                    {
                        Analyze(member, value);
                    }
                    else
                    {
                        AnalyzeCore(member, null, (valueType!, target.Type!, info.Conversion.GetValueOrDefault().MethodSymbol), location);
                    }
                }

                return;
            }

            switch (value)
            {
                case IConversionOperation { OperatorMethod: null } conversion:
                    AnalyzeAssignment(target, conversion.Operand, conversion.Operand.Type, info, location);
                    return;
                case IConditionalOperation conditional:
                    var whenFalse = conditional.WhenFalse!;
                    AnalyzeAssignment(target, conditional.WhenTrue, conditional.WhenTrue.Type, info, location);
                    AnalyzeAssignment(target, whenFalse, whenFalse.Type, info, location);
                    return;
                case ISwitchExpressionOperation switchExpression:
                    foreach (var arm in switchExpression.Arms)
                    {
                        AnalyzeAssignment(target, arm.Value, arm.Value.Type, info, location);
                    }

                    return;
            }

            if (info.Nested.IsDefaultOrEmpty)
            {
                return;
            }

            if (value is ITupleOperation tupleValue)
            {
                for (var index = 0; index < info.Nested.Length; index++)
                {
                    var element = tupleValue.Elements[index];
                    AnalyzeAssignment(targetTuple.Elements[index], element, element.Type, info.Nested[index], element.Syntax.GetLocation());
                }

                return;
            }

            var elementTypes = info.Method is { } method
                ? method.Parameters.Select(parameter => parameter.Type)
                : ((INamedTypeSymbol)valueType!).TupleElements.Select(element => element.Type);
            var position = 0;
            foreach (var elementType in elementTypes)
            {
                AnalyzeAssignment(targetTuple.Elements[position], null, elementType, info.Nested[position], location);
                position++;
            }
        }

        void Analyze(ISymbol member, IOperation value)
        {
            AnalyzeCore(member, value, default, value.Syntax.GetLocation());
        }

        void AnalyzeCore(
            ISymbol member,
            IOperation? value,
            (ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Operator) projection,
            Location location)
        {
            var owner = member.ContainingType;
            if (owner.TypeKind != TypeKind.Class)
            {
                return;
            }

            var isEntity = types.IsEntity(owner);
            if (!isEntity && (owner.IsSealed || !SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, context.Compilation.Assembly)))
            {
                return;
            }

            if (!(value is not null
                ? protection.ExposesUnprotectedCollection(value)
                : protection.ExposesUnprotectedProjection(projection.Source, projection.Target, projection.Operator)))
            {
                return;
            }

            if (isEntity)
            {
                ReportOnce(context.ReportDiagnostic, reported, UnprotectedCollection, location, member);
            }
            else
            {
                pendingBaseViolations.Enqueue((member, location));
            }
        }
    }

    private static ISymbol? GetExposedStorage(IOperation target)
    {
        return target switch
        {
            IFieldReferenceOperation { Field: var field } when IsExposed(field) => field,
            IPropertyReferenceOperation { Property: var property } when HasExposedGetter(property) && HasBackingField(property) => property,
            _ => null
        };
    }

    private static bool HasExposedGetter(IPropertySymbol property)
    {
        return property.GetMethod is { } getter && IsExposed(getter);
    }

    private static bool HasBackingField(IPropertySymbol property)
    {
        return property.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property));
    }

    private static bool IsValueReturningMethod(IMethodSymbol method)
    {
        return !method.ReturnsVoid && method.MethodKind is MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation
            or MethodKind.UserDefinedOperator or MethodKind.Conversion;
    }

    private static bool IsExposed(ISymbol member)
    {
        return member.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal
            || member is IMethodSymbol { ExplicitInterfaceImplementations.IsEmpty: false }
            || member is IMethodSymbol { AssociatedSymbol: IPropertySymbol { ExplicitInterfaceImplementations.IsEmpty: false } };
    }

    private static bool IsWithinNestedCallable(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ILocalFunctionOperation or IAnonymousFunctionOperation)
            {
                return true;
            }
        }

        return false;
    }

    private static void ReportOnce(
        Action<Diagnostic> report,
        ConcurrentDictionary<(Location Location, string Id, string Member), byte> reported,
        DiagnosticDescriptor descriptor,
        Location location,
        ISymbol member,
        string? reason = null)
    {
        var name = member.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        if (reported.TryAdd((location, descriptor.Id, name), 0))
        {
            report(Diagnostic.Create(descriptor, location, name, reason));
        }
    }
}
