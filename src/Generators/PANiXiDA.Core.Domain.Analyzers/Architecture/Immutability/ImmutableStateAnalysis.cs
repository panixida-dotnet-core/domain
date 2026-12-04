using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

internal sealed class ImmutableStateAnalysis(
    SymbolAnalysisContext context, Location root, DiagnosticDescriptor rule, ArchitectureTypes types, ImmutableScalars scalars)
{
    private const string CollectionMessage = "State member '{0}' must use a standard immutable or frozen collection (found '{1}')";
    private const string PolymorphicMessage = "State member '{0}' must use an immutable scalar, value type, or sealed class (found '{1}')";
    private const string ExpandingTypeMessage = "State member '{0}' has recursively expanding state type '{1}'";
    private const string SetterMessage = "State property '{0}' must not declare a setter; only get or init is allowed";
    private const string ReferenceMessage = "State member '{0}' must not return a writable reference";
    private const string ReadonlyMessage = "State field '{0}' must be readonly";

    private static readonly ImmutableDictionary<string, string?> ReadonlyFixProperties =
        ImmutableDictionary<string, string?>.Empty.Add(ArchitectureDiagnosticProperties.ReadonlyField, null);

    private readonly HashSet<ISymbol> visited = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, ITypeSymbol> active = new(SymbolEqualityComparer.Default);

    internal static void ReportViolations(SymbolAnalysisContext context, INamedTypeSymbol type,
        Location root, DiagnosticDescriptor rule, ArchitectureTypes types, ImmutableScalars scalars)
    {
        new ImmutableStateAnalysis(context, root, rule, types, scalars).Visit(type, type);
    }

    private void Visit(ITypeSymbol type, ISymbol member)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        type = ArchitectureTypes.UnwrapNullable(type);

        if (type.TypeKind == TypeKind.Error || IsScalar(type) || !visited.Add(type))
        {
            return;
        }

        var definition = type.OriginalDefinition;
        active.TryGetValue(definition, out var ancestor);
        if (ancestor is not null && !ArchitectureTypes.ContainsArgument(ancestor, type))
        {
            Report(member, ExpandingTypeMessage, member, type);
            return;
        }

        active[definition] = type;
        VisitType(type, member);

        if (ancestor is null)
        {
            active.Remove(definition);
        }
        else
        {
            active[definition] = ancestor;
        }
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
            Report(member, PolymorphicMessage, member, type);
        }
        else
        {
            for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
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
            context.ReportDiagnostic(Diagnostic.Create(rule, DeclarationAnalysis.LocationFor(owner, root), properties,
                string.Format(System.Globalization.CultureInfo.InvariantCulture, ReadonlyMessage, owner)));
        }

        Visit(field.Type, owner);
    }

    private void Report(ISymbol member, string message, params object[] arguments)
    {
        context.ReportDiagnostic(Diagnostic.Create(rule, DeclarationAnalysis.LocationFor(member, root),
            string.Format(System.Globalization.CultureInfo.InvariantCulture, message, arguments)));
    }

    private bool IsScalar(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum
        || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
            or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16
            or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr or SpecialType.System_Single or SpecialType.System_Double
            or SpecialType.System_Decimal or SpecialType.System_String or SpecialType.System_DateTime
        || scalars.Contains(type);
}
