namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Reflection with arguments reports the factory bypass diagnostic only")]
    [InlineData("Activator.CreateInstance(typeof(Id), args)", "PDOMAIN017")]
    [InlineData("Activator.CreateInstance(typeof(Id), args: (Arguments?)null)", "PDOMAIN017")]
    [InlineData("RuntimeActivator.CreateInstance(args: args, type: typeof(IdAlias))", "PDOMAIN017")]
    [InlineData("Activator.CreateInstance(typeof(IdAlias), Guid.NewGuid())", "PDOMAIN017")]
    [InlineData("Activator.CreateInstance(typeof(T), args: [Guid.NewGuid()])", "PDOMAIN017")]
    [InlineData("Activator.CreateInstance(typeof(Id), flags, null, args, null)", "PDOMAIN017")]
    [InlineData("Activator.CreateInstance(typeof(Id), flags, null, null, null, activationAttributes: args)", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Id), args: Array.Empty<object>())", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Id), args: [])", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Id), args: null)", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Id), nonPublic: true)", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Id))", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance<T>()", "PDOMAIN016")]
    [InlineData("Activator.CreateInstance(typeof(Guid), args)", null)]
    [InlineData("Activator.CreateInstance(typeof(Id?), args)", null)]
    [InlineData("Activator.CreateInstance(type, args)", null)]
    [InlineData("LocalActivator.CreateInstance(typeof(Id), args)", null)]
    [InlineData("Id.New()", null)]
    public async Task ReflectiveIdentifiers_Should_SeparateDefaultCreationFromFactoryBypass_When_InvocationsBind(
        string expression, string? expectedId)
    {
        var source = $$"""
            {{Imports}}
            using System.Reflection;
            using IdAlias = Id;
            using RuntimeActivator = System.Activator;

            {{Identifier}}
            public static class Consumer
            {
                public static object? Create<T>(Type type, object?[] args, BindingFlags flags) where T : struct, IStronglyTypedId
                    => {{expression}};
            }

            public sealed class Arguments
            {
                public static implicit operator object?[](Arguments? args) => [Guid.NewGuid()];
            }

            public static class LocalActivator
            {
                public static object? CreateInstance(Type type, object?[] args) => null;
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(expectedId is null ? [] : [expectedId], diagnostics.Select(diagnostic => diagnostic.Id));
    }
}
