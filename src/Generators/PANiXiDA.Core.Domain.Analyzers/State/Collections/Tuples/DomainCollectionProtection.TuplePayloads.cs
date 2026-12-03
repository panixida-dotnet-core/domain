using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private readonly struct TuplePayload(ImmutableArray<string> path, IOperation value, DomainCollectionProtection analysis,
        bool? knownExposure = null, bool? nonNull = null, ITypeSymbol? boxedTupleType = null, int boxedTupleDepth = 0)
    {
        public ImmutableArray<string> Path { get; } = path;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;

        public bool? KnownExposure { get; } = knownExposure;

        public bool? NonNull { get; } = nonNull;

        public ITypeSymbol? BoxedTupleType { get; } = boxedTupleType;

        public int BoxedTupleDepth { get; } = boxedTupleDepth;

        public bool ExposesCollection() => KnownExposure ?? (CanContainCollection() && Analysis.ExposesUnprotectedCollection(Value));

        public bool CanContainCollection() => Value.Type is not { } type || !IsScalar(UnwrapNullableType(type));

        public bool IsKnownNonNull() => NonNull ?? (KnownExposure is null && Analysis.IsKnownNonNullTupleValue(Value));

        public bool IsKnownNull() => NonNull is false || KnownExposure is null
            && Analysis.ResolveProjectionValue(Value).ConstantValue is { HasValue: true, Value: null };

        public TuplePayload WithPath(ImmutableArray<string> updatedPath)
        {
            var depth = BoxedTupleDepth + updatedPath.Length - Path.Length;
            return new TuplePayload(updatedPath, Value, Analysis, KnownExposure, NonNull, depth >= 0 ? BoxedTupleType : null, depth);
        }

        public TuplePayload WithoutNull() => new(Path, Value, Analysis, KnownExposure, nonNull: true, BoxedTupleType, BoxedTupleDepth);

        public TuplePayload WithBoxedTuple(ITypeSymbol type, int depth) => new(Path, Value, Analysis, KnownExposure, NonNull, type, depth);
    }

    private IEnumerable<(DomainCollectionProtection Analysis, IOperation? Value)> ReadTupleFieldValues(IFieldReferenceOperation field)
    {
        var (root, path) = ReadTupleMemberPath(field);
        var snapshots = new TupleSnapshots();
        var payloads = ReadSelectorTuplePayloads(field, snapshots) ?? SelectTuplePath(ReadTuplePayloads(root, [], snapshots), path);
        return payloads.Select(payload => (payload.Analysis, payload.KnownExposure is null ? payload.Value : null))
            .DefaultIfEmpty((this, null));
    }

    private IEnumerable<TuplePayload> ReadTuplePayloads(IOperation value, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        return ReadValueAlternatives(value, ReadProjectionConstant).SelectMany(alternative =>
        {
            var payloads = ExpandTuplePayload(alternative, path, snapshots);
            return value.Type is { IsTupleType: false } && alternative.Type is { IsTupleType: true } boxedType
                ? payloads.Select(leaf => leaf.WithBoxedTuple(boxedType, path.Length)) : payloads;
        });
    }

    private IEnumerable<TuplePayload> ExpandTuplePayload(IOperation value, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        if (value is ITupleOperation tuple)
        {
            var fields = ((INamedTypeSymbol)tuple.Type!).TupleElements;
            return tuple.Elements.SelectMany((element, index) => ReadTuplePayloads(element, path.AddRange(GetTupleFieldPath(fields[index])), snapshots));
        }

        if (value is IObjectCreationOperation { Type: INamedTypeSymbol { IsTupleType: true } tupleType } creation)
        {
            return ReadTupleConstructionPayloads(creation, tupleType, path, snapshots);
        }

        if (value is IDefaultValueOperation { Type.IsTupleType: true } defaultTuple)
        {
            return ReadDefaultTupleFields(defaultTuple, path);
        }

        if (GetTupleConversion(value) is { } conversion && conversion.Type!.IsTupleType)
        {
            return ReadTuplePayloads(conversion.Operand, path, snapshots).Select(leaf => ConvertTuplePayload(leaf,
                (CSharpCompilation)value.SemanticModel!.Compilation, conversion.Operand.Type!, conversion.Type, path.Length));
        }

        var isTupleReference = value is ILocalReferenceOperation { Local.Type.IsTupleType: true }
            or IParameterReferenceOperation { Parameter.Type.IsTupleType: true } or IFieldReferenceOperation { Field.Type.IsTupleType: true };
        if (isTupleReference && ReadSelectorTuplePayloads(value, snapshots) is { } captured)
        {
            return captured.Select(leaf => leaf.WithPath(path.AddRange(leaf.Path)));
        }

        return value.Type is { IsTupleType: true } type
            ? ExpandTupleSource(value, type, path, snapshots) : [new TuplePayload(path, value, this)];
    }

    private IEnumerable<TuplePayload> ExpandTupleSource(IOperation value, ITypeSymbol type, ImmutableArray<string> path,
        TupleSnapshots snapshots)
    {
        if (value is IInvocationOperation invocation && types.IsEnumerableElementOperator(invocation.TargetMethod))
        {
            return ReadSelectedTuplePayloads(invocation, type, path, snapshots);
        }

        return ReadTaskTuplePayloads(value, path, snapshots)
            ?? ((HasUnprotectedType(type) || types.HasErasedType(type)) && IsOpaqueTupleSource(value)
                ? ReadOpaqueTupleFields(value, type, path) : [new TuplePayload(path, value, this)]);
    }

    private IEnumerable<TuplePayload>? ReadTaskTuplePayloads(IOperation value, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        if (value is not (IInvocationOperation or IPropertyReferenceOperation or IAwaitOperation))
        {
            return null;
        }

        var results = ReadTaskResults(value);
        return results.Length == 0 ? null : results.SelectMany(result => result.Value is { } taskValue
            ? result.Analysis.ReadTuplePayloads(taskValue, path, snapshots) : ReadOpaqueTupleFields(value, value.Type!, path));
    }

    private IEnumerable<TuplePayload> ReadSelectedTuplePayloads(IInvocationOperation invocation, ITypeSymbol type,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var source = GetArgument(invocation, 0);
        var fallback = ReadEnumerableElementFallback(invocation);
        if (ReadPositionalInputs(source) is { } exact)
        {
            return ReadInputs(SelectEnumerableElementInputs(invocation, exact, fallback));
        }

        var payloads = ReadPossibleTupleInputs(source) is { } possible
            ? ReadInputs(possible) : ReadSequenceTupleFields(invocation, type, path, () => ExposesErasedSequenceTuple(source, type));
        return fallback is null ? payloads : payloads.Concat(ReadTuplePayloads(fallback, path, snapshots));

        IEnumerable<TuplePayload> ReadInputs(IEnumerable<ProjectionInput> inputs)
        {
            var selected = inputs.ToArray();
            return selected.Length == 0 ? ReadTupleFields(invocation, type, path, _ => false)
                : selected.SelectMany(input => new DomainCollectionProtection(types, projectedInputs.SetItems(input.Bindings), activeIndexedAssignments)
                    .ReadTuplePayloads(input.PossibleValue!, path, snapshots));
        }
    }

    private IEnumerable<ProjectionInput>? ReadPossibleTupleInputs(IOperation source)
    {
        if (ReadSequenceInputs(source, requireExact: false) is { } inputs)
        {
            return inputs;
        }

        if (ResolveProjectionValue(source) is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (types.IsEnumerableWhere(method) || types.IsEnumerableElementPreserving(method))
        {
            return ReadPossibleTupleInputs(GetArgument(invocation, 0));
        }

        if (method.Name == nameof(Enumerable.Select) && types.IsEnumerableProjection(method)
            && ReadProjectionSelector(GetArgument(invocation, 1)) is { } selector)
        {
            var projected = BindProjection(selector, CreateProjectionInput(GetArgument(invocation, 0)));
            return projected.ReadProjectionValues(selector).Select(projected.CreateExactProjectionInput);
        }

        return null;
    }

    private IEnumerable<TuplePayload> ReadSequenceTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path, Func<bool> exposesErased)
    {
        var erased = new Lazy<bool>(exposesErased);
        return ReadTupleFields(value, type, path, fieldType => HasUnprotectedType(fieldType) || types.HasErasedType(fieldType) && erased.Value);
    }

    private bool ExposesErasedSequenceTuple(IOperation source, ITypeSymbol type)
    {
        return ExposesCopiedElements(source) && (!HasUnprotectedType(type)
            || ResolveProjectionValue(source) is not (IParameterReferenceOperation or IFieldReferenceOperation or ILocalReferenceOperation));
    }

    private bool IsOpaqueTupleSource(IOperation value) => value switch
    {
        IInvocationOperation invocation => ExposesKnownInvocation(invocation) is null,
        IPropertyReferenceOperation property => ExposesKnownProperty(property) is null,
        IParameterReferenceOperation parameter => !projectedInputs.ContainsKey(parameter.Parameter),
        ILocalReferenceOperation or IFieldReferenceOperation { Field.CorrespondingTupleField: null } => true,
        _ => false
    };

    private IEnumerable<TuplePayload> ReadOpaqueTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path)
    {
        var exposesErasedPayload = value is IInvocationOperation invocation && ExposesErasedPayload(type, invocation.Arguments);
        return ReadTupleFields(value, type, path, fieldType => HasUnprotectedType(fieldType) || exposesErasedPayload && types.HasErasedType(fieldType));
    }

    private IEnumerable<TuplePayload> ReadDefaultTupleFields(IDefaultValueOperation value, ImmutableArray<string> path) =>
        ReadTupleFields(value, value.Type!, path, HasUnprotectedType);

    private IEnumerable<TuplePayload> ReadTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path,
        Func<ITypeSymbol, bool> exposes)
    {
        if (type.IsTupleType)
        {
            return ((INamedTypeSymbol)type).TupleElements.SelectMany(field =>
                ReadTupleFields(value, field.Type, path.AddRange(GetTupleFieldPath(field)), exposes));
        }

        var nonNull = value is IDefaultValueOperation ? IsDefaultTupleFieldNonNull(type) : null;
        return [new TuplePayload(path, value, this, nonNull is not false && exposes(type), nonNull)];
    }

    private static bool? IsDefaultTupleFieldNonNull(ITypeSymbol type)
    {
        if (type.IsReferenceType)
        {
            return false;
        }

        return type.IsValueType ? SymbolEqualityComparer.Default.Equals(type, UnwrapNullableType(type)) : null;
    }

    private static TuplePayload ConvertTuplePayload(TuplePayload leaf, CSharpCompilation compilation, ITypeSymbol source, ITypeSymbol target,
        int depth)
    {
        while (depth < leaf.Path.Length && source.IsTupleType && target.IsTupleType)
        {
            var name = leaf.Path[depth];
            source = ReadTuplePathComponentType((INamedTypeSymbol)source, name);
            target = ReadTuplePathComponentType((INamedTypeSymbol)target, name);
            depth++;
        }

        var conversion = compilation.ClassifyConversion(source, target);
        if (!conversion.IsUserDefined)
        {
            return source.IsTupleType && conversion.IsBoxing ? leaf.WithBoxedTuple(source, depth) : leaf;
        }

        var exposes = !IsScalar(UnwrapNullableType(target)) && (leaf.KnownExposure is { } previous
            ? previous || leaf.Analysis.ExposesUnprotectedProjection(source, target, conversion.MethodSymbol)
            : leaf.Analysis.ExposesConvertedValue(leaf.Value, target, conversion.MethodSymbol));
        return new TuplePayload(leaf.Path.RemoveRange(depth, leaf.Path.Length - depth), leaf.Value, leaf.Analysis, exposes);
    }

    private ITypeSymbol GetTupleProjectionType(IFieldReferenceOperation field)
    {
        var name = GetTupleFieldName(field.Field);
        var target = field.Field.Type;
        var receiver = ResolveProjectionSource(field.Instance!);
        var compilation = field.SemanticModel!.Compilation;

        while (GetTupleConversion(receiver) is { } conversion)
        {
            var tuple = (INamedTypeSymbol)conversion.Operand.Type!;
            var source = tuple.TupleElements.First(element => GetTupleFieldName(element) == name).Type;
            if (compilation.ClassifyCommonConversion(source, target).IsUserDefined)
            {
                return target;
            }

            receiver = ResolveProjectionSource(conversion.Operand);
            target = source;
        }

        return target;
    }

    private IOperation? ReadTupleElement(IFieldReferenceOperation reference)
    {
        var field = reference.Field;
        if (reference.Instance is not { } instance || field.CorrespondingTupleField is not { } tupleField)
        {
            return null;
        }

        var tuple = UnwrapTupleConversions(instance);
        if (tuple is IObjectCreationOperation creation && ReadTupleInitializerElement(creation, tupleField.Name) is { } replacement)
        {
            return replacement;
        }

        var elements = ReadTupleElements(tuple);
        if (elements.IsDefaultOrEmpty)
        {
            return null;
        }

        var fields = field.ContainingType.TupleElements;
        var count = Math.Min(fields.Length, elements.Length);
        for (var position = 0; position < count; position++)
        {
            var candidate = fields[position].CorrespondingTupleField!;
            if (candidate.Name == tupleField.Name)
            {
                return elements[position];
            }
        }

        return null;
    }

    private static IOperation? ReadTupleInitializerElement(IObjectCreationOperation creation, string name)
    {
        return creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>().LastOrDefault(assignment =>
            assignment.Target is IFieldReferenceOperation target && GetTupleFieldName(target.Field) == name)?.Value;
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionPayloads(IObjectCreationOperation creation, INamedTypeSymbol tupleType,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var leading = tupleType.TupleElements.Take(TupleRestOrdinal).SelectMany((field, ordinal) =>
            ReadTupleConstructionField(creation, GetTupleFieldName(field), ordinal, path, snapshots));
        var rest = ReadTupleInitializerElement(creation, TupleRest) ?? FindArgumentValue(creation.Arguments, TupleRestOrdinal);
        return rest is null ? leading : leading.Concat(ReadTuplePayloads(rest, path.Add(TupleRest), snapshots));
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionField(IObjectCreationOperation creation, string name, int ordinal,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var value = ReadTupleInitializerElement(creation, name) ?? FindArgumentValue(creation.Arguments, ordinal);
        return value is null ? [] : ReadTuplePayloads(value, path.Add(name), snapshots);
    }

    private ImmutableArray<IOperation> ReadTupleElements(IOperation value)
    {
        return UnwrapTupleConversions(value) switch
        {
            ITupleOperation tuple => tuple.Elements,
            IObjectCreationOperation { Type: INamedTypeSymbol { IsTupleType: true } } creation =>
                ReadTupleConstructorElements(creation),
            IFieldReferenceOperation reference when ReadTupleElement(reference) is { } element => ReadTupleElements(element),
            _ => default
        };
    }

    private IOperation UnwrapTupleConversions(IOperation value)
    {
        value = ResolveProjectionSource(value);
        while (GetTupleConversion(value) is { } conversion)
        {
            value = ResolveProjectionSource(conversion.Operand);
        }

        return value;
    }

    private static IConversionOperation? GetTupleConversion(IOperation value)
    {
        return value is IConversionOperation { OperatorMethod: null, Operand.Type.IsTupleType: true } conversion
            ? conversion
            : null;
    }

    private ImmutableArray<IOperation> ReadTupleConstructorElements(IObjectCreationOperation creation)
    {
        var arguments = creation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal)
            .Select(argument => argument.Value).ToImmutableArray();
        if (arguments.Length != 8)
        {
            return arguments;
        }

        var rest = ReadTupleElements(arguments[7]);
        var first = arguments.RemoveAt(7);
        return rest.IsDefault ? first : first.AddRange(rest);
    }

    private bool ExposesTupleCreation(IObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        if (ExposesInitializer(creation.Initializer, replaced))
        {
            return true;
        }

        var overwritten = WithAssignedMembers(replaced, creation.Initializer);
        return creation.Arguments.Any(argument => !overwritten.OfType<IFieldSymbol>().Any(field =>
                string.Equals(GetTupleFieldName(field), argument.Parameter!.Name, StringComparison.OrdinalIgnoreCase))
            && ExposesUnprotectedCollection(argument.Value));
    }
}
