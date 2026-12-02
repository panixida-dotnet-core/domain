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
    private static readonly DiagnosticDescriptor AggregateState = new(
        "PDOMAIN001",
        "Aggregate state must use domain types",
        "Aggregate member '{0}' must store only value objects, strongly typed IDs, enumerations, or entities",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EntityState = new(
        "PDOMAIN002",
        "Entity state must use domain values",
        "Entity member '{0}' must store only value objects, strongly typed IDs, or enumerations",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WritableState = new(
        "PDOMAIN003",
        "Domain state must be encapsulated",
        "Domain member '{0}' {1}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MutableCollection = new(
        "PDOMAIN004",
        "Public domain collections must use read-only types",
        "Public domain member '{0}' declares a mutable collection type",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnprotectedCollection = new(
        "PDOMAIN005",
        "Exposed domain collections must be protected",
        "Domain member '{0}' must expose collections through a standard read-only view, immutable collection, or frozen collection",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NestedAggregate = new(
        "PDOMAIN006",
        "Aggregate roots cannot store aggregate roots",
        "Aggregate member '{0}' must reference aggregate roots by ID",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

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

            var analysis = new CompilationAnalysis(types);
            start.RegisterSymbolAction(analysis.AnalyzeType, SymbolKind.NamedType);
            start.RegisterOperationAction(analysis.AnalyzeReturn, OperationKind.Return, OperationKind.YieldReturn);
            start.RegisterOperationAction(analysis.AnalyzeFieldInitializer, OperationKind.FieldInitializer);
            start.RegisterOperationAction(analysis.AnalyzePropertyInitializer, OperationKind.PropertyInitializer);
            start.RegisterOperationAction(analysis.AnalyzeAssignmentOperation,
                OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment, OperationKind.DeconstructionAssignment);
            start.RegisterCompilationEndAction(analysis.ReportBaseCollectionViolations);
        });
    }

    private sealed class CompilationAnalysis(DomainStateTypes types)
    {
        private static readonly ImmutableDictionary<string, string?> WrapReturnProperties =
            ImmutableDictionary<string, string?>.Empty.Add(nameof(List<>.AsReadOnly), null);

        private readonly DomainCollectionProtection protection = new(types);
        private readonly ConcurrentDictionary<(Location Location, string Id, string Member), byte> reported = new();
        private readonly ConcurrentDictionary<ISymbol, byte> effectiveSourceBaseMembers = new(SymbolEqualityComparer.Default);
        private readonly ConcurrentQueue<(ISymbol Member, Location Location, bool CanWrapReturn)> pendingBaseViolations = new();

        public void AnalyzeType(SymbolAnalysisContext context)
        {
            if (context.Symbol is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } type
                || !types.IsEntity(type))
            {
                return;
            }

            var isAggregate = types.IsAggregateRoot(type);
            var overrides = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            for (var current = type; current.BaseType is not null; current = current.BaseType)
            {
                TrackEffectiveBaseMembers(context.Compilation, current, overrides);
                AnalyzeDeclaredMembers(context, current, type, isAggregate);
            }
        }

        private void TrackEffectiveBaseMembers(Compilation compilation, INamedTypeSymbol declaration, HashSet<ISymbol> overrides)
        {
            var isSourceBase = SymbolEqualityComparer.Default.Equals(declaration.ContainingAssembly, compilation.Assembly)
                && !types.IsEntity(declaration);
            foreach (var member in declaration.GetMembers())
            {
                if (member is IMethodSymbol { OverriddenMethod: { } overridden })
                {
                    overrides.Add(overridden.OriginalDefinition);
                }

                if (isSourceBase)
                {
                    var accessor = member is IPropertySymbol property ? property.GetMethod : member;
                    if (accessor is not null && !overrides.Contains(accessor.OriginalDefinition))
                    {
                        effectiveSourceBaseMembers.TryAdd(member.OriginalDefinition, 0);
                    }
                }
            }
        }

        public void AnalyzeReturn(OperationAnalysisContext context)
        {
            var operation = (IReturnOperation)context.Operation;
            if (operation.ReturnedValue is { } value && context.ContainingSymbol is IMethodSymbol method && IsExposed(method)
                && (method.MethodKind == MethodKind.PropertyGet || IsValueReturningMethod(method))
                && !IsWithinNestedCallable(operation))
            {
                AnalyzeExpression(context, method.AssociatedSymbol ?? method, value, isReturn: operation.Kind == OperationKind.Return);
            }
        }

        private bool CanWrapReturn(IOperation value)
        {
            return value is IConversionOperation
            {
                IsImplicit: true,
                Conversion.IsReference: true,
                Type: INamedTypeSymbol target,
                Operand.Type: INamedTypeSymbol list
            } conversion
                && conversion.Operand is IFieldReferenceOperation or ILocalReferenceOperation or IParameterReferenceOperation
                && types.IsReadOnlyCollectionInterface(target)
                && types.IsListType(list)
                && list.Locations.All(location => location.IsInMetadata)
                && !types.ContainsUnprotectedCollection(list.TypeArguments[0]);
        }

        public void AnalyzeFieldInitializer(OperationAnalysisContext context)
        {
            var initializer = (IFieldInitializerOperation)context.Operation;
            foreach (var field in initializer.InitializedFields.Where(IsExposed))
            {
                AnalyzeExpression(context, field, initializer.Value);
            }
        }

        public void AnalyzePropertyInitializer(OperationAnalysisContext context)
        {
            var initializer = (IPropertyInitializerOperation)context.Operation;
            foreach (var property in initializer.InitializedProperties.Where(HasExposedGetter))
            {
                AnalyzeExpression(context, property, initializer.Value);
            }
        }

        public void AnalyzeAssignmentOperation(OperationAnalysisContext context)
        {
            var assignment = (IAssignmentOperation)context.Operation;
            var info = assignment is IDeconstructionAssignmentOperation
                ? assignment.SemanticModel.GetDeconstructionInfo((AssignmentExpressionSyntax)assignment.Syntax)
                : default;
            AnalyzeAssignment(context, assignment.Target, assignment.Value, assignment.Value.Type, info,
                assignment.Value.Syntax.GetLocation());
        }

        public void ReportBaseCollectionViolations(CompilationAnalysisContext context)
        {
            foreach (var (member, location, canWrapReturn) in pendingBaseViolations)
            {
                if (effectiveSourceBaseMembers.ContainsKey(member.OriginalDefinition))
                {
                    Report(context.ReportDiagnostic, UnprotectedCollection, location, member,
                        properties: canWrapReturn ? WrapReturnProperties : null);
                }
            }
        }

        private void AnalyzeDeclaredMembers(
            SymbolAnalysisContext context, INamedTypeSymbol declaration, INamedTypeSymbol entity, bool isAggregate)
        {
            var isSource = SymbolEqualityComparer.Default.Equals(declaration.ContainingAssembly, context.Compilation.Assembly);
            var members = declaration.GetMembers();
            var backedProperties = new HashSet<ISymbol>(
                members.OfType<IFieldSymbol>().Select(field => field.AssociatedSymbol).OfType<IPropertySymbol>(),
                SymbolEqualityComparer.Default);

            foreach (var member in members)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var displayMember = member is IFieldSymbol { AssociatedSymbol: IPropertySymbol property } ? property : member;
                var location = displayMember.Locations.FirstOrDefault(item => item.IsInSource)
                    ?? entity.Locations.First(item => item.IsInSource);

                if (isSource && member is IFieldSymbol { IsStatic: false, AssociatedSymbol: not IEventSymbol } field)
                {
                    AnalyzeStateField(context, field, displayMember, location, isAggregate);
                }

                if (!member.IsImplicitlyDeclared)
                {
                    AnalyzeMember(context, member, backedProperties.Contains(member), isSource, location);
                }
            }
        }

        private void AnalyzeStateField(
            SymbolAnalysisContext context, IFieldSymbol field, ISymbol displayMember, Location location, bool isAggregate)
        {
            if (isAggregate && types.ContainsAggregateRoot(field.Type))
            {
                Report(context.ReportDiagnostic, NestedAggregate, location, displayMember);
            }
            else if (!types.IsAllowedState(field.Type, isAggregate))
            {
                Report(context.ReportDiagnostic, isAggregate ? AggregateState : EntityState, location, displayMember);
            }
        }

        private void AnalyzeMember(
            SymbolAnalysisContext context, ISymbol member, bool hasBackingField, bool isSource, Location location)
        {
            switch (member)
            {
                case IFieldSymbol field:
                    AnalyzeField(context, field, location);
                    break;
                case IPropertySymbol property:
                    AnalyzeProperty(context, property, hasBackingField, isSource, location);
                    break;
                case IMethodSymbol method when IsValueReturningMethod(method):
                    AnalyzeMethod(context, method, location);
                    break;
            }
        }

        private void AnalyzeField(SymbolAnalysisContext context, IFieldSymbol field, Location location)
        {
            if (!field.IsReadOnly && !field.IsConst && IsExposed(field))
            {
                Report(context.ReportDiagnostic, WritableState, location, field, "must not expose a writable field");
            }

            AnalyzeCollectionSignature(context, field, field.Type, field, location);
        }

        private void AnalyzeProperty(
            SymbolAnalysisContext context, IPropertySymbol property, bool hasBackingField, bool isSource, Location location)
        {
            if (isSource && !property.IsStatic && (hasBackingField || property.SetMethod is not null)
                && (property.GetMethod?.DeclaredAccessibility != Accessibility.Public
                    || property.SetMethod is not { DeclaredAccessibility: Accessibility.Private, IsInitOnly: false }))
            {
                Report(context.ReportDiagnostic, WritableState, location, property, "must have a public getter and an explicit private setter");
            }
            else if (property.SetMethod is { } setter && IsExposed(setter))
            {
                Report(context.ReportDiagnostic, WritableState, location, property, "must not expose a setter or init accessor");
            }
            else if (property is { ReturnsByRef: true, GetMethod: { } getter } && IsExposed(getter))
            {
                Report(context.ReportDiagnostic, WritableState, location, property, "must not return a writable reference");
            }

            if (property.GetMethod is { } readAccessor)
            {
                AnalyzeCollectionSignature(context, property, property.Type, readAccessor, location);
            }
        }

        private void AnalyzeMethod(SymbolAnalysisContext context, IMethodSymbol method, Location location)
        {
            if (method.ReturnsByRef && IsExposed(method))
            {
                Report(context.ReportDiagnostic, WritableState, location, method, "must not return a writable reference");
            }

            AnalyzeCollectionSignature(context, method, method.ReturnType, method, location);
        }

        private void AnalyzeCollectionSignature(
            SymbolAnalysisContext context, ISymbol member, ITypeSymbol declaredType, ISymbol access, Location location)
        {
            if (access.DeclaredAccessibility == Accessibility.Public && types.ContainsMutableCollection(declaredType))
            {
                Report(context.ReportDiagnostic, MutableCollection, location, member);
            }
        }

        private void AnalyzeAssignment(
            OperationAnalysisContext context,
            IOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (ILocalReferenceOperation Local, ImmutableArray<int> Path)? tupleLocal = null)
        {
            if (target is ITupleOperation tuple)
            {
                AnalyzeDeconstruction(context, tuple, value, valueType, info, location, tupleLocal);
                return;
            }

            var member = GetExposedStorage(target);
            if (member is not null && (value is not null || valueType is not null))
            {
                if (value is not null && SymbolEqualityComparer.Default.Equals(value.Type, target.Type))
                {
                    AnalyzeExpression(context, member, value);
                }
                else
                {
                    var projection = (valueType!, target.Type!, info.Conversion.GetValueOrDefault().MethodSymbol);
                    var knownExposure = tupleLocal is { } source
                        ? protection.ExposesTupleLocalComponent(source.Local, source.Path, valueType!, target.Type!) : null;
                    AnalyzeCollectionValue(context, member, value, projection, location, knownExposure: knownExposure);
                }
            }
        }

        private void AnalyzeDeconstruction(
            OperationAnalysisContext context,
            ITupleOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (ILocalReferenceOperation Local, ImmutableArray<int> Path)? tupleLocal)
        {
            switch (value)
            {
                case ILocalReferenceOperation { Local.Type.IsTupleType: true } local
                    when DomainCollectionProtection.ReadStableTupleLocal(local) is { } initializer:
                    AnalyzeDeconstructedElements(context, target, initializer, valueType, info, location);
                    break;
                case IConversionOperation { OperatorMethod: null } conversion:
                    AnalyzeDeconstruction(context, target, conversion.Operand, conversion.Operand.Type, info, location, tupleLocal);
                    break;
                case IConditionalOperation conditional:
                    var whenFalse = conditional.WhenFalse!;
                    AnalyzeDeconstruction(context, target, conditional.WhenTrue, conditional.WhenTrue.Type, info, location, tupleLocal);
                    AnalyzeDeconstruction(context, target, whenFalse, whenFalse.Type, info, location, tupleLocal);
                    break;
                case ISwitchExpressionOperation switchExpression:
                    foreach (var armValue in switchExpression.Arms.Select(arm => arm.Value))
                    {
                        AnalyzeDeconstruction(context, target, armValue, armValue.Type, info, location, tupleLocal);
                    }

                    break;
                default:
                    AnalyzeDeconstructedElements(context, target, value, valueType, info, location, tupleLocal);
                    break;
            }
        }

        private void AnalyzeDeconstructedElements(
            OperationAnalysisContext context,
            ITupleOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (ILocalReferenceOperation Local, ImmutableArray<int> Path)? tupleLocal = null)
        {
            if (info.Nested.IsDefaultOrEmpty)
            {
                return;
            }

            if (value is ITupleOperation tupleValue)
            {
                for (var index = 0; index < info.Nested.Length; index++)
                {
                    var element = tupleValue.Elements[index];
                    AnalyzeAssignment(context, target.Elements[index], element, element.Type, info.Nested[index], element.Syntax.GetLocation());
                }

                return;
            }

            if (value is ILocalReferenceOperation { Local.Type.IsTupleType: true } local)
            {
                tupleLocal = (local, []);
            }

            var elementTypes = info.Method is { } method
                ? method.Parameters.Select(parameter => parameter.Type)
                : ((INamedTypeSymbol)valueType!).TupleElements.Select(element => element.Type);
            var position = 0;
            foreach (var elementType in elementTypes)
            {
                (ILocalReferenceOperation Local, ImmutableArray<int> Path)? field = tupleLocal is { } source && info.Method is null
                    ? (source.Local, source.Path.Add(position)) : null;
                AnalyzeAssignment(context, target.Elements[position], null, elementType, info.Nested[position], location, field);
                position++;
            }
        }

        private void AnalyzeExpression(OperationAnalysisContext context, ISymbol member, IOperation value, bool isReturn = false)
        {
            AnalyzeCollectionValue(context, member, value, default, value.Syntax.GetLocation(), isReturn);
        }

        private void AnalyzeCollectionValue(
            OperationAnalysisContext context,
            ISymbol member,
            IOperation? value,
            (ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Operator) projection,
            Location location,
            bool isReturn = false,
            bool? knownExposure = null)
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

            if (!(knownExposure ?? ExposesCollectionValue(value, projection)))
            {
                return;
            }

            var canWrapReturn = isReturn && value is not null && CanWrapReturn(value);
            if (isEntity)
            {
                Report(context.ReportDiagnostic, UnprotectedCollection, location, member,
                    properties: canWrapReturn ? WrapReturnProperties : null);
            }
            else
            {
                pendingBaseViolations.Enqueue((member, location, canWrapReturn));
            }
        }

        private bool ExposesCollectionValue(IOperation? value, (ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Operator) projection)
        {
            if (value is null)
            {
                return protection.ExposesUnprotectedProjection(projection.Source, projection.Target, projection.Operator);
            }

            return projection.Target is null ? protection.ExposesUnprotectedCollection(value)
                : protection.ExposesConvertedValue(value, projection.Target, projection.Operator);
        }

        private void Report(
            Action<Diagnostic> report,
            DiagnosticDescriptor descriptor,
            Location location,
            ISymbol member,
            string? reason = null,
            ImmutableDictionary<string, string?>? properties = null)
        {
            var name = member.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            if (reported.TryAdd((location, descriptor.Id, name), 0))
            {
                report(Diagnostic.Create(descriptor, location, properties, name, reason));
            }
        }

        private static ISymbol? GetExposedStorage(IOperation target)
        {
            return target switch
            {
                IFieldReferenceOperation { Field: var field } when IsExposed(field) => field,
                IPropertyReferenceOperation { Property: var property } when HasExposedGetter(property) && HasBackingField(property) => property,
                IParameterReferenceOperation
                {
                    Parameter: { RefKind: RefKind.Out or RefKind.Ref, ContainingSymbol: IMethodSymbol method },
                    Parent: not ISimpleAssignmentOperation { IsRef: true }
                } when IsExposed(method) => method,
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
    }
}
