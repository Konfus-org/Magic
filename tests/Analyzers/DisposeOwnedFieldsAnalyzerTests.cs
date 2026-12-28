using Xunit;

namespace Magic.Analyzers.Tests;

/// <summary>
/// MG0003: a class disposes each disposable field and property that it makes.
/// </summary>
public sealed class DisposeOwnedFieldsAnalyzerTests
{
    // What each text has beside its class: a part to hold, and the base class of the engine.
    private const string Shared = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using Magic.Utils;

        namespace Magic.Utils
        {
            public abstract class Disposable : IDisposable
            {
                public void Dispose() => OnDispose();
                protected virtual void OnDispose() { }
                protected T Track<T>(T held) where T : IDisposable => held;
                protected void Track(Action dispose) { }
            }
        }

        sealed class Part : IDisposable, IAsyncDisposable
        {
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }

        """;

    [Theory]
    [InlineData("Part _part = new();")]
    [InlineData("Part _part { get; } = new();")]
    [InlineData("Part _part; Owner() { _part = new Part(); }")]
    [InlineData("Part? _part; void Open() => _part ??= new Part();", "Part?")]
    [InlineData("IDisposable _part = new Part();", "IDisposable")]
    public Task APartThatTheClassMakesAndDoesNotDisposeIsReported(string members, string type = "Part") =>
        AssertReportsAsync(
            $"class Owner : IDisposable {{ {members} public void Dispose() {{ }} }}",
            $"'_part' of type '{type}' is made by this class but not disposed: dispose it in Dispose or DisposeAsync"
        );

    [Fact]
    public Task AClassOfTheEngineIsToldToTrackThePart() =>
        AssertReportsAsync(
            "class Owner : Disposable { Part _part = new(); }",
            "'_part' of type 'Part' is made by this class but not disposed: pass it to Track, or dispose it in a Track callback or in OnDispose"
        );

    [Theory]
    [InlineData("Part _part = new(); Owner() { Track(_part); }")]
    [InlineData("Part _part; Owner() { _part = Track(new Part()); }")]
    [InlineData("Part _part; Owner() { Track(_part = new Part()); }")]
    [InlineData("Part _part = new(); Owner() { Track(_part.Dispose); }")]
    [InlineData("Part _part = new(); Owner() { Track(Close); } void Close() => _part.Dispose();")]
    [InlineData("Part _part = new(); Owner() { Track(() => _part.Dispose()); }")]
    [InlineData("Part _part = new(); Owner() { Track(() => Close()); } void Close() => _part.Dispose();")]
    [InlineData("Part _part = new(); protected override void OnDispose() => _part.Dispose();")]
    public Task APartThatIsTrackedIsNotReported(string members) =>
        AssertReportsAsync($"class Owner : Disposable {{ {members} }}");

    [Theory]
    [InlineData("Part _part = new(); public void Dispose() => _part.Dispose();")]
    [InlineData("Part _part = new(); void IDisposable.Dispose() => _part.Dispose();")]
    [InlineData("Part? _part = new(); public void Dispose() => _part?.Dispose();")]
    [InlineData("Part? _part = new(); public void Dispose() => Interlocked.Exchange(ref _part, null)?.Dispose();")]
    [InlineData(
        "Part _part = new(); public void Dispose() => Close(); void Close() => End(); void End() => _part.Dispose();"
    )]
    public Task APartThatDisposeEndsIsNotReported(string members) =>
        AssertReportsAsync($"class Owner : IDisposable {{ {members} }}");

    [Fact]
    public Task APartThatDisposeAsyncEndsIsNotReported() =>
        AssertReportsAsync(
            "class Owner : IAsyncDisposable { Part _part = new(); public ValueTask DisposeAsync() => _part.DisposeAsync(); }"
        );

    [Fact]
    public Task APartThatOnlyAMethodThatDisposeDoesNotCallEndsIsReported() =>
        AssertReportsAsync(
            "class Owner : IDisposable { Part _part = new(); public void Dispose() { } void Close() => _part.Dispose(); }",
            "'_part' of type 'Part' is made by this class but not disposed: dispose it in Dispose or DisposeAsync"
        );

    [Theory]
    [InlineData("Part _part; Owner(Part part) { _part = part; }")]
    [InlineData("static Part _part = new();")]
    [InlineData("Task _task = new(() => { });")]
    public Task AMemberThatTheClassDoesNotOwnIsNotReported(string members) =>
        AssertReportsAsync($"class Owner : IDisposable {{ {members} public void Dispose() {{ }} }}");

    [Fact]
    public Task AClassThatIsNotDisposableIsNotReported() => AssertReportsAsync("class Owner { Part _part = new(); }");

    private static async Task AssertReportsAsync(string text, params string[] expected)
    {
        string[] messages = await Source
            .AnalyzeAsync(new DisposeOwnedFieldsAnalyzer(), Shared + text, TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        Assert.Equal(expected, messages);
    }
}
