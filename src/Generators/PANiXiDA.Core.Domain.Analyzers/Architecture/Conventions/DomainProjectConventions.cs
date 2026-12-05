using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class DomainProjectConventions
{
    internal const string AssemblySuffix = ".Domain";
    private const string ScalarEventPayloadOption = "pdomain.require_scalar_event_payload";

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

        if (values.DomainEvent && ScalarPayloadLocation(context, type) is { } payloadLocation)
        {
            EventPayloadAnalysis.Analyze(context, type, payloadLocation, scalars);
        }
    }

    private static bool ChecksSealing(INamedTypeSymbol type, ArchitectureTypes types, DomainValueKinds values) =>
        values.HasRules && !types.IsSynchronousCollection(type) && !types.IsCollectionView(type);

    private static Location? ScalarPayloadLocation(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        var options = context.Options.AnalyzerConfigOptionsProvider;
        return type.Locations.FirstOrDefault(location => SourceDeclarations.IsAuthored(context, location)
            && (options.GetOptions(location.SourceTree!).TryGetValue(ScalarEventPayloadOption, out var value)
                ? string.Equals(value, bool.TrueString, StringComparison.OrdinalIgnoreCase)
                : DomainArchitectureAnalyzer.IsEnabled(options.GlobalOptions, ScalarEventPayloadOption)));
    }
}
