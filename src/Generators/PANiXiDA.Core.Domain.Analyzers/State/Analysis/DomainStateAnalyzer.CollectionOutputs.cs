using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State;

public sealed partial class DomainStateAnalyzer
{
    private sealed partial class CompilationAnalysis
    {
        public void AnalyzeForwardedCollectionArgument(OperationAnalysisContext context)
        {
            var argument = (IArgumentOperation)context.Operation;
            if (argument.Parameter is not { RefKind: RefKind.Out or RefKind.Ref } parameter
                || argument.Parent is not IInvocationOperation invocation || GetExposedStorage(argument.Value) is not { } member)
            {
                return;
            }

            var knownExposure = protection.ExposesDictionaryOutput(invocation, argument, parameter)
                ?? ExposesSingleOutputWrite(context, invocation, parameter);
            var projection = (parameter.Type, argument.Value.Type!, (IMethodSymbol?)null);
            AnalyzeCollectionValue(context, member, value: null, projection, argument.Value.Syntax.GetLocation(), knownExposure: knownExposure);
        }

        private bool? ExposesSingleOutputWrite(OperationAnalysisContext context, IInvocationOperation invocation, IParameterSymbol parameter)
        {
            var method = invocation.TargetMethod;
            if (method.IsVirtual || method.IsOverride || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken)
                is not MethodDeclarationSyntax declaration)
            {
                return null;
            }

            var expression = declaration.ExpressionBody?.Expression;
            if (expression is null && declaration.Body is { Statements.Count: 1 } body
                && body.Statements[0] is ExpressionStatementSyntax statement)
            {
                expression = statement.Expression;
            }

            if (expression is null)
            {
                return null;
            }

            var model = context.Compilation.GetSemanticModel(expression.SyntaxTree);
            if (model.GetOperation(expression, context.CancellationToken) is not ISimpleAssignmentOperation { Target: IParameterReferenceOperation target } write
                || !SymbolEqualityComparer.Default.Equals(target.Parameter.OriginalDefinition, parameter.OriginalDefinition))
            {
                return null;
            }

            return !write.IsRef && protection.ExposesForwardedOutputValue(invocation, write.Value);
        }
    }
}
