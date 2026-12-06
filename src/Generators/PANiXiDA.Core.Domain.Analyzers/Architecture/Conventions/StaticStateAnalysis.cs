using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class StaticStateAnalysis
{
    private const string ReadonlyMessage = "Static field '{0}' must be const or readonly";
    private const string TypeMessage = "Static state '{0}' must hold immutable data: {1}";
    private const string SetterMessage = "Static property '{0}' must not have a setter";
    private const string EventMessage = "Static event '{0}' must not store or expose shared subscriptions";
    private const string ReferenceMessage = "Static member '{0}' must not return a writable reference";

    internal static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol type, ArchitectureTypes types, ImmutableScalars scalars)
    {
        foreach (var member in type.GetMembers().Where(member => member.IsStatic))
        {
            var owner = (member as IFieldSymbol)?.AssociatedSymbol ?? member;
            if (DeclarationAnalysis.GetAuthorLocation(owner) is not { } location)
            {
                continue;
            }

            switch (member)
            {
                case IFieldSymbol { IsConst: false, AssociatedSymbol: not IEventSymbol } field:
                    CheckField(context, field, owner, location, types, scalars);
                    break;
                case IPropertySymbol { SetMethod: not null } property:
                    Report(context, location, SetterMessage, property);
                    break;
                case IPropertySymbol { ReturnsByRef: true } or IMethodSymbol { ReturnsByRef: true, AssociatedSymbol: null }:
                    Report(context, location, ReferenceMessage, member);
                    break;
                case IEventSymbol:
                    Report(context, location, EventMessage, member);
                    break;
            }
        }
    }

    private static void CheckField(SymbolAnalysisContext context, IFieldSymbol field, ISymbol owner, Location location,
        ArchitectureTypes types, ImmutableScalars scalars)
    {
        var immutable = true;
        var analysis = new ImmutableStateAnalysis(types, scalars, context.CancellationToken, (_, message, _) =>
        {
            immutable = false;
            Report(context, location, TypeMessage, owner, message);
        });
        analysis.Visit(field.Type, owner);

        if (!field.IsReadOnly && field.AssociatedSymbol is null)
        {
            var properties = immutable ? ImmutableStateAnalysis.ReadonlyFixProperties : null;
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.ImmutableStaticState, location, properties,
                string.Format(CultureInfo.InvariantCulture, ReadonlyMessage, field)));
        }
    }

    private static void Report(SymbolAnalysisContext context, Location location, string message, params object[] arguments) =>
        context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.ImmutableStaticState, location,
            string.Format(CultureInfo.InvariantCulture, message, arguments)));
}
