using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool ExposesCopy(IWithOperation copy, ImmutableHashSet<ISymbol> replaced,
        Dictionary<IOperation, Dictionary<ImmutableHashSet<ISymbol>, bool>>? exposures = null)
    {
        var type = copy.Type!;
        if (ExposesInitializer(copy.Initializer, replaced)
            || (type.IsRecord ? types.ContainsMutableCollection(type) : HasUnprotectedType(type)))
        {
            return true;
        }

        return ExposesCopiedInitializer(copy.Operand, WithAssignedMembers(replaced, copy.Initializer), exposures ?? []);
    }

    private bool ExposesCopiedInitializer(IOperation operation, ImmutableHashSet<ISymbol> replaced,
        Dictionary<IOperation, Dictionary<ImmutableHashSet<ISymbol>, bool>> exposures)
    {
        operation = ResolveStableMethodLocal(ResolveProjectionSource(operation));
        if (!exposures.TryGetValue(operation, out var results))
        {
            results = new(new ImmutableSetComparer<ISymbol>());
            exposures.Add(operation, results);
        }

        if (results.TryGetValue(replaced, out var cached))
        {
            return cached;
        }

        var exposes = operation switch
        {
            IWithOperation copy => ExposesCopy(copy, replaced, exposures),
            IAnonymousObjectCreationOperation anonymous => ExposesAnonymousInitializer(anonymous, replaced),
            IObjectCreationOperation creation => ExposesCreation(creation, replaced),
            IConversionOperation { OperatorMethod: null } conversion => ExposesCopiedInitializer(conversion.Operand, replaced, exposures),
            IConditionalOperation conditional => ExposesCopiedInitializer(conditional.WhenTrue, replaced, exposures)
                || ExposesCopiedInitializer(conditional.WhenFalse!, replaced, exposures),
            ICoalesceOperation coalesce => ExposesCopiedInitializer(coalesce.Value, replaced, exposures)
                || ExposesCopiedInitializer(coalesce.WhenNull, replaced, exposures),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesCopiedInitializer(arm.Value, replaced, exposures)),
            _ => operation.Type is { IsRecord: true } type
                && HasUnprotectedType(type) && HasUnknownRecordMembers(type, [], replaced)
        };
        results[replaced] = exposes;
        return exposes;
    }

    private bool ExposesCreation(IObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        var type = creation.Type!;
        if (type.IsTupleType)
        {
            return ExposesTupleCreation(creation, replaced);
        }

        if (types.IsReferenceTuple(type) || types.IsKeyValuePair(type))
        {
            return creation.Arguments.Any(argument => ExposesUnprotectedCollection(argument.Value));
        }

        if (types.IsReadOnlyWrapper(type) || types.IsReadOnlyView(type))
        {
            return types.ContainsMutableCollection(type) || ExposesCopiedConstructorElements(creation);
        }

        if (ExposesInitializer(creation.Initializer, replaced))
        {
            return true;
        }

        if (!type.IsRecord)
        {
            return HasUnprotectedType(type) || ExposesErasedPayload(type, creation.Arguments);
        }

        var overwritten = WithAssignedMembers(replaced, creation.Initializer);
        var constants = ReadArgumentConstants(creation.Arguments);
        if (HasUnprotectedType(type)
            && (types.ContainsMutableCollection(type) || HasUnknownRecordMembers(type,
                creation.Arguments.SelectMany(argument => GetPositionalProperties(argument, constants)), overwritten)))
        {
            return true;
        }

        if (type.Locations.Any(location => location.IsInMetadata))
        {
            return creation.Arguments.Any(argument => ExposesUnprotectedCollection(argument.Value));
        }

        var hasErasedArguments = DomainStateTypes.GetTypeArguments(type).Any(types.HasErasedType);
        return creation.Arguments.Any(argument => ExposesRecordArgument(argument, constants, overwritten, hasErasedArguments));
    }

    private bool HasUnknownRecordMembers(
        ITypeSymbol type, IEnumerable<IPropertySymbol> properties, ImmutableHashSet<ISymbol> overwritten)
    {
        var known = overwritten.Concat(properties)
            .Select(member => member.OriginalDefinition).ToImmutableHashSet(SymbolEqualityComparer.Default);
        if (known.IsEmpty)
        {
            return true;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IFieldSymbol { IsStatic: false } field && HasUnprotectedType(field.Type)
                    && !known.Contains((field.AssociatedSymbol ?? field).OriginalDefinition))
                {
                    return true;
                }

                if (member is IPropertySymbol { IsStatic: false, GetMethod: { } getter } property
                    && IsReadable(getter) && HasUnprotectedType(property.Type) && !known.Contains(property.OriginalDefinition))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool ExposesRecordArgument(IArgumentOperation argument, ImmutableDictionary<ISymbol, BoundConstant?> constants,
        ImmutableHashSet<ISymbol> replaced, bool hasErasedArguments)
    {
        var properties = GetPositionalProperties(argument, constants).ToArray();
        return properties.Length == 0
            ? hasErasedArguments && ExposesErasedArgument(argument)
            : properties.Any(property => !replaced.OfType<IPropertySymbol>().Any(member => SameProperty(member, property)))
                && ExposesUnprotectedCollection(argument.Value);
    }

    private static IEnumerable<IPropertySymbol> GetPositionalProperties(IArgumentOperation argument,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        return GetPositionalProperties(argument.Parameter, argument.SemanticModel!.Compilation, constants);
    }

    private static IEnumerable<IPropertySymbol> GetPositionalProperties(IParameterSymbol? parameter, Compilation compilation,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        if (parameter is null)
        {
            return [];
        }

        var declarations = parameter.DeclaringSyntaxReferences.Select(reference => (reference.SyntaxTree, reference.Span)).ToArray();
        return parameter.ContainingType.GetMembers(parameter.Name).OfType<IPropertySymbol>()
            .Where(property => property.DeclaringSyntaxReferences.Any(reference =>
                declarations.Contains((reference.SyntaxTree, reference.Span))))
            .Concat(GetForwardedPositionalProperties(parameter, compilation, constants));
    }

    private static IEnumerable<IPropertySymbol> GetForwardedPositionalProperties(IParameterSymbol parameter, Compilation compilation,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        var record = parameter.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<ParameterSyntax>().SelectMany(syntax => syntax.Ancestors().Take(2))
            .OfType<RecordDeclarationSyntax>().FirstOrDefault();
        if (record?.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault() is not { } initializer)
        {
            return [];
        }

        var model = compilation.GetSemanticModel(initializer.SyntaxTree);
        if (model.GetOperation(initializer) is not IInvocationOperation invocation)
        {
            return [];
        }

        var baseConstants = ReadArgumentConstants(invocation.Arguments, ReadConstant);
        return invocation.Arguments.Where(argument => ReadValueAlternatives(argument.Value, ReadConstant).OfType<IParameterReferenceOperation>()
                .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter.OriginalDefinition, parameter.OriginalDefinition)))
            .SelectMany(argument => GetPositionalProperties(argument.Parameter, compilation, baseConstants));

        BoundConstant? ReadConstant(IParameterSymbol input) => constants.GetValueOrDefault(input.OriginalDefinition);
    }

    private static ImmutableHashSet<ISymbol> WithAssignedMembers(
        ImmutableHashSet<ISymbol> replaced, IObjectOrCollectionInitializerOperation? initializer)
    {
        return initializer is null
            ? replaced
            : replaced.Union(initializer.Initializers.OfType<ISimpleAssignmentOperation>()
                .Select(assignment => GetAssignedMember(assignment.Target)).OfType<ISymbol>());
    }

    private bool ExposesInitializer(IObjectOrCollectionInitializerOperation? initializer, ImmutableHashSet<ISymbol>? replaced = null)
    {
        return initializer?.Initializers.Any(operation => operation switch
        {
            ISimpleAssignmentOperation assignment => IsRetainedInitializerMember(assignment.Target, replaced)
                && (ExposesUnprotectedCollection(assignment.Value)
                    || assignment.Target is IPropertyReferenceOperation property
                        && property.Arguments.Any(item => ExposesUnprotectedCollection(item.Value))),
            IInvocationOperation invocation => invocation.Arguments.Any(item => ExposesUnprotectedCollection(item.Value)),
            IMemberInitializerOperation member => IsRetainedInitializerMember(member.InitializedMember, replaced)
                && ExposesInitializer(member.Initializer),
            _ => false
        }) == true;
    }

    private static bool IsRetainedInitializerMember(IOperation operation, ImmutableHashSet<ISymbol>? replaced)
    {
        return IsReadableInitializerMember(operation)
            && (replaced is null || GetAssignedMember(operation) is not { } member || !replaced.Contains(member));
    }

    private static ISymbol? GetAssignedMember(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation { Arguments.IsEmpty: true } property => property.Property,
            IFieldReferenceOperation field => field.Field,
            _ => null
        };
    }

    private static bool IsReadableInitializerMember(IOperation operation)
    {
        if (operation is IArrayElementReferenceOperation)
        {
            return true;
        }

        ISymbol? member = operation switch
        {
            IPropertyReferenceOperation property => property.Property.GetMethod,
            IFieldReferenceOperation field => field.Field,
            _ => null
        };
        return IsReadable(member);
    }

    private static bool IsReadable(ISymbol? member)
    {
        return member?.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;
    }
}
