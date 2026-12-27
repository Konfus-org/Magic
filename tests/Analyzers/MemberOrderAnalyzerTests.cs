using Xunit;

namespace Magic.Analyzers.Tests;

/// <summary>
/// MG0001: the order of the members of a type.
/// </summary>
public sealed class MemberOrderAnalyzerTests
{
    [Theory]
    [InlineData("C() { }", "int _field;", "'_field' belongs before 'C'")]
    [InlineData("~C() { }", "C() { }", "'C' belongs before 'C'")]
    [InlineData("event System.Action Event;", "~C() { }", "'C' belongs before 'Event'")]
    [InlineData("int Property { get; }", "event System.Action Event;", "'Event' belongs before 'Property'")]
    [InlineData("int this[int i] => i;", "int Property { get; }", "'Property' belongs before 'this'")]
    [InlineData(
        "public static implicit operator int(C c) => 0;",
        "int this[int i] => i;",
        "'this' belongs before 'int'"
    )]
    [InlineData(
        "public static C operator +(C a, C b) => a;",
        "public static implicit operator int(C c) => 0;",
        "'int' belongs before '+'"
    )]
    [InlineData("void Method() { }", "public static C operator +(C a, C b) => a;", "'+' belongs before 'Method'")]
    [InlineData("delegate void Delegate();", "void Method() { }", "'Method' belongs before 'Delegate'")]
    [InlineData("enum Enum { }", "delegate void Delegate();", "'Delegate' belongs before 'Enum'")]
    [InlineData("interface Interface { }", "enum Enum { }", "'Enum' belongs before 'Interface'")]
    [InlineData("struct Struct { }", "interface Interface { }", "'Interface' belongs before 'Struct'")]
    [InlineData("class Class { }", "struct Struct { }", "'Struct' belongs before 'Class'")]
    [InlineData("record Record;", "record struct RecordStruct;", "'RecordStruct' belongs before 'Record'")]
    public Task AMemberGoesBeforeOneOfALaterKind(string first, string second, string expected) =>
        AssertReportsAsync($"class C {{ {first} {second} }}", expected);

    [Theory]
    [InlineData("internal", "public")]
    [InlineData("protected internal", "internal")]
    [InlineData("protected", "protected internal")]
    [InlineData("private protected", "protected")]
    [InlineData("private", "private protected")]
    [InlineData("", "private protected")]
    public Task AMemberGoesBeforeOneOfLessAccess(string less, string more) =>
        AssertReportsAsync($"class C {{ {less} void A() {{ }} {more} void B() {{ }} }}", "'B' belongs before 'A'");

    [Fact]
    public Task AConstantGoesBeforeTheOtherFields() =>
        AssertReportsAsync("class C { static int _a; const int B = 1; }", "'B' belongs before '_a'");

    [Fact]
    public Task AStaticMemberGoesBeforeOneOfAnObject() =>
        AssertReportsAsync("class C { void A() { } static void B() { } }", "'B' belongs before 'A'");

    [Fact]
    public Task DisposeGoesBeforeTheOtherMethods() =>
        AssertReportsAsync("class C { public void A() { } public void Dispose() { } }", "'Dispose' belongs before 'A'");

    [Fact]
    public Task AMemberOfAnInterfaceWithNoModifierIsPublic() =>
        AssertReportsAsync("interface I { private void A() { } void B(); }", "'B' belongs before 'A'");

    [Fact]
    public Task ATypeIsReportedAtItsFirstMemberOutOfOrder() =>
        AssertReportsAsync("class C { class D { } void A() { } int B { get; } int _c; }", "'A' belongs before 'D'");

    [Fact]
    public Task MembersInOrderAreNotReported() =>
        AssertReportsAsync(
            """
            class C : System.IDisposable
            {
                public const int First = 1;
                private const int Second = 2;
                private static int _third;
                private int _fourth;
                public C() { }
                public int Fifth { get; }
                public static void Sixth() { }
                public void Dispose() { }
                public void Eighth() { }
                public void Seventh() { }
                private void Ninth() { }
                private enum Tenth { }
            }
            """
        );

    private static async Task AssertReportsAsync(string text, params string[] expected)
    {
        string[] messages = await Source
            .AnalyzeAsync(new MemberOrderAnalyzer(), text, TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        Assert.Equal(expected, messages);
    }
}
