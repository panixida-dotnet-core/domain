using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool ExposesProperty(IPropertyReferenceOperation property) => ExposesKnownProperty(property)
        ?? (!types.IsDefaultComparer(property.Property) && HasUnprotectedType(property.Type));

    private bool? ExposesKnownProperty(IPropertyReferenceOperation property)
    {
        var values = ReadKnownPropertyValues(property).ToArray();
        if (values.Length != 0)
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
        if (IsDictionaryType(type) && ReadDictionaryEntries(receiver) is { } known)
        {
            return ExposesDictionaryValue(known.Entries, known.DefaultComparer, index);
        }

        return ExposesProjectedDictionary(receiver, keys: false, selectedKey: index);
    }

    private IEnumerable<IOperation?> ReadKnownPropertyValues(IPropertyReferenceOperation property)
    {
        if (property.Instance is { } receiver && IsPositionalRecordProperty(property.Property))
        {
            return ReadRecordMember(receiver, property.Property);
        }

        IOperation? value;
        if (property.Instance is not null && types.IsKeyValuePair(property.Property.ContainingType))
        {
            value = ReadKeyValuePairMember(property);
        }
        else
        {
            value = ReadAnonymousProperty(property) ?? ReadReferenceTupleMember(property);
        }

        return value is null ? [] : [value];
    }

    private IOperation? ReadAnonymousProperty(IPropertyReferenceOperation property)
    {
        return property.Instance is { } receiver && property.Property.ContainingType.IsAnonymousType
            ? ReadAnonymousMember(receiver, property.Property)
            : null;
    }

    private IOperation? ReadAnonymousMember(IOperation receiver, IPropertySymbol member)
    {
        return ResolveMemberReceiver(receiver) switch
        {
            IAnonymousObjectCreationOperation creation => ReadAssignedProperty(creation.Initializers, member),
            IWithOperation copy => ReadAssignedProperty(copy.Initializer.Initializers, member)
                ?? ReadAnonymousMember(copy.Operand, member),
            IPropertyReferenceOperation property when ReadAnonymousProperty(property) is { } value =>
                ReadAnonymousMember(value, member),
            _ => null
        };
    }

    private bool ExposesAnonymousInitializer(IAnonymousObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        return creation.Initializers.OfType<ISimpleAssignmentOperation>().Any(assignment =>
            IsRetainedInitializerMember(assignment.Target, replaced) && ExposesUnprotectedCollection(assignment.Value));
    }

    private static bool IsPositionalRecordProperty(IPropertySymbol property)
    {
        return property.ContainingType.IsRecord
            && property.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax);
    }

    private IEnumerable<IOperation?> ReadRecordMember(IOperation receiver, IPropertySymbol member,
        Dictionary<(IOperation Receiver, IPropertySymbol Member), IOperation?[]>? alternatives = null)
    {
        receiver = ResolveMemberReceiver(receiver);
        if (receiver is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadRecordMember(conversion.Operand, member, alternatives);
        }

        if (!HasRecordDeclaringType(receiver.Type, member.ContainingType))
        {
            return [null];
        }

        return receiver switch
        {
            IObjectCreationOperation creation => ReadCreatedRecordMember(creation, member).DefaultIfEmpty(),
            IWithOperation copy => ReadAssignedProperty(copy.Initializer.Initializers, member) is { } assigned
                ? [assigned] : ReadRecordMember(copy.Operand, member, alternatives),
            IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation =>
                ReadRecordMemberAlternatives(receiver, member, alternatives ?? []),
            IPropertyReferenceOperation { Instance: { } instance } property when IsPositionalRecordProperty(property.Property) =>
                ReadRecordMember(instance, property.Property, alternatives).SelectMany(value => value is null
                    ? [null] : ReadRecordMember(value, member, alternatives)),
            _ => [null]
        };
    }

    private IOperation?[] ReadRecordMemberAlternatives(IOperation receiver, IPropertySymbol member,
        Dictionary<(IOperation Receiver, IPropertySymbol Member), IOperation?[]> alternatives)
    {
        var key = (receiver, member);
        if (!alternatives.TryGetValue(key, out var values))
        {
            values = ReadValueAlternatives(receiver, ReadProjectionConstant)
                .SelectMany(value => ReadRecordMember(value, member, alternatives)).Distinct().ToArray();
            alternatives.Add(key, values);
        }

        return values;
    }

    private static IEnumerable<IOperation> ReadCreatedRecordMember(IObjectCreationOperation creation, IPropertySymbol member)
    {
        if (creation.Initializer is { } initializer && ReadAssignedProperty(initializer.Initializers, member) is { } assigned)
        {
            return [assigned];
        }

        var constants = ReadArgumentConstants(creation.Arguments);
        return creation.Arguments.Where(argument => GetPositionalProperties(argument, constants).Any(property => SameProperty(property, member)))
            .Select(argument => argument.Value);
    }

    private static bool HasRecordDeclaringType(ITypeSymbol? receiverType, INamedTypeSymbol declaringType)
    {
        for (var type = receiverType; type is not null; type = type.BaseType)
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

    private IOperation? ReadKeyValuePairMember(IPropertyReferenceOperation property)
    {
        var ordinal = property.Property.Name == "Key" ? 0 : 1;
        return FindArgumentValue(ReadKeyValuePairArguments(property.Instance!), ordinal);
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
            var ordinal = property.Property.Name == "Key" ? 0 : 1;
            var member = FindArgumentValue(analysis.ReadKeyValuePairArguments(value), ordinal);
            return member is null ? HasUnprotectedType(property.Type)
                && (filterType is null || ReadTypeFilterMatch(property, filterType) != false)
                : analysis.ExposesIndexedValue(member, filterType);
        }
    }

    private ImmutableArray<IArgumentOperation> ReadKeyValuePairArguments(IOperation receiver)
    {
        return ResolveMemberReceiver(receiver) switch
        {
            IObjectCreationOperation creation when types.IsKeyValuePair(creation.Type!) =>
                creation.Arguments,
            IInvocationOperation invocation when types.IsKeyValuePairFactory(invocation.TargetMethod) =>
                invocation.Arguments,
            IConversionOperation { OperatorMethod: null } conversion => ReadKeyValuePairArguments(conversion.Operand),
            IPropertyReferenceOperation { Property.Name: "Value", Property.ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
                ReadKeyValuePairArguments(nullable.Instance!),
            IPropertyReferenceOperation property when types.IsKeyValuePair(property.Property.ContainingType)
                && ReadKeyValuePairMember(property) is { } member => ReadKeyValuePairArguments(member),
            _ => []
        };
    }

    private IOperation? ReadReferenceTupleMember(IPropertyReferenceOperation property)
    {
        if (property.Instance is not { } receiver || !types.IsReferenceTuple(property.Property.ContainingType))
        {
            return null;
        }

        var ordinal = ReferenceTupleMemberNames.IndexOf(property.Property.Name);
        return ReadReferenceTupleArgument(receiver, ordinal);
    }

    private IOperation? ReadReferenceTupleArgument(IOperation receiver, int ordinal)
    {
        receiver = ResolveMemberReceiver(receiver);
        if (ordinal == 0 && receiver is IPropertyReferenceOperation { Property.Name: "Rest", Instance: { } outer } rest
            && types.IsReferenceTuple(rest.Property.ContainingType)
            && ResolveMemberReceiver(outer) is IInvocationOperation { Arguments.Length: 8 } factory
            && types.IsReferenceTupleFactory(factory.TargetMethod))
        {
            return GetArgument(factory, 7);
        }

        return receiver switch
        {
            IObjectCreationOperation { Type: { } type } creation when types.IsReferenceTuple(type) =>
                FindArgumentValue(creation.Arguments, ordinal),
            IInvocationOperation invocation when types.IsReferenceTupleFactory(invocation.TargetMethod) =>
                FindArgumentValue(invocation.Arguments, ordinal),
            IConversionOperation { OperatorMethod: null } conversion => ReadReferenceTupleArgument(conversion.Operand, ordinal),
            IPropertyReferenceOperation property when ReadReferenceTupleMember(property) is { } value =>
                ReadReferenceTupleArgument(value, ordinal),
            _ => null
        };
    }

    private IOperation ResolveMemberReceiver(IOperation receiver) => ResolveStableMethodLocal(ResolveProjectionSource(receiver));

    private static IOperation? FindArgumentValue(ImmutableArray<IArgumentOperation> arguments, int ordinal)
    {
        return arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == ordinal)?.Value;
    }
}
