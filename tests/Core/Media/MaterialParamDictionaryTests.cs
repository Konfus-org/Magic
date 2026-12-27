using System.Linq;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// The params of a material, in the order in which its file or its code sets them.
/// </summary>
public sealed class MaterialParamDictionaryTests
{
    [Fact]
    public void ThePairsAreInTheOrderInWhichTheyWereAdded()
    {
        MaterialParamDictionary added = new()
        {
            ["ormMap"] = 1,
            ["color"] = 2,
            ["emissive"] = 3,
            ["roughness"] = 4,
            ["normalMap"] = 5,
            ["clarity"] = 6,
            ["metalness"] = 7,
            ["colorMap"] = 8,
        };

        Assert.Equal(
            ["ormMap", "color", "emissive", "roughness", "normalMap", "clarity", "metalness", "colorMap"],
            added.Select(param => param.Key)
        );
    }

    [Fact]
    public void AParamThatIsSetAgainKeepsItsPlace()
    {
        MaterialParamDictionary changed = new()
        {
            ["roughness"] = 1,
            ["color"] = 2,
            ["emissive"] = 3,
            ["metalness"] = 4,
            ["clarity"] = 5,
            ["colorMap"] = 6,
        };

        changed["color"] = 7;

        Assert.Equal(
            ["roughness", "color", "emissive", "metalness", "clarity", "colorMap"],
            changed.Select(param => param.Key)
        );
    }

    [Fact]
    public void RemoveTakesTheParamOut()
    {
        MaterialParamDictionary held = new() { ["color"] = 1, ["roughness"] = 2 };

        held.Remove("color");

        Assert.Equal(["roughness"], held.Keys);
    }

    [Fact]
    public void ASecondAddOfANameThrows()
    {
        MaterialParamDictionary held = new() { ["color"] = 1 };

        void Add() => held.Add("color", 2);

        Assert.Throws<ArgumentException>(Add);
    }

    [Fact]
    public void AChangeRaisesTheVersion()
    {
        MaterialParamDictionary held = new() { ["color"] = 1 };
        long before = held.Version;

        held["color"] = 2;

        Assert.True(held.Version > before);
    }

    [Fact]
    public void AParamThatIsSetToTheSameValueKeepsTheVersion()
    {
        MaterialParamDictionary held = new() { ["color"] = 1 };
        long before = held.Version;

        held["color"] = 1;

        Assert.Equal(before, held.Version);
    }

    [Fact]
    public void ARemoveOfANameThatIsNotSetKeepsTheVersion()
    {
        MaterialParamDictionary held = new() { ["color"] = 1 };
        long before = held.Version;

        held.Remove("roughness");

        Assert.Equal(before, held.Version);
    }
}
