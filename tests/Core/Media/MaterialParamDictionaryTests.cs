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
}
