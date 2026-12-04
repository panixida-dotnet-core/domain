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
            BaseObjectCreationExpressionSyntax { ArgumentList: null or { Arguments.Count: 0 } }
                or LiteralExpressionSyntax or DefaultExpressionSyntax => model.GetTypeInfo(context.Node, cancellationToken).Type,
            ArrayCreationExpressionSyntax => GetUninitializedArrayElement(model.GetOperation(context.Node, cancellationToken)),
            InvocationExpressionSyntax when model.GetOperation(context.Node, cancellationToken) is IInvocationOperation invocation
                => GetDefaultInvocationType(invocation),
            _ => null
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

    private ITypeSymbol? GetDefaultInvocationType(IInvocationOperation invocation)
    {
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

        return method.TypeArguments.FirstOrDefault() ?? invocation.Arguments
            .Select(argument => argument.Value).OfType<ITypeOfOperation>().FirstOrDefault()?.TypeOperand;
    }
}
