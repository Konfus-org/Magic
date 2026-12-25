using Magic.Ecs.Components;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// The material params that one slot of a renderer sets, by name.
/// </summary>
public sealed class MaterialOverridesTests
{
    [Fact]
    public void AParamThatWasSetIsRead()
    {
        MaterialOverrides overrides = default;

        overrides["tint"] = new MaterialParam { X = 3 };

        Assert.Equal(3, overrides["tint"].X);
    }

    [Fact]
    public void ANameThatIsSetAgainKeepsOneParam()
    {
        MaterialOverrides overrides = default;
        overrides["tint"] = new MaterialParam { X = 3 };

        overrides["tint"] = new MaterialParam { X = 4 };

        Assert.Equal(4, Assert.Single(overrides.Params).Value.X);
    }

    [Fact]
    public void TryGetIsFalseForANameThatWasNotSet()
    {
        MaterialOverrides overrides = default;

        bool found = overrides.TryGet("tint", out _);

        Assert.False(found);
    }

    [Fact]
    public void TheIndexerThrowsForANameThatWasNotSet()
    {
        MaterialOverrides overrides = default;

        Assert.Throws<KeyNotFoundException>(() => overrides["tint"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a_name_of_17_char")]
    [InlineData("tïnt")]
    public void ANameThatDoesNotFitIsRefused(string name)
    {
        MaterialOverrides overrides = default;

        Assert.Throws<ArgumentException>(() => overrides[name] = new MaterialParam());
    }

    [Fact]
    public void AParamPastTheCapacityIsRefused()
    {
        MaterialOverrides overrides = default;
        for (int i = 0; i < MaterialOverrides.Capacity; i++)
        {
            overrides[$"param{i}"] = new MaterialParam();
        }

        Assert.Throws<InvalidOperationException>(() => overrides["more"] = new MaterialParam());
    }

    [Fact]
    public void OverridesWithTheSameParamsAreEqual()
    {
        MaterialOverrides first = default;
        first["tint"] = new MaterialParam { X = 3 };
        MaterialOverrides second = default;
        second["tint"] = new MaterialParam { X = 3 };

        Assert.Equal(first, second);
    }

    [Fact]
    public void OverridesWithAnotherValueAreNotEqual()
    {
        MaterialOverrides first = default;
        first["tint"] = new MaterialParam { X = 3 };
        MaterialOverrides second = default;
        second["tint"] = new MaterialParam { X = 4 };

        Assert.NotEqual(first, second);
    }
}
