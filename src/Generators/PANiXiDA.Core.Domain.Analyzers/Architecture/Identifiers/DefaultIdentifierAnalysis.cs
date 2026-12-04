using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Identifiers;

internal sealed class DefaultIdentifierAnalysis(Compilation compilation, ArchitectureTypes types)
{
    private const string ActivatorMetadataName = "System.Activator";
    private const string ActivatorArgumentsParameterName = "args";
    private const string QueryableMetadataName = "System.Linq.Queryable";
    private const string FallbackParameterName = "defaultValue";

    private readonly INamedTypeSymbol? activator = compilation.GetTypeByMetadataName(ActivatorMetadataName);
    private readonly INamedTypeSymbol? enumerable = compilation.GetTypeByMetadataName(TypeMetadataNames.Enumerable);
    private readonly INamedTypeSymbol? queryable = compilation.GetTypeByMetadataName(QueryableMetadataName);

    internal void Analyze(SyntaxNodeAnalysisContext context)
    {
        var location = context.Node.GetLocation();
        if (!DomainArchitectureAnalyzer.IsAuthorSource(location))
        {
            return;
        }

        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        var type = context.Node switch
        {
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } => null,
            ArrayCreationExpressionSyntax => GetUninitializedArrayElement(model.GetOperation(context.Node, cancellationToken)),
            InvocationExpressionSyntax => GetDefaultInvocationType(model.GetOperation(context.Node, cancellationToken)),
            _ => model.GetTypeInfo(context.Node, cancellationToken).Type
        };

        if (type is not null && types.IsIdentifier(type))
        {
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.DefaultIdentifier, location, type));
        }
    }

    private static ITypeSymbol? GetUninitializedArrayElement(IOperation? operation) =>
        operation is IArrayCreationOperation { Type: IArrayTypeSymbol array, Initializer: null } creation
            && !creation.DimensionSizes.Any(size => size.ConstantValue is { HasValue: true, Value: 0 })
                ? array.ElementType
                : null;

    private ITypeSymbol? GetDefaultInvocationType(IOperation? operation)
    {
        if (operation is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        var owner = method.ContainingType;

        if (owner.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return method.Name == nameof(Nullable<int>.GetValueOrDefault) && method.Parameters.IsEmpty ? method.ReturnType : null;
        }

        if (ArchitectureTypes.Matches(owner, enumerable) || ArchitectureTypes.Matches(owner, queryable))
        {
            return method.Name is nameof(Enumerable.FirstOrDefault) or nameof(Enumerable.LastOrDefault)
                or nameof(Enumerable.SingleOrDefault) or nameof(Enumerable.ElementAtOrDefault) or nameof(Enumerable.DefaultIfEmpty)
                && !method.Parameters.Any(parameter => parameter.Name == FallbackParameterName)
                ? method.TypeArguments[0]
                : null;
        }

        if (method.Name != nameof(Activator.CreateInstance) || !ArchitectureTypes.Matches(owner, activator))
        {
            return null;
        }

        return GetParameterlessActivationType(invocation);
    }

    private static ITypeSymbol? GetParameterlessActivationType(IInvocationOperation invocation)
    {
        if (!invocation.TargetMethod.TypeArguments.IsEmpty)
        {
            return invocation.TargetMethod.TypeArguments[0];
        }

        var type = invocation.Arguments.First(argument => argument.Parameter!.Ordinal == 0).Value as ITypeOfOperation;
        if (type is null)
        {
            return null;
        }

        var arguments = invocation.Arguments.FirstOrDefault(argument =>
            argument.Parameter!.Name == ActivatorArgumentsParameterName);
        return arguments is null || IsEmptyArgumentList(arguments.Value) ? type.TypeOperand : null;
    }

    private static bool IsEmptyArgumentList(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation switch
        {
            { ConstantValue: { HasValue: true, Value: null } } => true,
            IArrayCreationOperation array => array.DimensionSizes.Any(size => size.ConstantValue is { HasValue: true, Value: 0 }),
            ICollectionExpressionOperation { Elements.IsEmpty: true } => true,
            IInvocationOperation { TargetMethod: { Name: nameof(Array.Empty), ContainingType.SpecialType: SpecialType.System_Array } } => true,
            _ => false
        };
    }
}
