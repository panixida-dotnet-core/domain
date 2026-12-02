using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Collections;

namespace PANiXiDA.Core.Domain.Analyzers.State;

public sealed partial class DomainStateAnalyzer
{
    private sealed partial class CompilationAnalysis
    {
        public void AnalyzeReturn(OperationAnalysisContext context)
        {
            var operation = (IReturnOperation)context.Operation;
            if (operation.ReturnedValue is { } value && context.ContainingSymbol is IMethodSymbol method && IsExposed(method)
                && (method.MethodKind == MethodKind.PropertyGet || IsValueReturningMethod(method))
                && !IsWithinNestedCallable(operation))
            {
                AnalyzeExpression(context, method.AssociatedSymbol ?? method, value, isReturn: operation.Kind == OperationKind.Return);
            }
        }

        private bool CanWrapReturn(IOperation value)
        {
            return value is IConversionOperation
            {
                IsImplicit: true,
                Conversion.IsReference: true,
                Type: INamedTypeSymbol target,
                Operand.Type: INamedTypeSymbol list
            } conversion
                && conversion.Operand is IFieldReferenceOperation or ILocalReferenceOperation or IParameterReferenceOperation
                && types.IsReadOnlyCollectionInterface(target)
                && types.IsListType(list)
                && list.Locations.All(location => location.IsInMetadata)
                && !types.ContainsUnprotectedCollection(list.TypeArguments[0])
                && protection.CanWrapListReturn(conversion.Operand, list.TypeArguments[0]);
        }

        public void AnalyzeFieldInitializer(OperationAnalysisContext context)
        {
            var initializer = (IFieldInitializerOperation)context.Operation;
            foreach (var field in initializer.InitializedFields.Where(IsExposed))
            {
                AnalyzeExpression(context, field, initializer.Value);
            }
        }

        public void AnalyzePropertyInitializer(OperationAnalysisContext context)
        {
            var initializer = (IPropertyInitializerOperation)context.Operation;
            foreach (var property in initializer.InitializedProperties.Where(HasExposedGetter))
            {
                AnalyzeExpression(context, property, initializer.Value);
            }
        }

        public void AnalyzeAssignmentOperation(OperationAnalysisContext context)
        {
            var assignment = (IAssignmentOperation)context.Operation;
            var info = assignment is IDeconstructionAssignmentOperation
                ? assignment.SemanticModel.GetDeconstructionInfo((AssignmentExpressionSyntax)assignment.Syntax)
                : default;
            AnalyzeAssignment(context, assignment.Target, assignment.Value, assignment.Value.Type, info,
                assignment.Value.Syntax.GetLocation());
        }

        private void AnalyzeAssignment(
            OperationAnalysisContext context,
            IOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (IOperation Value, ImmutableArray<int> Path)? tupleSource = null)
        {
            if (target is ITupleOperation tuple)
            {
                AnalyzeDeconstruction(context, tuple, value, valueType, info, location, tupleSource);
                return;
            }

            var member = GetExposedStorage(target);
            if (member is not null && (value is not null || valueType is not null))
            {
                if (value is not null && SymbolEqualityComparer.Default.Equals(value.Type, target.Type))
                {
                    AnalyzeExpression(context, member, value);
                }
                else
                {
                    var projection = (valueType!, target.Type!, info.Conversion.GetValueOrDefault().MethodSymbol);
                    var knownExposure = tupleSource is { } source
                        ? protection.ExposesTupleComponent(source.Value, source.Path, valueType!, target.Type!) : null;
                    AnalyzeCollectionValue(context, member, value, projection, location, knownExposure: knownExposure);
                }
            }
        }

        private void AnalyzeDeconstruction(
            OperationAnalysisContext context,
            ITupleOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (IOperation Value, ImmutableArray<int> Path)? tupleSource)
        {
            switch (value)
            {
                case ILocalReferenceOperation { Local.Type.IsTupleType: true } local
                    when DomainCollectionProtection.ReadStableTupleLocal(local) is { } initializer:
                    AnalyzeDeconstructedElements(context, target, initializer, valueType, info, location);
                    break;
                case IConversionOperation { OperatorMethod: null } conversion:
                    AnalyzeDeconstruction(context, target, conversion.Operand, conversion.Operand.Type, info, location, tupleSource);
                    break;
                case IConditionalOperation conditional:
                    var whenFalse = conditional.WhenFalse!;
                    AnalyzeDeconstruction(context, target, conditional.WhenTrue, conditional.WhenTrue.Type, info, location, tupleSource);
                    AnalyzeDeconstruction(context, target, whenFalse, whenFalse.Type, info, location, tupleSource);
                    break;
                case ISwitchExpressionOperation switchExpression:
                    foreach (var armValue in switchExpression.Arms.Select(arm => arm.Value))
                    {
                        AnalyzeDeconstruction(context, target, armValue, armValue.Type, info, location, tupleSource);
                    }

                    break;
                default:
                    AnalyzeDeconstructedElements(context, target, value, valueType, info, location, tupleSource);
                    break;
            }
        }

