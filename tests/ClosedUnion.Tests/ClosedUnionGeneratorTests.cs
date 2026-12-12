using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Macaron.Union.Tests;

[TestFixture]
public sealed class ClosedUnionGeneratorTests
{
    #region Constants
    private const string NestedUnionSource =
        """
        using Macaron.Union;

        namespace Example
        {
            [ClosedUnion]
            public abstract partial record Foo
            {
                partial record Bar();
                partial record Quz;
            }
        }
        """;

    private const string AdditionalCasesSource =
        """
        namespace Example
        {
            public partial record Foo
            {
                partial record Quz
                {
                    partial record Baz(int Arg = 7)
                    {
                        public string Label { get; init; } = "baz";
                    }
                }
            }
        }
        """;
    #endregion

    #region Fields
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(ClosedUnionAttribute).Assembly.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];
    #endregion

    #region Tests
    [Test]
    public void PartialDeclarationsShareOneGeneratedFilePerUnion()
    {
        const string source =
            """
            using Macaron.Union;

            namespace Macaron.Union.Tests
            {
                [ClosedUnion]
                public partial record Foo
                {
                    partial record Bar;
                }
            }

            namespace Other
            {
                [ClosedUnion]
                internal partial record Foo
                {
                    partial record Bar;
                }
            }
            """;

        const string extraDeclaration =
            """
            namespace Macaron.Union.Tests
            {
                public partial record Foo
                {
                    partial record Baz;
                }
            }
            """;

        var (runResult, output) = Generate(source, extraDeclaration);

        AssertNoErrors(output.GetDiagnostics());

        var sources = runResult.Results.Single().GeneratedSources;
        var fooSource = sources.Single(item => item.HintName == "Foo_0.71b54932.g.cs");
        var hintNames = sources.Select(item => item.HintName);
        var generatedCode = fooSource.SourceText.ToString();

        var foo = output.GetTypeByMetadataName("Macaron.Union.Tests.Foo")!;
        var cases = foo.GetTypeMembers();
        var caseNames = cases.Select(item => item.Name);
        var allCasesAreSealed = cases.All(item => item.IsSealed);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sources, Has.Length.EqualTo(2));
            Assert.That(hintNames, Is.Unique);
            Assert.That(generatedCode, Does.Contain("abstract partial record Foo"));
            Assert.That(generatedCode, Does.Contain("public static class FooFactory"));
            Assert.That(foo.IsAbstract, Is.True);
            Assert.That(caseNames, Is.EquivalentTo(new[] { "Bar", "Baz" }));
            Assert.That(allCasesAreSealed, Is.True);
        }
    }

    [TestCase("", "internal ", Accessibility.Internal)]
    [TestCase("internal ", "", Accessibility.Internal)]
    [TestCase("public ", "", Accessibility.Public)]
    public void GeneratedRootDeclaresInternalWhenAllPartialDeclarationsOmitAccessibility(
        string declaredAccessibility,
        string generatedAccessibility,
        Accessibility rootAccessibility
    )
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Bar;
            }
            """;
        var extraDeclaration = $"{declaredAccessibility}partial record Foo;";

        var (runResult, output) = Generate(source, extraDeclaration);

        var generatedSource = runResult.Results.Single().GeneratedSources.Single().SourceText;
        var generatedDeclaration = generatedSource.Lines
            .Select(line => line.ToString().Trim())
            .Single(line => line.EndsWith("partial record Foo", StringComparison.Ordinal));
        var root = output.GetTypeByMetadataName("Foo")!;

        AssertNoErrors(output.GetDiagnostics());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(generatedDeclaration, Is.EqualTo($"{generatedAccessibility}abstract partial record Foo"));
            Assert.That(root.DeclaredAccessibility, Is.EqualTo(rootAccessibility));
        }
    }

    [Test]
    public void MatchAndSwitchDispatchTheDirectCaseAndPassTheState()
    {
        const string consumer =
            """
            using static Example.FooFactory;

            namespace Example
            {
                public static class Consumer
                {
                    public static string Run()
                    {
                        var baz = Quz.Baz();
                        Foo foo = baz;

                        var result = foo.Match(
                            bar: _ => "bar",
                            quz: branch => branch.Match(
                                ":",
                                baz: (value, separator) =>
                                {
                                    var sameCase = ReferenceEquals(baz, value);

                                    return value.Label + separator + value.Arg + separator + sameCase;
                                }
                            )
                        );
                        foo.Switch(
                            "|",
                            bar: (_, state) => result += state + "wrong",
                            quz: (branch, state) => branch.Switch(baz: value => result += state + value.Arg)
                        );

                        Foo bar = Bar();

                        return result + bar.Match(bar: _ => "|bar", quz: _ => "|wrong");
                    }
                }
            }
            """;

        var (_, output) = Generate(NestedUnionSource, AdditionalCasesSource, consumer);
        var result = Run(output, "Example.Consumer");

        Assert.That(result, Is.EqualTo("baz:7:True|7|bar"));
    }

    [TestCase("null", "FooFactory")]
    [TestCase("\"\"", "FooFactory")]
    [TestCase("\"Cases\"", "FooCases")]
    public void FactorySuffixControlsTheName(string suffix, string factoryName)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion(FactorySuffix = {{suffix}})]
            public partial record Foo
            {
                partial record Bar();
            }
            """;

        var (_, output) = Generate(source);
        var factory = output.GetTypeByMetadataName(factoryName);

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(factory, Is.Not.Null);
        Assert.That(factory!.IsStatic, Is.True);
    }

    [TestCase("internal class FooFactory {}", "an existing type")]
    [TestCase("namespace FooFactory {}", "an existing namespace")]
    public void ExistingFactoryNameReportsTheUnionIdentifier(string existingDeclaration, string conflict)
    {
        var source =
            $$"""
            namespace Example
            {
                {{existingDeclaration}}
            }
            """;

        var (runResult, _) = Generate(NestedUnionSource, AdditionalCasesSource, source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0005"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(diagnostic.GetMessage(), Does.Contain("Example.FooFactory").And.Contain(conflict));
            Assert.That(identifier, Is.EqualTo("Foo"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void FactoryNameMatchingAnAccessibleReferencedTypeReportsTheSuffixValue()
    {
        const string source =
            """
            using Macaron.Union;

            namespace System
            {
                [ClosedUnion(FactorySuffix = Suffixes.Console)]
                public partial record Con
                {
                    partial record Bar;
                }

                internal static class Suffixes
                {
                    public const string Console = "sole";
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var option = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0005"));
            Assert.That(diagnostic.GetMessage(), Does.Contain("System.Console").And.Contain("an existing type"));
            Assert.That(option, Is.EqualTo("Suffixes.Console"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void DuplicateGeneratedFactoryNamesReportEachCandidateAndAllowOtherUnionsToGenerate()
    {
        const string source =
            """
            using Macaron.Union;

            namespace Example
            {
                [ClosedUnion(FactorySuffix = "tory")]
                public partial record FooFac
                {
                    partial record Bar;
                }
            }

            namespace Other
            {
                [ClosedUnion]
                public partial record Foo
                {
                    partial record Bar;
                }
            }
            """;

        var (runResult, output) = Generate(NestedUnionSource, AdditionalCasesSource, source);

        var generatorResult = runResult.Results.Single();
        var locations = generatorResult.Diagnostics
            .Select(diagnostic => GetSourceTextAt(diagnostic.Location))
            .ToArray();
        var diagnosticIds = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Id);
        var factory = output.GetTypeByMetadataName("Other.FooFactory");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.All.EqualTo("MCU0005"));
            Assert.That(locations, Is.EquivalentTo(new[] { "Foo", "\"tory\"" }));
            Assert.That(generatorResult.GeneratedSources, Has.Length.EqualTo(1));
            Assert.That(factory, Is.Not.Null);
        }
    }

    [Test]
    public void FactoryNameCanMatchAGenericTypeOrATypeInAnotherNamespace()
    {
        const string source =
            """
            namespace Example
            {
                public class FooFactory<T> {}
            }

            namespace Other
            {
                public class FooFactory {}
            }
            """;

        var (runResult, output) = Generate(NestedUnionSource, AdditionalCasesSource, source);
        var factory = output.GetTypeByMetadataName("Example.FooFactory");

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(factory, Is.Not.Null);
    }

    [Test]
    public void FactoryPreservesAliasedTypesAndOptionalDefaults()
    {
        const string source =
            """
            #nullable enable
            using Macaron.Union;
            using Token = System.Threading.CancellationToken;

            namespace @event
            {
                public enum Choice
                {
                    One = 1,
                    Two = 2,
                }

                [ClosedUnion]
                public partial record Foo
                {
                    private const int Count = 12;

                    partial record @case(
                        int @int = Count,
                        string? Text = "a\"b",
                        Choice Choice = Choice.Two,
                        decimal Amount = 3.5m,
                        Token Token = default,
                        float Ratio = 1.25f,
                        string? Maybe = null
                    );
                }

                public static class Consumer
                {
                    public static string Run()
                    {
                        var value = FooFactory.@case();

                        return $"{value.@int}|{value.Text}|{value.Choice}|"
                            + $"{value.Amount == 3.5m}|{value.Token == default}|"
                            + $"{value.Ratio == 1.25f}|{value.Maybe is null}";
                    }
                }
            }
            """;

        var (_, output) = Generate(source);
        var result = Run(output, "event.Consumer");

        Assert.That(result, Is.EqualTo("12|a\"b|Two|True|True|True|True"));
    }

    [Test]
    public void FactoryAcceptsCamelCaseNamedArgumentsAndForwardsThemToTheOriginalMembers()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Branch
                {
                    partial record Item(
                        int ItemData,
                        int URL,
                        int URLValue,
                        int UTF8Encoding,
                        int _Count,
                        int Class,
                        int Yield
                    );
                }

                partial record Other(int ItemData);
            }

            public static class Consumer
            {
                public static string Run()
                {
                    var item = FooFactory.Branch.Item(
                        @yield: 7,
                        @class: 6,
                        _Count: 5,
                        utf8Encoding: 4,
                        urlValue: 3,
                        url: 2,
                        itemData: 1
                    );
                    var other = FooFactory.Other(itemData: 8);

                    return $"{item.ItemData}|{item.URL}|{item.URLValue}|{item.UTF8Encoding}|"
                        + $"{item._Count}|{item.Class}|{item.Yield}|{other.ItemData}";
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo("1|2|3|4|5|6|7|8"));
    }

    [TestCase("ItemData", "itemData", "itemData")]
    [TestCase("Class", "@class", "class")]
    [TestCase("URL", "Url", "url")]
    public void DuplicateFactoryParameterNamesReportBothParameterIdentifiers(
        string firstParameter,
        string secondParameter,
        string generatedName
    )
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Branch
                {
                    partial record Item(int {{firstParameter}}, int {{secondParameter}});
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostics = generatorResult.Diagnostics;
        var identifiers = diagnostics.Select(diagnostic => GetSourceTextAt(diagnostic.Location));
        var diagnosticIds = diagnostics.Select(diagnostic => diagnostic.Id);
        var severities = diagnostics.Select(diagnostic => diagnostic.Severity);
        var messages = diagnostics.Select(diagnostic => diagnostic.GetMessage());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.All.EqualTo("MCU0010"));
            Assert.That(severities, Is.All.EqualTo(DiagnosticSeverity.Error));
            Assert.That(identifiers, Is.EquivalentTo(new[] { firstParameter, secondParameter }));
            Assert.That(
                messages,
                Is.All.Contain($"case 'Item' generates the factory parameter name '{generatedName}'")
            );
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [TestCase("Foo", "record Foo", "partial record Quz", "partial record Baz")]
    [TestCase("Quz", "partial record Foo", "record Quz", "partial record Baz")]
    [TestCase("Baz", "partial record Foo", "partial record Quz", "record Baz")]
    public void MissingPartialReportsTheRecordIdentifierAndSkipsItsUnion(
        string expectedIdentifier,
        string root,
        string branch,
        string leaf
    )
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            {{root}}
            {
                {{branch}}
                {
                    {{leaf}};
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0001"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(identifier, Is.EqualTo(expectedIdentifier));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [TestCase("Foo", "Quz")]
    [TestCase("Foo<T>", "Quz<U>")]
    public void GenericLeafReportsItsIdentifierAndSkipsItsUnion(string root, string branch)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record {{root}}
            {
                partial record {{branch}}
                {
                    partial record Baz<V>;
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0002"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(identifier, Is.EqualTo("Baz"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void GenericPartialUnionReportsEachGenericLeafOnceAndAllowsOtherUnionsToGenerate()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo<T>;

            [ClosedUnion]
            partial record Foo
            {
                partial record Bar;
            }
            """;

        const string extraDeclaration =
            """
            partial record Foo<T>
            {
                partial record Baz<TValue>;
                partial record Other<TValue>;
            }
            """;

        var (runResult, output) = Generate(source, extraDeclaration);

        var generatorResult = runResult.Results.Single();
        var identifiers = generatorResult.Diagnostics
            .Select(diagnostic => GetSourceTextAt(diagnostic.Location))
            .ToArray();
        var diagnosticIds = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Id);
        var factory = output.GetTypeByMetadataName("FooFactory");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.All.EqualTo("MCU0002"));
            Assert.That(identifiers, Is.EquivalentTo(new[] { "Other", "Baz" }));
            Assert.That(generatorResult.GeneratedSources, Has.Length.EqualTo(1));
            Assert.That(factory, Is.Not.Null);
        }
    }

    [TestCase("partial record None;")]
    [TestCase("partial record None();")]
    [TestCase("partial record None { public int Value => 1; }")]
    [TestCase("partial record None { public int GetValue() => 1; }")]
    [TestCase("partial record None { public static int Count { get; set; } }")]
    [TestCase("partial record None() { public None(int value = 0) : this() {} }")]
    public void EmptyCaseFactoryReusesInstanceByDefault(string declaration)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Option
            {
                {{declaration}}
            }

            public static class Consumer
            {
                public static bool Run() => ReferenceEquals(OptionFactory.None(), OptionFactory.None());
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.True);
    }

    [Test]
    public void CachedFactoryLeavesNewAndWithIndependent()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion(CacheEmptyCases = true)]
            partial record Option
            {
                partial record None;
                partial record __NoneCache;
            }

            public static class Consumer
            {
                public static object[] Run()
                {
                    var none = OptionFactory.None();

                    return new object[]
                    {
                        none,
                        OptionFactory.None(),
                        new Option.None(),
                        none with {},
                        OptionFactory.__NoneCache(),
                        OptionFactory.__NoneCache(),
                    };
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        var values = (object[])Run(output, "Consumer")!;

        Assert.That(values[1], Is.SameAs(values[0]));
        Assert.That(values[2], Is.Not.SameAs(values[0]));
        Assert.That(values[3], Is.Not.SameAs(values[0]));
        Assert.That(values[4], Is.Not.SameAs(values[0]));
        Assert.That(values[5], Is.SameAs(values[4]));
    }

    [TestCase("T")]
    [TestCase("__EmptyCache")]
    [TestCase("Instance")]
    public void EachClosedGenericFactoryCachesItsOwnEmptyCases(string typeParameter)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Root<{{typeParameter}}>
            {
                partial record Branch<U>
                {
                    partial record Empty();
                }
            }

            public static class Consumer
            {
                public static object[] Run()
                {
                    return new object[]
                    {
                        RootFactory<int>.Branch<string>.Empty(),
                        RootFactory<int>.Branch<string>.Empty(),
                        RootFactory<long>.Branch<string>.Empty(),
                        RootFactory<int>.Branch<object>.Empty(),
                    };
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        var values = (object[])Run(output, "Consumer")!;

        Assert.That(values[1], Is.SameAs(values[0]));
        Assert.That(values[2], Is.Not.SameAs(values[0]));
        Assert.That(values[3], Is.Not.SameAs(values[0]));
    }

    [Test]
    public void DisablingCacheAppliesToAllBranchesOfTheUnion()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion(CacheEmptyCases = false, FactorySuffix = "Cases")]
            partial record Option<T>
            {
                partial record None;

                partial record Branch
                {
                    partial record Empty;
                }
            }

            public static class Consumer
            {
                public static object[] Run()
                {
                    return new object[]
                    {
                        OptionCases<int>.None(),
                        OptionCases<int>.None(),
                        OptionCases<int>.Branch.Empty(),
                        OptionCases<int>.Branch.Empty(),
                    };
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        var values = (object[])Run(output, "Consumer")!;

        Assert.That(values[1], Is.Not.SameAs(values[0]));
        Assert.That(values[3], Is.Not.SameAs(values[2]));
    }

    [TestCase("partial record Item(int Value = 42);")]
    [TestCase("partial record Item { private int _value; }")]
    [TestCase("partial record Item { public int Value { get; init; } }")]
    [TestCase("partial record Item { public event System.Action Changed; }")]
    public void CaseWithInstanceStorageIsCreatedOnEachCall(string declaration)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Option
            {
                {{declaration}}
            }

            public static class Consumer
            {
                public static bool Run() => ReferenceEquals(OptionFactory.Item(), OptionFactory.Item());
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.False);
    }

    [TestCase("public int Value { get; set; }", "", "")]
    [TestCase("", "private int _value;", "")]
    [TestCase("", "", "public event System.Action Changed;")]
    public void InstanceStorageInAnyPartialDeclarationPreventsCaching(
        string rootMember,
        string branchMember,
        string leafMember
    )
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Root
            {
                partial record Branch
                {
                    partial record Leaf;
                }
            }

            public static class Consumer
            {
                public static bool Run() => ReferenceEquals(RootFactory.Branch.Leaf(), RootFactory.Branch.Leaf());
            }
            """;

        var additionalSource =
            $$"""
            partial record Root
            {
                {{rootMember}}

                partial record Branch
                {
                    {{branchMember}}

                    partial record Leaf
                    {
                        {{leafMember}}
                    }
                }
            }
            """;

        var (run, output) = Generate(source, additionalSource);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.False);
    }

    [TestCase("public None()")]
    [TestCase("public None(int value = 0)")]
    [TestCase("public None(params int[] values)")]
    public void FactoryRunsUserConstructorOnEveryCall(string constructor)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Option
            {
                partial record None
                {
                    public static int Count;

                    {{constructor}} => Count++;
                }
            }

            public static class Consumer
            {
                public static int Run()
                {
                    OptionFactory.None();
                    OptionFactory.None();

                    return Option.None.Count;
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo(2));
    }

    [Test]
    public void PassingBaseArgumentsOnlyDisablesCachingForThatConstructorPath()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Root()
            {
                public static int Count;

                protected Root(int value) : this() => Count += value;

                partial record Empty() : Root();
                partial record Custom() : Root(1);
            }

            public static class Consumer
            {
                public static object[] Run()
                {
                    var first = RootFactory.Custom();
                    var second = RootFactory.Custom();

                    return new object[] { first, second, RootFactory.Empty(), RootFactory.Empty(), Root.Count };
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        var values = (object[])Run(output, "Consumer")!;

        Assert.That(values[1], Is.Not.SameAs(values[0]));
        Assert.That(values[3], Is.SameAs(values[2]));
        Assert.That(values[4], Is.EqualTo(2));
    }

    [TestCase("private int _value;")]
    [TestCase("protected Base() {}")]
    [TestCase("protected Base(int value = 1) {}")]
    public void StorageOrUserConstructorAboveTheUnionRootPreventsCaching(string member)
    {
        var source =
            $$"""
            using Macaron.Union;

            abstract record Base
            {
                {{member}}
            }

            abstract record Intermediate : Base;

            [ClosedUnion]
            partial record Root : Intermediate
            {
                partial record Empty;
            }

            public static class Consumer
            {
                public static bool Run() => ReferenceEquals(RootFactory.Empty(), RootFactory.Empty());
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.False);
    }

    [Test]
    public void StatelessBaseAndUnusedConstructorOverloadAllowCaching()
    {
        const string source =
            """
            using Macaron.Union;

            abstract record Base()
            {
                protected Base(int value) : this() {}

                public int GetValue() => 42;
            }

            [ClosedUnion]
            partial record Root<T> : Base
            {
                partial record Branch
                {
                    partial record Empty;
                }
            }

            public static class Consumer
            {
                public static bool Run()
                {
                    var first = RootFactory<int>.Branch.Empty();
                    var second = RootFactory<int>.Branch.Empty();

                    return ReferenceEquals(first, second);
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.True);
    }

    [Test]
    public void UserConstructorOnBranchRunsForEveryLeafCreation()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Root
            {
                partial record Branch
                {
                    public static int Count;

                    protected Branch() => Count++;

                    partial record Empty;
                }

                partial record Other;
            }

            public static class Consumer
            {
                public static object[] Run()
                {
                    RootFactory.Branch.Empty();
                    RootFactory.Branch.Empty();

                    return new object[] { Root.Branch.Count, RootFactory.Other(), RootFactory.Other() };
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        var values = (object[])Run(output, "Consumer")!;

        Assert.That(values[0], Is.EqualTo(2));
        Assert.That(values[1], Is.SameAs(values[2]));
    }

    [Test]
    public void FailingTypeInitializerDoesNotPreventCachingAnotherCase()
    {
        const string source =
            """
            using System;
            using Macaron.Union;

            [ClosedUnion]
            partial record Root
            {
                partial record Broken
                {
                    static Broken() => throw new InvalidOperationException();
                }

                partial record Empty;
            }

            public static class Consumer
            {
                public static bool Run()
                {
                    try
                    {
                        RootFactory.Broken();
                    }
                    catch (TypeInitializationException)
                    {
                        return ReferenceEquals(RootFactory.Empty(), RootFactory.Empty());
                    }

                    return false;
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.True);
    }

    [Test]
    public void GenericRootAndBranchesDispatchOneLevelAtATime()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo<T>
            {
                partial record Bar<U>
                {
                    partial record Baz<V>
                    {
                        partial record Leaf(T First, U Second, V Third);
                    }
                }
            }

            public static class Consumer
            {
                public static string Run()
                {
                    Foo<int> foo = FooFactory<int>.Bar<string>.Baz<char>.Leaf(1, "two", '3');
                    string result = "";

                    foo.Switch<string>(bar: branch =>
                    {
                        branch.Switch<char, string>("!", baz: (baz, suffix) =>
                        {
                            result = baz.Match(leaf: value => $"{value.First}{value.Second}{value.Third}{suffix}");
                        });
                    });

                    return foo.Match<string, string, string>(
                        result,
                        bar: (bar, state) => bar.Match(
                            baz: (Foo<int>.Bar<string>.Baz<char> value) => value.Match(state, (leaf, text) => text + leaf.First)
                        )
                    );
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo("1two3!1"));
    }

    [Test]
    public void SiblingBranchesInferIndependentTypeArgumentsAndKeepTheirOwnConstraints()
    {
        const string source =
            """
            #nullable enable
            using System;
            using Macaron.Union;

            [ClosedUnion]
            public partial record Pair<TState, TResult>
                where TState : notnull
                where TResult : class?
            {
                partial record Left<U> where U : unmanaged, IComparable<U>
                {
                    partial record Item(TState Key, U Value);
                }

                partial record Right<U> where U : class, IComparable<U>
                {
                    partial record Item(TResult Label, U Value);
                }
            }

            public static class Consumer
            {
                public static string Run()
                {
                    Pair<int, string?> pair = PairFactory<int, string?>.Right<string>.Item(null, "ok");
                    string result = "";

                    pair.Switch(
                        left: (Pair<int, string?>.Left<int> left) => result = "wrong",
                        right: (Pair<int, string?>.Right<string> right) => result = right.Match(item => item.Value)
                    );

                    return pair.Match<int, string, int, string>(
                        42,
                        left: (left, state) => "wrong",
                        right: (right, state) => result + state
                    );
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo("ok42"));
    }

    [Test]
    public void BranchConstraintsReferToOuterAndRenamedMethodTypeParameters()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Root<T> where T : class
            {
                partial record Branch<TResult, TState, @event>
                    where TResult : T, new()
                    where TState : TResult
                    where @event : struct
                {
                    partial record Value(TState Data, @event Code);
                }
            }

            public class Data {}

            public static class Consumer
            {
                public static int Run()
                {
                    Root<object> root = RootFactory<object>.Branch<Data, Data, int>.Value(new Data(), 7);

                    return root.Match<Data, Data, int, int>(branch => branch.Match(value => value.Code));
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo(7));
    }

    [TestCase("value.Switch<object>(branch => {})")]
    [TestCase("value.Match<object, int>(branch => 1)")]
    [TestCase("value.Switch<object, int>(1, (branch, state) => {})")]
    [TestCase("value.Match<object, int, int>(1, (branch, state) => state)")]
    public void MismatchedBranchTypeArgumentThrowsInvalidOperationException(string call)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Root
            {
                partial record Branch<T>
                {
                    partial record Leaf;
                }
            }

            public static class Consumer
            {
                public static void Run()
                {
                    Root value = RootFactory.Branch<string>.Leaf();

                    {{call}};
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(
            () => Run(output, "Consumer"),
            Throws.TypeOf<TargetInvocationException>().With.InnerException.TypeOf<InvalidOperationException>()
        );
    }

    [Test]
    public void FactoriesWithDifferentAritiesCanShareAName()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Option
            {
                partial record None;
            }

            [ClosedUnion]
            partial record Option<T>
            {
                partial record Some(T Value);
                partial record None;
            }

            class OptionFactory<T, U> {}

            public static class Consumer
            {
                public static int Run()
                {
                    Option<int> value = OptionFactory<int>.Some(23);

                    return value.Match(some: item => item.Value, none: _ => 0);
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(run.GeneratedTrees, Has.Length.EqualTo(2));
        Assert.That(Run(output, "Consumer"), Is.EqualTo(23));
    }

    [Test]
    public void GenericFactoryConflictsWithExistingTypeOfSameArity()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Option<T>
            {
                partial record Some(T Value);
            }

            class OptionFactory<U> {}
            """;

        var (run, _) = Generate(source);

        var diagnostic = run.Diagnostics.Single();

        Assert.That(diagnostic.Id, Is.EqualTo("MCU0005"));
        Assert.That(GetSourceTextAt(diagnostic.Location), Is.EqualTo("Option"));
        Assert.That(run.GeneratedTrees, Is.Empty);
    }

    [Test]
    public void GenericFactoriesWithSameNameAndArityReportBothCandidates()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo<T>
            {
                partial record Item(T Value);
            }

            [ClosedUnion(FactorySuffix = "tory")]
            partial record FooFac<U>
            {
                partial record Item(U Value);
            }
            """;

        var (run, _) = Generate(source);

        var identifiers = run.Diagnostics.Select(diagnostic => GetSourceTextAt(diagnostic.Location));
        var ids = run.Diagnostics.Select(diagnostic => diagnostic.Id);

        Assert.That(ids, Is.All.EqualTo("MCU0005"));
        Assert.That(identifiers, Is.EquivalentTo(new[] { "Foo", "\"tory\"" }));
        Assert.That(run.GeneratedTrees, Is.Empty);
    }

    [Test]
    public void GenericRootWithoutCasesGeneratesNothing()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Empty<T>;
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(run.Diagnostics, Is.Empty);
        Assert.That(run.GeneratedTrees, Is.Empty);
    }

    [Test]
    public void GenericPartialBranchUsesConstraintsDeclaredInAnotherFile()
    {
        const string source =
            """
            #nullable enable
            using Macaron.Union;

            [ClosedUnion(FactorySuffix = "Cases")]
            public partial record Root<T>
            {
                partial record Branch<U>;
            }

            public static class Consumer
            {
                public static string Run()
                {
                    Root<string> root = RootCases<string>.Branch<string>.Item("abc");

                    return root.Match<string, string>(branch => branch.Match(item => item.Value));
                }
            }
            """;

        const string additionalSource =
            """
            #nullable enable
            using Constraint = System.IComparable<string>;

            public partial record Root<T> where T : class
            {
                partial record Branch<U> where U : T, Constraint
                {
                    partial record Item(U Value);
                }
            }
            """;

        var (run, output) = Generate(source, additionalSource);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo("abc"));
    }

    [Test]
    public void DispatchTypeParametersAvoidCallbackAndLocalNames()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Root
            {
                partial record Branch<branch, state, caseValue>
                {
                    partial record Item(branch First, state Second, caseValue Third);
                }
            }

            public static class Consumer
            {
                public static int Run()
                {
                    Root root = RootFactory.Branch<int, int, int>.Item(1, 2, 3);

                    return root.Match<int, int, int, int, int>(
                        4,
                        branch: (branch, state) => branch.Match(item => item.First + item.Second + item.Third + state)
                    );
                }
            }
            """;

        var (run, output) = Generate(source);

        AssertNoErrors(run.Diagnostics);
        Assert.That(Run(output, "Consumer"), Is.EqualTo(10));
    }

    [TestCase("T")]
    [TestCase("U")]
    public void ShadowingAnEnclosingTypeParameterReportsTheInnerParameter(string name)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Root<T>
            {
                partial record Middle<U>
                {
                    partial record Branch<V, {{name}}>
                    {
                        partial record Leaf;
                    }
                }
            }
            """;

        var (run, _) = Generate(source);

        var diagnostic = run.Diagnostics.Single();
        var location = diagnostic.Location;
        var innerParameter = source.IndexOf($"Branch<V, {name}>", StringComparison.Ordinal) + "Branch<V, ".Length;

        Assert.That(diagnostic.Id, Is.EqualTo("MCU0011"));
        Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
        Assert.That(GetSourceTextAt(location), Is.EqualTo(name));
        Assert.That(location.SourceSpan.Start, Is.EqualTo(innerParameter));
        Assert.That(run.GeneratedTrees, Is.Empty);
    }

    [Test]
    public void FactoryAcceptsClosedGenericCaseValues()
    {
        const string source =
            """
            using System.Collections.Generic;
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                partial record Bar(List<int> Values)
                {
                    public List<int> Defaults { get; } = new() { 5 };
                }
            }

            public static class Consumer
            {
                public static int Run()
                {
                    var values = new List<int> { 7 };
                    var value = FooFactory.Bar(values);

                    return value.Values[0] + value.Defaults[0];
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo(12));
    }

    [TestCase("public void Switch(int count) {}", "Switch")]
    [TestCase("public int @Match => 0;", "@Match")]
    [TestCase("public static int Switch;", "Switch")]
    public void ReservedMemberNameInAnotherPartialDeclarationReportsItsIdentifier(
        string member,
        string expectedIdentifier
    )
    {
        var extraDeclaration =
            $$"""
            namespace Example
            {
                public partial record Foo
                {
                    {{member}}
                }
            }
            """;

        var (runResult, _) = Generate(NestedUnionSource, AdditionalCasesSource, extraDeclaration);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0003"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(location.SourceTree!.FilePath, Is.EqualTo("Input2.cs"));
            Assert.That(identifier, Is.EqualTo(expectedIdentifier));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [TestCase("Switch")]
    [TestCase("Match")]
    public void ReservedRootNameReportsTheRecordIdentifier(string name)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record {{name}}
            {
                partial record Bar;
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0003"));
            Assert.That(identifier, Is.EqualTo(name));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void ReservedNestedBranchAndCaseNamesEachReportOneDiagnostic()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Switch
                {
                    partial record Match;
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var identifiers = generatorResult.Diagnostics
            .Select(diagnostic => GetSourceTextAt(diagnostic.Location))
            .ToArray();
        var diagnosticIds = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.All.EqualTo("MCU0003"));
            Assert.That(identifiers, Is.EquivalentTo(new[] { "Switch", "Match" }));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void ReservedNameOfPositionalPropertyReportsTheParameterIdentifier()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo(int Match = 0)
            {
                partial record Bar;
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0003"));
            Assert.That(identifier, Is.EqualTo("Match"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void InheritedMatchOverloadIsAvailableAlongsideGeneratedMatch()
    {
        const string source =
            """
            using Macaron.Union;

            public abstract record BaseRecord
            {
                public int Match() => 5;
            }

            [ClosedUnion]
            public partial record Foo : BaseRecord
            {
                partial record Bar;
            }

            public static class Consumer
            {
                public static int Run()
                {
                    Foo value = FooFactory.Bar();

                    return value.Match() + value.Match(bar: _ => 7);
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo(12));
    }

    [Test]
    public void LeafRecordCanDeclareItsOwnMatch()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                partial record Bar
                {
                    public int Match() => 5;
                }
            }
            """;

        var (runResult, output) = Generate(source);

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(runResult.Results.Single().GeneratedSources, Has.Length.EqualTo(1));
    }

    [TestCase("URL", "url")]
    [TestCase("URLValue", "urlValue")]
    [TestCase("IOStream", "ioStream")]
    [TestCase("XMLHttpRequest", "xmlHttpRequest")]
    [TestCase("UTF8Encoding", "utf8Encoding")]
    [TestCase("URL_Parser", "url_Parser")]
    [TestCase("MaxURL", "maxURL")]
    [TestCase("_URL", "_URL")]
    [TestCase("URLs", "urLs")]
    [TestCase("IPv6Address", "iPv6Address")]
    public void SwitchAndMatchAcceptTheGeneratedCallbackName(string caseName, string callbackName)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record {{caseName}}(int Value);
            }

            public static class Consumer
            {
                public static int Run()
                {
                    Foo value = FooFactory.{{caseName}}(7);
                    var switched = 0;

                    value.Switch({{callbackName}}: item => switched = item.Value);
                    var matched = value.Match({{callbackName}}: item => item.Value * 10);

                    return matched + switched;
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo(77));
    }

    [TestCase("ItemData", "itemData")]
    [TestCase("URL", "Url")]
    public void DuplicateCallbackNamesAcrossPartialDeclarationsReportBothCaseIdentifiers(
        string firstCase,
        string secondCase
    )
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Branch
                {
                    partial record {{firstCase}};
                }
            }
            """;

        var extraDeclaration =
            $$"""
            partial record Foo
            {
                partial record Branch
                {
                    partial record {{secondCase}};
                }
            }
            """;

        var (runResult, _) = Generate(source, extraDeclaration);

        var generatorResult = runResult.Results.Single();
        var identifiers = generatorResult.Diagnostics
            .Select(diagnostic => GetSourceTextAt(diagnostic.Location))
            .ToArray();
        var diagnosticIds = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Id);
        var severities = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Severity);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.All.EqualTo("MCU0004"));
            Assert.That(severities, Is.All.EqualTo(DiagnosticSeverity.Error));
            Assert.That(identifiers, Is.EquivalentTo(new[] { firstCase, secondCase }));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [TestCase("State")]
    [TestCase("@state")]
    public void CallbackNameMatchingStateReportsTheCaseIdentifier(string caseName)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record {{caseName}};
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0004"));
            Assert.That(diagnostic.GetMessage(), Does.Contain("the state parameter"));
            Assert.That(identifier, Is.EqualTo(caseName));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void CallbackNamesCanRepeatInDifferentBranches()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                partial record Left
                {
                    partial record ItemData;
                }

                partial record Right
                {
                    partial record itemData;
                }
            }
            """;

        var (runResult, output) = Generate(source);

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(runResult.Results.Single().GeneratedSources, Has.Length.EqualTo(1));
    }

    [Test]
    public void CallbackNamesTakePriorityOverTheGeneratedLocalVariable()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                partial record CaseValue(int Num);
                partial record CaseValue_(int Num);
            }

            public static class Consumer
            {
                public static int Run()
                {
                    Foo first = FooFactory.CaseValue(5);
                    Foo second = FooFactory.CaseValue_(7);

                    var result = first.Match(
                        2,
                        caseValue: (value, state) => value.Num + state,
                        caseValue_: (_, _) => -1
                    );
                    second.Switch(
                        caseValue: _ => result = -1,
                        caseValue_: value => result += value.Num
                    );

                    return result;
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo(14));
    }
    [TestCase("partial class", LanguageVersion.CSharp9, "must be declared as a record class")]
    [TestCase("file partial record", LanguageVersion.CSharp11, "cannot be file-local")]
    public void UnsupportedRootDeclarationReportsItsIdentifier(
        string declaration,
        LanguageVersion languageVersion,
        string reason
    )
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion]
            {{declaration}} Foo
            {
                partial record Bar;
            }
            """;

        var (runResult, _) = Generate(languageVersion, source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var identifier = GetSourceTextAt(diagnostic.Location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0006"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(diagnostic.GetMessage(), Does.Contain(reason));
            Assert.That(identifier, Is.EqualTo("Foo"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }
    [Test]
    public void ClosedUnionInsideAnotherUnionReportsEachNestedAttribute()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            partial record Foo
            {
                [ClosedUnion(FactorySuffix = "Cases")]
                partial record Bar;

                partial class Helper
                {
                    [ClosedUnion]
                    partial record Baz;
                }
            }
            """;

        var (runResult, output) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnosticIds = generatorResult.Diagnostics.Select(diagnostic => diagnostic.Id);
        var diagnosticLocations = generatorResult.Diagnostics.Select(diagnostic => GetSourceTextAt(diagnostic.Location));
        var factory = output.GetTypeByMetadataName("FooFactory");
        var expectedLocations = new[] { "ClosedUnion(FactorySuffix = \"Cases\")", "ClosedUnion" };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnosticIds, Is.EquivalentTo(new[] { "MCU0007", "MCU0007" }));
            Assert.That(diagnosticLocations, Is.EquivalentTo(expectedLocations));
            Assert.That(generatorResult.GeneratedSources, Has.Length.EqualTo(1));
            Assert.That(factory, Is.Not.Null);
        }
    }

    [Test]
    public void NestedClosedUnionWithoutAnEnclosingUnionDoesNotReportADiagnostic()
    {
        const string source =
            """
            using Macaron.Union;

            partial class Container
            {
                [ClosedUnion]
                partial record Foo
                {
                    partial record Bar;
                }
            }
            """;

        var (runResult, _) = Generate(source);

        Assert.That(runResult.Diagnostics, Is.Empty);
    }
    [TestCase("\"-Cases\"", "Foo-Cases")]
    [TestCase("Suffixes.Invalid", "Foo.Cases")]
    public void InvalidFactoryNameReportsTheSuffixExpression(string suffixExpression, string factoryName)
    {
        var source =
            $$"""
            using Macaron.Union;

            [ClosedUnion(FactorySuffix = {{suffixExpression}})]
            partial record Foo
            {
                partial record Bar;
            }

            static class Suffixes
            {
                public const string Invalid = ".Cases";
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var option = GetSourceTextAt(diagnostic.Location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0008"));
            Assert.That(diagnostic.GetMessage(), Does.Contain(factoryName));
            Assert.That(option, Is.EqualTo(suffixExpression));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void FactoryNameThatIsAKeywordCanBeEscaped()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion(FactorySuffix = "ass")]
            partial record cl
            {
                partial record Bar;
            }
            """;

        var (runResult, output) = Generate(source);
        var factory = output.GetTypeByMetadataName("class");

        AssertNoErrors(output.GetDiagnostics());
        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(factory, Is.Not.Null);
    }
    [TestCase("private")]
    [TestCase("protected")]
    [TestCase("private protected")]
    public void InaccessibleCaseReportsThePartialDeclarationWithTheModifier(string accessibility)
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                partial record Bar;
            }
            """;

        var extraDeclaration =
            $$"""
            public partial record Foo
            {
                {{accessibility}} partial record Bar;
            }
            """;

        var (runResult, _) = Generate(source, extraDeclaration);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var location = diagnostic.Location;
        var identifier = GetSourceTextAt(location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0009"));
            Assert.That(diagnostic.Severity, Is.EqualTo(DiagnosticSeverity.Error));
            Assert.That(location.SourceTree!.FilePath, Is.EqualTo("Input1.cs"));
            Assert.That(identifier, Is.EqualTo("Bar"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void InaccessibleContainingBranchReportsTheBranchInsteadOfItsPublicCase()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                private partial record Branch
                {
                    public partial record Bar;
                }
            }
            """;

        var (runResult, _) = Generate(source);

        var generatorResult = runResult.Results.Single();
        var diagnostic = generatorResult.Diagnostics.Single();
        var identifier = GetSourceTextAt(diagnostic.Location);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Id, Is.EqualTo("MCU0009"));
            Assert.That(identifier, Is.EqualTo("Branch"));
            Assert.That(generatorResult.GeneratedSources, Is.Empty);
        }
    }

    [Test]
    public void FactoryCanReachCasesAccessibleWithinTheAssembly()
    {
        const string source =
            """
            using Macaron.Union;

            [ClosedUnion]
            public partial record Foo
            {
                internal partial record Branch
                {
                    partial record Bar(int Number);
                }

                protected internal partial record Baz(int Number);

                private class Helper { }
            }

            public static class Consumer
            {
                public static int Run()
                {
                    var bar = FooFactory.Branch.Bar(3);
                    var baz = FooFactory.Baz(5);

                    return bar.Number + baz.Number;
                }
            }
            """;

        var (runResult, output) = Generate(source);
        var result = Run(output, "Consumer");

        Assert.That(runResult.Diagnostics, Is.Empty);
        Assert.That(result, Is.EqualTo(8));
    }
    #endregion

    #region Helpers
    private static (GeneratorDriverRunResult Run, Compilation Output) Generate(params string[] sources)
    {
        return Generate(LanguageVersion.CSharp9, sources);
    }

    private static (GeneratorDriverRunResult Run, Compilation Output) Generate(
        LanguageVersion languageVersion,
        params string[] sources
    )
    {
        var parseOptions = new CSharpParseOptions(languageVersion);
        var trees = sources.Select((source, index) =>
        {
            return CSharpSyntaxTree.ParseText(source, parseOptions, path: $"Input{index}.cs");
        });

        var compilation = CSharpCompilation.Create(
            assemblyName: "Macaron.ClosedUnion.Tests",
            syntaxTrees: trees,
            references: References,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var driver = CSharpGeneratorDriver.Create(
            generators: new[] { new ClosedUnionGenerator().AsSourceGenerator() },
            parseOptions: parseOptions
        );

        var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        return (result.GetRunResult(), output);
    }

    private static object? Run(Compilation output, string consumerType)
    {
        using var stream = new MemoryStream();
        var emitResult = output.Emit(stream);

        AssertNoErrors(emitResult.Diagnostics);

        var assembly = Assembly.Load(stream.ToArray());
        var method = assembly.GetType(consumerType)!.GetMethod("Run")!;

        return method.Invoke(null, null);
    }

    private static string GetSourceTextAt(Location location)
    {
        return location.SourceTree!.GetText().ToString(location.SourceSpan);
    }

    private static void AssertNoErrors(IEnumerable<Diagnostic> diagnostics)
    {
        var errors = diagnostics
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        var message = string.Join<Diagnostic>(Environment.NewLine, errors);

        Assert.That(
            actual: errors,
            expression: Is.Empty,
            message: message
        );
    }
    #endregion
}
