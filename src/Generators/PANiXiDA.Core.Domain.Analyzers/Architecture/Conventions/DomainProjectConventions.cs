using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal sealed class DomainProjectConventions(CSharpCompilation compilation)
{
    private static readonly ImmutableDictionary<string, string?> GeneratedConstructorProperties =
        ImmutableDictionary<string, string?>.Empty.Add(ArchitectureDiagnosticProperties.GeneratedConstructor, null);

    private readonly ArchitectureMetadata metadata = new(compilation);

    internal void Analyze(SymbolAnalysisContext context)
    {
        var symbol = (INamedTypeSymbol)context.Symbol;
        var declaration = symbol.DeclaringSyntaxReferences[0];
        var type = metadata.ResolveType(declaration, context.CancellationToken);
        var authored = SourceDeclarations.GetEditableLocation(context, type, metadata.Types);
        var root = authored ?? SourceDeclarations.GetSourceLocation(type)!;
        FeatureVisibility.Analyze(context, type, root, metadata.Types);
        StaticStateAnalysis.Analyze(context, type, metadata.Types, metadata.Scalars);
        var concreteClass = type is { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false };
        var values = authored is null || concreteClass ? DomainValueKinds.Classify(type, metadata.Types) : default;
        if (authored is null && values.HasRules)
        {
            ImmutableStateAnalysis.Analyze(context, type, root, values, metadata);
        }

        if (!concreteClass)
        {
            return;
        }

        if (!type.IsSealed && (authored is null || !ChecksSealing(type, metadata.Types, values)))
        {
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.ConcreteDomainClass, root,
                authored is null ? null : ImmutableStateAnalysis.SealFixProperties, type));
        }

        if ((authored is null || !values.Identifier) && IsDomainObject(type))
        {
            ReportConstructors(context, type, authored, root);
        }

        if (values.DomainEvent)
        {
            EventPayloadAnalysis.Analyze(context, type, root, metadata.Scalars);
        }
    }

    private bool IsDomainObject(INamedTypeSymbol type) =>
        metadata.Types.IsEntity(type) || metadata.Types.IsAggregateRoot(type)
        || metadata.Types.IsValueObject(type) || metadata.Types.IsEnumeration(type);

    private void ReportConstructors(SymbolAnalysisContext context, INamedTypeSymbol type, Location? authored, Location root)
    {
        foreach (var constructor in type.InstanceConstructors.Where(constructor => constructor.DeclaredAccessibility != Accessibility.Private))
        {
            var editable = SourceDeclarations.GetEditableLocation(context, constructor, metadata.Types);
            var location = editable ?? root;
            var generated = editable is null && (!constructor.IsImplicitlyDeclared || authored is null);
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.DomainObjectConstructor, location,
                generated ? GeneratedConstructorProperties : null, constructor));
        }
    }

    private static bool ChecksSealing(INamedTypeSymbol type, ArchitectureTypes types, DomainValueKinds values) =>
        values.HasRules && !types.IsSynchronousCollection(type) && !types.IsCollectionView(type);
}
