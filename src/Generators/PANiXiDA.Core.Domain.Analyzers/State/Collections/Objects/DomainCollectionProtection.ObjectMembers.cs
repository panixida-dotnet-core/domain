using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool ExposesProperty(IPropertyReferenceOperation property) => ExposesKnownProperty(property)
        ?? (!types.IsDefaultComparer(property.Property) && HasUnprotectedType(property.Type));

    private bool? ExposesKnownProperty(IPropertyReferenceOperation property)
    {
        var values = ReadKnownPropertyValues(property).ToArray();
        if (values.Any(value => value is not null))
        {
            return values.Any(value => value is null ? HasUnprotectedType(property.Type) : ExposesUnprotectedCollection(value));
        }

        if ((ExposesIndexedProperty(property) ?? ExposesIndexedPairMember(property, filterType: null)) is { } indexed)
        {
            return indexed;
        }

        if (IsMemorySpan(property))
        {
            return types.ContainsMutableCollection(property.Type!) || ExposesCopiedElements(property.Instance!);
        }

        return ExposesProjectedDictionaryView(property);
    }

    private bool? ExposesIndexedProperty(IPropertyReferenceOperation property)
    {
        if (!property.Property.IsIndexer || property.Arguments.Length != 1)
        {
            return null;
        }

        var type = property.Property.ContainingType;
        if (types.IsMemoryView(type) || IsListIndexer(property.Property))
        {
            return ExposesPositionalElement(property);
        }

        var receiver = ResolveProjectionSource(property.Instance!);
        var index = property.Arguments[0].Value;
        if (IsDictionaryType(type))
        {
            return ExposesIndexedReceiverElement(receiver, property, filterType: null,
                source => ExposesDictionarySourceValue(source, property, index),
                unknownContentsMayExpose: types.HasErasedType(property.Type!) || HasUnprotectedType(property.Type));
        }

        return ExposesProjectedDictionary(receiver, keys: false, selectedKey: index);
    }

    private bool ExposesDictionarySourceValue(IOperation source, IPropertyReferenceOperation property, IOperation index)
    {
        return ReadDictionaryEntries(source) is { } known
            ? ExposesDictionaryValue(known.Entries, known.DefaultComparer, index)
            : ExposesProjectedDictionary(source, keys: false, selectedKey: index) ?? HasUnprotectedType(property.Type);
    }

    private IEnumerable<IOperation?> ReadKnownPropertyValues(IPropertyReferenceOperation property)
    {
        return property.Instance is { } receiver && IsObjectPayloadProperty(property.Property)
            ? ReadObjectMember(receiver, property.Property) : [];
    }

    private bool ExposesAnonymousInitializer(IAnonymousObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        return creation.Initializers.OfType<ISimpleAssignmentOperation>().Any(assignment =>
            IsRetainedInitializerMember(assignment.Target, replaced) && ExposesUnprotectedCollection(assignment.Value));
    }

    private bool IsObjectPayloadProperty(IPropertySymbol property)
    {
        var type = property.ContainingType;
        return type.IsAnonymousType || types.IsKeyValuePair(type) || types.IsReferenceTuple(type)
            || (type.IsRecord && !property.IsIndexer);
    }

    private IEnumerable<IOperation?> ReadObjectMember(IOperation receiver, IPropertySymbol member,
        Dictionary<(IOperation Receiver, IPropertySymbol Member), IOperation?[]>? alternatives = null)
    {
        receiver = ResolveStableMethodLocal(ResolveProjectionSource(receiver));
        var taskResults = ReadTaskResults(receiver);
        if (taskResults.Length > 0)
        {
            return taskResults.SelectMany(result => result is null ? [null] : ReadObjectMember(result, member, alternatives));
        }

        if (types.IsKeyValuePair(member.ContainingType)
            && FindArgumentValue(ReadKeyValuePairArguments(receiver), ReadTupleOrPairMemberOrdinal(member)) is { } pairMember)
        {
            return [pairMember];
        }

        if (receiver is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadObjectMember(conversion.Operand, member, alternatives);
        }

        if (receiver is IPropertyReferenceOperation
            {
                Instance: { } nullable,
                Property: { Name: "Value", ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }
            })
        {
            return ReadObjectMember(nullable, member, alternatives);
        }

        if (!HasMemberDeclaringType(receiver.Type, member.ContainingType))
        {
            return [null];
        }

        return receiver switch
        {
            IAnonymousObjectCreationOperation anonymous => [ReadAssignedProperty(anonymous.Initializers, member)],
            IObjectCreationOperation creation => ReadCreatedObjectMember(creation, member),
            IInvocationOperation invocation => [ReadFactoryObjectMember(invocation, member)],
            IWithOperation copy => ReadAssignedProperty(copy.Initializer.Initializers, member) is { } assigned
                ? [assigned] : ReadObjectMember(copy.Operand, member, alternatives),
            IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation =>
                ReadObjectMemberAlternatives(receiver, member, alternatives ?? []),
            IFieldReferenceOperation { Field.CorrespondingTupleField: not null } field => ReadTupleObjectMember(field, member),
            IPropertyReferenceOperation { Instance: not null } property when IsObjectPayloadProperty(property.Property) =>
                ReadNestedObjectMember(property, member, alternatives),
            _ => [null]
        };
    }

    private IEnumerable<IOperation?> ReadTupleObjectMember(IFieldReferenceOperation field, IPropertySymbol member)
    {
        var (root, path) = ReadTupleMemberPath(field);
        var snapshots = new TupleSnapshots();
        var payloads = ReadSelectorTuplePayloads(field, snapshots) ?? SelectTuplePath(ReadTuplePayloads(root, [], snapshots), path);
        return payloads.SelectMany(payload => payload.KnownExposure is null
            ? payload.Analysis.ReadObjectMember(payload.Value, member) : [null]).DefaultIfEmpty();
    }

    private IOperation?[] ReadObjectMemberAlternatives(IOperation receiver, IPropertySymbol member,
        Dictionary<(IOperation Receiver, IPropertySymbol Member), IOperation?[]> alternatives)
    {
        var key = (receiver, member);
        if (!alternatives.TryGetValue(key, out var values))
        {
            values = [.. ReadValueAlternatives(receiver, ReadProjectionConstant)
                .SelectMany(value => ReadObjectMember(value, member, alternatives)).Distinct()];
            alternatives.Add(key, values);
        }

        return values;
    }

    private IEnumerable<IOperation?> ReadNestedObjectMember(IPropertyReferenceOperation property, IPropertySymbol member,
        Dictionary<(IOperation Receiver, IPropertySymbol Member), IOperation?[]>? alternatives)
    {
        return ReadObjectMember(property.Instance!, property.Property, alternatives)
            .SelectMany(value => value is null || IsTupleFactoryRestValue(property.Property, member, value)
                ? [value] : ReadObjectMember(value, member, alternatives));
    }

    private bool IsTupleFactoryRestValue(IPropertySymbol receiver, IPropertySymbol member, IOperation value)
    {
        return receiver.Name == TupleRest && member.Name == ReferenceTupleMemberNames[0]
            && types.IsReferenceTuple(receiver.ContainingType) && !SymbolEqualityComparer.Default.Equals(receiver.Type, value.Type);
    }

    private IEnumerable<IOperation?> ReadCreatedObjectMember(IObjectCreationOperation creation, IPropertySymbol member)
    {
        if (!member.ContainingType.IsRecord)
        {
            return [FindArgumentValue(creation.Arguments, ReadTupleOrPairMemberOrdinal(member))];
        }

        if (creation.Initializer is { } initializer && ReadAssignedProperty(initializer.Initializers, member) is { } assigned)
        {
            return [assigned];
        }

        if (HasMetadataDeclaration(member.ContainingType))
        {
            return ReadMetadataRecordArguments(creation, member.Type).DefaultIfEmpty();
        }

        var constants = ReadArgumentConstants(creation.Arguments);
        return creation.Arguments.Where(argument => GetPositionalProperties(argument, constants).Any(property => SameProperty(property, member)))
            .Select(argument => argument.Value).DefaultIfEmpty();
    }

    private static IEnumerable<IOperation> ReadMetadataRecordArguments(IObjectCreationOperation creation, ITypeSymbol memberType)
    {
        return IsScalar(UnwrapNullableType(memberType)) ? [] : creation.Arguments.Select(argument => argument.Value)
            .Where(value => ReadTypeFilterMatch(ResolveCollectionValue(value), memberType) != false);
    }

    private static bool HasMetadataDeclaration(ITypeSymbol type) => type.Locations.Any(location => location.IsInMetadata);

    private IOperation? ReadFactoryObjectMember(IInvocationOperation invocation, IPropertySymbol member) =>
        types.IsReferenceTupleFactory(invocation.TargetMethod)
            ? FindArgumentValue(invocation.Arguments, ReadTupleOrPairMemberOrdinal(member)) : null;

    private int ReadTupleOrPairMemberOrdinal(IPropertySymbol member)
    {
        if (types.IsKeyValuePair(member.ContainingType))
        {
            return member.Name == "Key" ? 0 : 1;
        }

        return ReferenceTupleMemberNames.IndexOf(member.Name);
    }

    private static bool HasMemberDeclaringType(ITypeSymbol? receiverType, INamedTypeSymbol declaringType)
    {
        for (var type = receiverType is null ? null : UnwrapNullableType(receiverType); type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, declaringType))
            {
                return true;
            }
        }

        return false;
    }

    private static IOperation? ReadAssignedProperty(ImmutableArray<IOperation> initializers, IPropertySymbol property)
    {
        return initializers.OfType<ISimpleAssignmentOperation>().LastOrDefault(assignment =>
            assignment.Target is IPropertyReferenceOperation reference && SameProperty(reference.Property, property))?.Value;
    }

    private static bool SameProperty(IPropertySymbol left, IPropertySymbol right)
    {
        return SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition);
    }

    private bool? ExposesIndexedPairMember(IPropertyReferenceOperation property, ITypeSymbol? filterType)
    {
        if (property.Instance is null || !types.IsKeyValuePair(property.Property.ContainingType))
        {
            return null;
        }

        var access = ResolveSelectorLocal(ResolveProjectionValue(property.Instance));
        return ReadIndexedAccess(access) is { } cell ? CheckKnownIndexedValues(access, cell, ExposesMember) : null;

        bool ExposesMember(DomainCollectionProtection analysis, IOperation value)
        {
            return analysis.ReadObjectMember(value, property.Property).Any(member => member is null
                ? HasUnprotectedType(property.Type)
                && (filterType is null || ReadTypeFilterMatch(property, filterType) != false)
                : analysis.ExposesIndexedValue(member, filterType));
        }
    }

    private IOperation ResolveMemberReceiver(IOperation receiver)
    {
        receiver = ResolveStableMethodLocal(ResolveProjectionSource(receiver));
        while (GetKnownTaskResult(receiver) is { } result)
        {
            receiver = ResolveStableMethodLocal(ResolveProjectionSource(result));
        }

        return receiver;
    }

    private static IOperation? FindArgumentValue(ImmutableArray<IArgumentOperation> arguments, int ordinal)
    {
        return arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == ordinal)?.Value;
    }
}
