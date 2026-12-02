using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static (IOperation Root, ImmutableArray<string> Path) ReadTupleStoragePath(IOperation value, IOperation? scope = null)
    {
        var (root, path) = ReadTupleMemberPath(value);
        while (root is ILocalReferenceOperation { Local.RefKind: not RefKind.None } alias)
        {
            scope ??= ReadTupleOwner(alias);
            if (ReadLocalInitializer(alias, scope) is not { } initializer || !IsStableTupleAlias(alias.Local, scope))
            {
                break;
            }

            var (source, prefix) = ReadTupleMemberPath(initializer.Value);
            root = source;
            path = prefix.AddRange(path);
        }

        return (root, path);
    }

    private static bool IsTupleAliasBinding(IOperation target, IOperation scope) =>
        target.Parent is ISimpleAssignmentOperation { IsRef: true }
        || target.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } alias }
            && IsStableTupleAlias(alias.Symbol, scope);

    private static bool IsStableTupleAlias(ILocalSymbol alias, IOperation scope) =>
        !scope.Descendants().OfType<ISimpleAssignmentOperation>().Any(assignment => assignment.IsRef
            && SymbolEqualityComparer.Default.Equals(ReadReferenceSymbol(assignment.Target), alias));
}
