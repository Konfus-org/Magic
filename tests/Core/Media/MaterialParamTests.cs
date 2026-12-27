using System.Numerics;
using Magic.Media;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// The param that a value becomes.
/// </summary>
public sealed class MaterialParamTests
{
    [Fact]
    public void AVectorSetsTheNumbersOfItsParts()
    {
        MaterialParam param = new Vector4(1, 2, 3, 4);

        Assert.Equal(
            new MaterialParam
            {
                X = 1,
                Y = 2,
                Z = 3,
                W = 4,
            },
            param
        );
    }

    [Fact]
    public void AColorSetsTheColorAndNotTheNumbers()
    {
        MaterialParam param = new Color(1, 2, 3, 4);

        Assert.Equal(
            new MaterialParam
            {
                R = 1,
                G = 2,
                B = 3,
                A = 4,
            },
            param
        );
    }
}
