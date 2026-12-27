using Magic.Utils;
using Xunit;

namespace Magic.Tests.Utils;

/// <summary>
/// What ends with its owner.
/// </summary>
public sealed class DisposableTests
{
    [Fact]
    public void DisposeRunsTheEndOfTheOwnerAndThenOfWhatItTracksLastFirst()
    {
        List<string> ended = [];
        Owner owner = new(ended);
        owner.Add("first");
        owner.Add("second");

        owner.Dispose();

        Assert.Equal(["owner", "second", "first"], ended);
    }

    [Fact]
    public void ASecondDisposeEndsNothingAgain()
    {
        List<string> ended = [];
        Owner owner = new(ended);
        owner.Add("first");
        owner.Dispose();
        ended.Clear();

        owner.Dispose();

        Assert.Empty(ended);
    }

    [Fact]
    public void WhatIsTrackedAfterTheEndIsRefused()
    {
        Owner owner = new([]);
        owner.Dispose();

        void Add() => owner.Add("late");

        Assert.Throws<ObjectDisposedException>(Add);
    }

    [Fact]
    public void WhatIsTrackedAfterTheEndEndsAtOnce()
    {
        List<string> ended = [];
        Owner owner = new(ended);
        owner.Dispose();
        ended.Clear();

        Record.Exception(() => owner.Add("late"));

        Assert.Equal(["late"], ended);
    }

    private sealed class Owner(List<string> ended) : Disposable
    {
        public void Add(string name) => Track(() => ended.Add(name));

        protected override void OnDispose() => ended.Add("owner");
    }
}