        private void AnalyzeDeconstructedElements(
            OperationAnalysisContext context,
            ITupleOperation target,
            IOperation? value,
            ITypeSymbol? valueType,
            DeconstructionInfo info,
            Location location,
            (IOperation Value, ImmutableArray<int> Path)? tupleSource = null)
        {
            var nested = ReadDeconstructionElements(target, valueType, info);
            if (nested.IsDefaultOrEmpty)
            {
                return;
            }

            if (value is ITupleOperation tupleValue)
            {
                for (var index = 0; index < nested.Length; index++)
                {
                    var element = tupleValue.Elements[index];
                    AnalyzeAssignment(context, target.Elements[index], element, element.Type, nested[index], element.Syntax.GetLocation());
                }

                return;
            }

            if (value is ILocalReferenceOperation or IDefaultValueOperation or IInvocationOperation or IPropertyReferenceOperation or IAwaitOperation
                && value.Type!.IsTupleType)
            {
                tupleSource = (value, []);
            }

            var elementTypes = info.Method is { } method
                ? method.Parameters.Select(parameter => parameter.Type)
                : ((INamedTypeSymbol)valueType!).TupleElements.Select(element => element.Type);
            var position = 0;
            foreach (var elementType in elementTypes.Take(nested.Length))
            {
                (IOperation Value, ImmutableArray<int> Path)? field = tupleSource is { } source && info.Method is null
                    ? (source.Value, source.Path.Add(position)) : null;
                AnalyzeAssignment(context, target.Elements[position], null, elementType, nested[position], location, field);
                position++;
            }
        }

        private static ImmutableArray<DeconstructionInfo> ReadDeconstructionElements(ITupleOperation target, ITypeSymbol? source, DeconstructionInfo info)
        {
            if (!info.Nested.IsDefaultOrEmpty || source is not INamedTypeSymbol { IsTupleType: true } tuple)
            {
                return info.Nested;
            }

            return [.. Enumerable.Repeat(default(DeconstructionInfo), Math.Min(tuple.TupleElements.Length, target.Elements.Length))];
        }

        private void AnalyzeExpression(OperationAnalysisContext context, ISymbol member, IOperation value, bool isReturn = false)
        {
            AnalyzeCollectionValue(context, member, value, default, value.Syntax.GetLocation(), isReturn);
        }

        private void AnalyzeCollectionValue(
            OperationAnalysisContext context,
            ISymbol member,
            IOperation? value,
            (ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Operator) projection,
            Location location,
            bool isReturn = false,
            bool? knownExposure = null)
        {
            var owner = member.ContainingType;
            if (owner.TypeKind != TypeKind.Class)
            {
                return;
            }

            var isEntity = types.IsEntity(owner);
            if (!isEntity && (owner.IsSealed || !SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, context.Compilation.Assembly)))
            {
                return;
            }

            if (!(knownExposure ?? ExposesCollectionValue(value, projection)))
            {
                return;
            }

            var canWrapReturn = isReturn && value is not null && CanWrapReturn(value);
            if (isEntity)
            {
                Report(context.ReportDiagnostic, UnprotectedCollection, location, member,
                    properties: canWrapReturn ? WrapReturnProperties : null);
            }
            else
            {
                pendingBaseViolations.Enqueue((member, location, canWrapReturn));
            }
        }

        private bool ExposesCollectionValue(IOperation? value, (ITypeSymbol Source, ITypeSymbol Target, IMethodSymbol? Operator) projection)
        {
            if (value is null)
            {
                return protection.ExposesUnprotectedProjection(projection.Source, projection.Target, projection.Operator);
            }

            return projection.Target is null ? protection.ExposesUnprotectedCollection(value)
                : protection.ExposesConvertedValue(value, projection.Target, projection.Operator);
        }

        private static ISymbol? GetExposedStorage(IOperation target)
        {
            return target switch
            {
                IFieldReferenceOperation { Field: var field } when IsExposed(field) => field,
                IPropertyReferenceOperation { Property: var property } when HasExposedGetter(property) && HasBackingField(property) => property,
                IParameterReferenceOperation
                {
                    Parameter: { RefKind: RefKind.Out or RefKind.Ref, ContainingSymbol: IMethodSymbol method },
                    Parent: not ISimpleAssignmentOperation { IsRef: true }
                } when IsExposed(method) => method,
                _ => null
            };
        }

        private static bool IsWithinNestedCallable(IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is ILocalFunctionOperation or IAnonymousFunctionOperation)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
