using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects.UnitTests.ValueObjects;

public sealed partial class ValueObjectGeneratorTests
{
    [Fact(DisplayName = "Generator recognizes inherited auto-properties in referenced assemblies")]
    public void Generate_WithReferencedAbstractBase_IncludesStoredPropertiesOnly()
    {
        var baseCompilation = CreateCompilation("""
            public abstract class StoredValue : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string BaseValue { get; } = "base";
                public string Computed
                {
                    [System.Diagnostics.DebuggerStepThrough]
                    get => "computed";
                }
            }
            """).WithAssemblyName("ReferencedValueObjects");
        using var stream = new MemoryStream();
        var emit = baseCompilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        emit.Success.Should().BeTrue();
        var compilation = CreateCompilation("""
            public sealed partial class DerivedValue : StoredValue
            {
                public int Number { get; } = 7;
            }
            """).AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Single().SourceText.ToString();
        source.Should().ContainAll("yield return this.@BaseValue;", "yield return this.@Number;");
        source.Should().NotContain(".@Computed");
    }

    [Fact(DisplayName = "Generated overrides inherited from a referenced assembly can be extended with derived state")]
    public void Generate_WithReferencedGeneratedBase_IncludesBaseAndDerivedComponents()
    {
        var baseCompilation = CreateCompilation("""
            public partial class StoredValue : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string BaseValue { get; } = "base";
            }
            """).WithAssemblyName("ReferencedGeneratedValueObjects");
        var (_, generatedBase) = Generate(baseCompilation);
        using var stream = new MemoryStream();
        generatedBase.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        var compilation = CreateCompilation("""
            public sealed partial class DerivedValue : StoredValue
            {
                public int Number { get; } = 7;
            }
            """).AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Single().SourceText.ToString();
        source.Should().ContainAll(
            "yield return this.@BaseValue;",
            "yield return this.@Number;",
            "public override string ToString()");
    }

    [Theory(DisplayName = "Inherited manual overrides are preserved regardless of unrelated attributes")]
    [InlineData("")]
    [InlineData("[System.Diagnostics.DebuggerStepThrough]")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"OtherGenerator\", \"1.0\")]")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(null!, \"1.0\")]")]
    public void Generate_WithInheritedManualMethods_PreservesBaseImplementations(string attribute)
    {
        var compilation = CreateCompilation($$"""
            public class ManualBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                {{attribute}}
                protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => ["manual"];
                {{attribute}}
                public override string ToString() => "manual";
            }
            public sealed partial class DerivedValue : ManualBase
            {
                public int Number { get; } = 7;
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().BeEmpty();
    }

    [Fact(DisplayName = "Inherited abstract overrides are implemented by the generator")]
    public void Generate_WithInheritedAbstractMethods_ImplementsBothOverrides()
    {
        var compilation = CreateCompilation("""
            public abstract class AbstractBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                protected abstract override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents();
                public abstract override string ToString();
            }
            public sealed partial class DerivedValue : AbstractBase
            {
                public int Number { get; init; }
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().ContainAll("yield return this.@Number;", "public override string ToString()");
    }

    [Fact(DisplayName = "Generator ignores unimplemented abstract properties while a type is being edited")]
    public void Generate_WithUnimplementedAbstractProperty_UsesOnlyStoredProperties()
    {
        var compilation = CreateCompilation("""
            public abstract class AbstractBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public abstract string Pending { get; }
            }
            public sealed partial class DerivedValue : AbstractBase
            {
                public int Number { get; } = 7;
            }
            """);

        var (result, output) = Generate(compilation);

        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().Contain("yield return this.@Number;").And.NotContain("this.@Pending");
        var diagnostic = output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(item => item.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be("CS0534");
        diagnostic.GetMessage().Should().Contain("Pending");
    }

    [Theory(DisplayName = "Invalid attributes do not cause the generator to replace inherited manual methods")]
    [InlineData("[Missing]", "CS0246")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode]", "CS7036")]
    public void Generate_WithInvalidInheritedMethodAttribute_PreservesManualMethods(
        string attribute,
        string diagnosticId)
    {
        var compilation = CreateCompilation($$"""
            public class ManualBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                {{attribute}}
                protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => ["manual"];
                public override string ToString() => "manual";
            }
            public sealed partial class DerivedValue : ManualBase;
            """);

        var (result, output) = Generate(compilation);

        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().BeEmpty();
        output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(item => item.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Should().NotBeEmpty().And.OnlyContain(item => item.Id == diagnosticId);
    }

    [Fact(DisplayName = "Missing metadata attribute dependencies do not change inherited methods or property selection")]
    public void Generate_WithUnavailableAttributeAssembly_PreservesManualMethodsAndStoredProperties()
    {
        var attributeCompilation = CreateCompilation("""
            public sealed class MarkerAttribute : System.Attribute;
            """).WithAssemblyName("OptionalAttributes");
        using var attributeStream = new MemoryStream();
        attributeCompilation.Emit(attributeStream, cancellationToken: TestContext.Current.CancellationToken)
            .Success.Should().BeTrue();
        var baseCompilation = CreateCompilation("""
            public class ManualBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                [Marker]
                protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => ["manual"];
                public override string ToString() => "manual";
            }
            public abstract class StoredBase : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string Stored { get; } = "stored";
                public string Computed
                {
                    [Marker]
                    get => "computed";
                }
            }
            """).WithAssemblyName("AttributedValueObjects")
            .AddReferences(MetadataReference.CreateFromImage(attributeStream.ToArray()));
        using var baseStream = new MemoryStream();
        baseCompilation.Emit(baseStream, cancellationToken: TestContext.Current.CancellationToken)
            .Success.Should().BeTrue();
        var compilation = CreateCompilation("""
            public sealed partial class ManualValue : ManualBase;
            public sealed partial class StoredValue : StoredBase
            {
                public int Number { get; } = 7;
            }
            """).AddReferences(MetadataReference.CreateFromImage(baseStream.ToArray()));

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().ContainAll("yield return this.@Stored;", "yield return this.@Number;")
            .And.NotContain("this.@Computed").And.NotContain("ManualValue");
    }
}
