using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

internal sealed class ImmutableStateAnalysis(
    ArchitectureTypes types, ImmutableScalars scalars,
    Action<ISymbol, string, ImmutableDictionary<string, string?>?> report, CancellationToken cancellationToken)
{
    private const string CollectionMessage = "State member '{0}' must use a standard immutable or frozen collection (found '{1}')";
    private const string PolymorphicMessage = "State member '{0}' must use an immutable scalar, value type, or sealed class (found '{1}')";
    private const string ExpandingTypeMessage = "State member '{0}' has recursively expanding state type '{1}'";
    private const string SetterMessage = "State property '{0}' must not declare a setter; only get or init is allowed";
    private const string ReferenceMessage = "State member '{0}' must not return a writable reference";
    private const string ReadonlyMessage = "State field '{0}' must be readonly";

    internal static readonly ImmutableDictionary<string, string?> ReadonlyFixProperties =
        ImmutableDictionary<string, string?>.Empty.Add(ArchitectureDiagnosticProperties.ReadonlyField, null);

    internal static readonly ImmutableDictionary<string, string?> SealFixProperties =
        ImmutableDictionary<string, string?>.Empty.Add(ArchitectureDiagnosticProperties.SealClass, null);

    private readonly HashSet<ISymbol> visited = new(SymbolEqualityComparer.Default);
    private readonly ConstructedTypePath path = new();

    internal static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol type, Location root,
        DomainValueKinds values, ArchitectureMetadata metadata)
    {
        foreach (var rule in GetRules(type, values))
        {
            ReportViolations(context, type, root, rule, metadata.Types, metadata.Scalars);
        }
    }

    private static IEnumerable<DiagnosticDescriptor> GetRules(INamedTypeSymbol type, DomainValueKinds values)
    {
        if (values.Identifier)
        {
            yield return ArchitectureRules.ImmutableIdentifier;
        }

        if (!type.IsAbstract && values.ValueObject)
        {
            yield return ArchitectureRules.ImmutableValueObject;
        }

        if (!type.IsAbstract && values.Enumeration)
        {
            yield return ArchitectureRules.ImmutableEnumeration;
        }

        if (values.DomainEvent)
        {
            yield return ArchitectureRules.ImmutableDomainEvent;
        }
    }

    private static void ReportViolations(SymbolAnalysisContext context, INamedTypeSymbol type,
        Location root, DiagnosticDescriptor rule, ArchitectureTypes types, ImmutableScalars scalars)
    {
        var analysis = new ImmutableStateAnalysis(types, scalars,
            (member, message, properties) =>
            {
                var authored = SourceDeclarations.GetEditableLocation(context, member, types);
                context.ReportDiagnostic(Diagnostic.Create(rule, authored ?? root, authored is null ? null : properties, message));
            },
            context.CancellationToken);
        analysis.Visit(type, type);
    }

    internal void Visit(ITypeSymbol type, ISymbol member)
    {
        cancellationToken.ThrowIfCancellationRequested();
        type = ArchitectureTypes.UnwrapNullable(type);

        if (type.TypeKind == TypeKind.Error || scalars.Contains(type) || !visited.Add(type))
        {
            return;
        }

        if (!path.TryEnter(type))
        {
            Report(member, ExpandingTypeMessage, member, type);
            return;
        }

        VisitType(type, member);
        path.Leave();
    }

    private void VisitType(ITypeSymbol type, ISymbol member)
    {
        if (types.IsImmutableCollection(type))
        {
            foreach (var argument in ((INamedTypeSymbol)type).TypeArguments)
            {
                Visit(argument, member);
            }
        }
        else if (types.IsSynchronousCollection(type) || types.IsCollectionView(type))
        {
            Report(member, CollectionMessage, member, type);
        }
        else if (type is not INamedTypeSymbol || !type.IsValueType && !type.IsSealed)
        {
            var properties = SymbolEqualityComparer.Default.Equals(type, member) && type.TypeKind == TypeKind.Class
                ? SealFixProperties
                : null;
            report(member, Format(PolymorphicMessage, member, type), properties);
        }
        else
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                CheckMembers(current);
            }
        }
    }

    private void CheckMembers(ITypeSymbol type)
    {
        foreach (var member in type.GetMembers().Where(member => !member.IsStatic))
        {
            switch (member)
            {
                case IPropertySymbol property:
                    if (property.SetMethod is { IsInitOnly: false })
                    {
                        Report(property, SetterMessage, property);
                    }

                    if (property.ReturnsByRef)
                    {
                        Report(property, ReferenceMessage, property);
                    }

                    break;
                case IMethodSymbol { ReturnsByRef: true, AssociatedSymbol: null } method:
                    Report(method, ReferenceMessage, method);
                    break;
                case IFieldSymbol field:
                    CheckField(field);
                    break;
            }
        }
    }

    private void CheckField(IFieldSymbol field)
    {
        var owner = field.AssociatedSymbol ?? field;
        if (!field.IsReadOnly && field.AssociatedSymbol is not IPropertySymbol { SetMethod.IsInitOnly: false })
        {
            var properties = field.IsImplicitlyDeclared ? null : ReadonlyFixProperties;
            report(owner, Format(ReadonlyMessage, owner), properties);
        }

        Visit(field.Type, owner);
    }

    private void Report(ISymbol member, string message, params object[] arguments) =>
        report(member, Format(message, arguments), null);

    private static string Format(string message, params object[] arguments) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, message, arguments);
}
