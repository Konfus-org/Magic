using Magic.Utils;
using Xunit;

namespace Magic.Tests.Utils;

/// <summary>
/// What a call gives when it can fail.
/// </summary>
public sealed class ResultTests
{
    [Fact]
    public void FindFailureGivesTheFirstFailure()
    {
        Result found = Result.FindFailure(Result.Success(), Result.Failure("first"), Result.Failure("second"));

        Assert.Equal("first", found.Error);
    }

    [Fact]
    public void FindFailureOfNoFailureIsASuccess()
    {
        Result found = Result.FindFailure(Result.Success(), Result.Success());

        Assert.True(found.Ok);
    }

    [Fact]
    public void AResultWithAValueKeepsItsErrorAsAPlainResult()
    {
        Result<int> read = Result.Failure("no number");

        Result plain = read;

        Assert.Equal((false, "no number"), (plain.Ok, plain.Error));
    }

    [Fact]
    public void AResultWithAValueIsASuccessAsAPlainResult()
    {
        Result<int> read = Result.Success(3);

        Result plain = read;

        Assert.True(plain.Ok);
    }
}
