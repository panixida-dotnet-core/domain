using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.State;

public sealed partial class DomainStateAnalyzer
{
    private sealed partial class CompilationAnalysis
    {
        private const string WritableFieldMessage = "must not expose a writable field";
        private const string PrivateSetterRequiredMessage = "must have a public getter and an explicit private setter";
        private const string SetterExposedMessage = "must not expose a setter or init accessor";
        private const string WritableReferenceMessage = "must not return a writable reference";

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
                Report(context.ReportDiagnostic, WritableState, location, field, WritableFieldMessage);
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
                Report(context.ReportDiagnostic, WritableState, location, property, PrivateSetterRequiredMessage);
            }
            else if (property.SetMethod is { } setter && IsExposed(setter))
            {
                Report(context.ReportDiagnostic, WritableState, location, property, SetterExposedMessage);
            }
            else if (property is { ReturnsByRef: true, GetMethod: { } getter } && IsExposed(getter))
            {
                Report(context.ReportDiagnostic, WritableState, location, property, WritableReferenceMessage);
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
                Report(context.ReportDiagnostic, WritableState, location, method, WritableReferenceMessage);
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
    }
}
