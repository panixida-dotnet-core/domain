using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    internal bool? ExposesDictionaryOutput(IInvocationOperation invocation, IArgumentOperation argument, IParameterSymbol parameter)
    {
        if (invocation.TargetMethod.Name != nameof(Dictionary<,>.TryGetValue) || !IsDictionaryType(invocation.TargetMethod.ContainingType))
        {
            return null;
        }

        var value = argument.Value;
        var key = GetArgument(invocation, 0);
        return ExposesIndexedReceiverElement(invocation.Instance!, value, filterType: null,
            (analysis, source) => analysis.ExposesDictionarySourceValue(source, value, key),
            unknownContentsMayExpose: types.HasErasedType(parameter.Type) || HasUnprotectedType(parameter.Type));
    }

    private bool ExposesDictionaryValue(
        List<DictionaryEntry> entries, bool defaultComparer, IOperation key)
    {
        if (!defaultComparer || ReadConstantKey(ResolveProjectionValue(key)) is not { } requested)
        {
            return entries.Any(entry => ExposesUnprotectedCollection(entry.Value));
        }

        for (var position = entries.Count - 1; position >= 0; position--)
        {
            var entry = entries[position];
            if (ReadConstantKey(ResolveProjectionValue(entry.Key)) is not { } candidate)
            {
                if (ExposesUnprotectedCollection(entry.Value))
                {
                    return true;
                }

                continue;
            }

            if (!SymbolEqualityComparer.Default.Equals(candidate.Type, requested.Type) || !Equals(candidate.Value, requested.Value))
            {
                continue;
            }

            var exposes = ExposesUnprotectedCollection(entry.Value);
            if (exposes || entry.ReplacesEarlierValue)
            {
                return exposes;
            }
        }

        return false;
    }

    private static (ITypeSymbol Type, object Value)? ReadConstantKey(IOperation key)
    {
        while (key is IConversionOperation { OperatorMethod: null, Type.SpecialType: SpecialType.System_Object } conversion)
        {
            key = conversion.Operand;
        }

        return key.Type is { } type && key.ConstantValue is { HasValue: true, Value: { } value }
            ? (type, value)
            : null;
    }
}
