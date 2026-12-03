using System.Collections.Concurrent;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool IsDictionaryType(INamedTypeSymbol type)
    {
        return type.Arity == 2 && (IsMutableDictionary(type) || types.IsReadOnlyWrapper(type)
            || types.IsProtectedCollectionType(type) || types.IsReadOnlyCollectionInterface(type));
    }

    private bool IsMutableDictionary(INamedTypeSymbol type)
    {
        return type.Name is nameof(Dictionary<,>) or nameof(SortedDictionary<,>)
                or nameof(SortedList<,>) or nameof(ConcurrentDictionary<,>)
            && types.RetainsConstructorElements(type);
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryEntries(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadDictionaryEntries(conversion.Operand);
        }

        if (source.Type is not INamedTypeSymbol type || !IsDictionaryType(type))
        {
            return null;
        }

        if (source is IObjectCreationOperation creation)
        {
            return types.IsReadOnlyWrapper(type)
                ? ReadDictionaryEntries(creation.Arguments[0].Value)
                : ReadDictionaryInitializer(creation, type);
        }

        if (source is IInvocationOperation invocation)
        {
            return ReadDictionaryInvocationEntries(invocation, type);
        }

        return types.IsImmutableCollectionType(type) && IsFrameworkEmpty(source, type)
            ? ([], type.Name == nameof(ImmutableDictionary<,>)) : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInvocationEntries(
        IInvocationOperation invocation, INamedTypeSymbol type)
    {
        if (types.IsImmutableCollectionCopy(invocation.TargetMethod)
            && ReadDictionaryCopySource(GetArgument(invocation, 0), out var keysKnown) is { } entries)
        {
            return (entries, keysKnown && UsesDefaultKeyEquality(invocation));
        }

        if (!types.IsImmutableCollectionType(type))
        {
            return null;
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return ReadDictionaryEntries(original);
        }

        return invocation.Instance is { } instance && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, type)
            ? ReadDictionaryUpdate(invocation, instance) : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInitializer(
        IObjectCreationOperation creation, INamedTypeSymbol type)
    {
        var source = creation.Arguments.FirstOrDefault(argument => types.IsCollection(argument.Parameter!.Type));
        var keysKnown = true;
        var entries = source is null ? [] : ReadDictionaryCopySource(source.Value, out keysKnown);
        if (entries is null)
        {
            return null;
        }

        if (creation.Initializer is { } initializer)
        {
            foreach (var item in initializer.Initializers)
            {
                switch (item)
                {
                    case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Arguments.Length: 1 } target } assignment:
                        entries.Add(new DictionaryEntry(target.Arguments[0].Value, assignment.Value));
                        break;
                    case IInvocationOperation addition
                        when SymbolEqualityComparer.Default.Equals(addition.TargetMethod.ContainingType, type):
                        entries.Add(new DictionaryEntry(GetArgument(addition, 0), GetArgument(addition, 1)));
                        break;
                    default:
                        return null;
                }
            }
        }

        var defaultComparer = keysKnown && type.Name == nameof(Dictionary<,>)
            && creation.Arguments.All(argument => argument == source || argument.Parameter!.Type.SpecialType == SpecialType.System_Int32);
        return (entries, defaultComparer);
    }

    private List<DictionaryEntry>? ReadDictionaryCopySource(IOperation source, out bool keysKnown)
    {
        keysKnown = true;
        if (ReadDictionaryEntries(source) is { } dictionary)
        {
            if (dictionary.Entries.Count <= 1)
            {
                keysKnown = dictionary.Entries.All(entry => !entry.KeyMayBeAbsent);
                return dictionary.Entries;
            }

            if (dictionary.DefaultComparer)
            {
                var candidates = ReadRetainedDictionaryEntries(dictionary.Entries, defaultComparer: true).Reverse().ToList();
                keysKnown = candidates.All(entry => entry.ReplacesEarlierValue && !entry.KeyMayBeAbsent);
                return candidates;
            }

            var retained = ReadCaseInsensitiveDictionaryEntries(source, dictionary.Entries);
            keysKnown = retained is not null;
            return retained ?? dictionary.Entries;
        }

        return ReadDictionaryPairEntries(source, out keysKnown);
    }

    private List<DictionaryEntry>? ReadCaseInsensitiveDictionaryEntries(
        IOperation source, List<DictionaryEntry> entries)
    {
        if (ResolveProjectionValue(source) is not IObjectCreationOperation creation || creation.Arguments.Length != 1
            || ResolveProjectionValue(creation.Arguments[0].Value) is not IPropertyReferenceOperation property
            || !types.IsOrdinalIgnoreCaseComparer(property.Property))
        {
            return null;
        }

        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var retained = new List<DictionaryEntry>();
        foreach (var entry in entries)
        {
            if (ReadConstantKey(entry.Key) is not { Value: string text })
            {
                return null;
            }

            if (positions.TryGetValue(text, out var index))
            {
                retained[index] = new DictionaryEntry(retained[index].Key, entry.Value);
            }
            else
            {
                positions.Add(text, retained.Count);
                retained.Add(entry);
            }
        }

        return retained;
    }

    private bool? ExposesKnownDictionaryEntries(IInvocationOperation invocation)
    {
        if (ReadDictionaryEntries(invocation) is not { DefaultComparer: true } known)
        {
            return null;
        }

        foreach (var entry in ReadRetainedDictionaryEntries(known.Entries, defaultComparer: true))
        {
            if (ReadConstantKey(entry.Key) is null)
            {
                return null;
            }

            if (ExposesUnprotectedCollection(entry.Value))
            {
                return true;
            }
        }

        return false;
    }
}
