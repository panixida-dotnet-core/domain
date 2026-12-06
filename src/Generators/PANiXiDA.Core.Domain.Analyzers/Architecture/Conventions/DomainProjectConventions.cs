using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class DomainProjectConventions
{
    internal const string AssemblySuffix = ".Domain";

    internal static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol type, Location root,
        ArchitectureTypes types, ImmutableScalars scalars, DomainValueKinds values)
    {
        StaticStateAnalysis.Analyze(context, type, types, scalars);
        if (type is not { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false })
        {
            return;
        }

        if (!type.IsSealed && !ChecksSealing(type, types, values))
        {
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.ConcreteDomainClass, root,
                ImmutableStateAnalysis.SealFixProperties, type));
        }

        if (!values.Identifier && (types.IsEntity(type) || types.IsAggregateRoot(type)
            || types.IsValueObject(type) || types.IsEnumeration(type)))
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (constructor.DeclaredAccessibility != Accessibility.Private)
                {
                    context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.DomainObjectConstructor,
                        SourceDeclarations.GetAuthoredLocation(context, constructor) ?? root, constructor));
                }
            }
        }

        if (values.DomainEvent)
        {
            EventPayloadAnalysis.Analyze(context, type, root, scalars);
        }
    }

    private static bool ChecksSealing(INamedTypeSymbol type, ArchitectureTypes types, DomainValueKinds values) =>
        values.HasRules && !types.IsSynchronousCollection(type) && !types.IsCollectionView(type);
}
