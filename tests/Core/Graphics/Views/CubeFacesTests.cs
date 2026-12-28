using System.Numerics;
using Magic.Graphics.Views;
using Xunit;

namespace Magic.Tests.Graphics.Views;

/// <summary>
/// The views out of the faces of a cube, in the order of the GPU: +X, -X, +Y, -Y, +Z and -Z.
/// </summary>
public sealed class CubeFacesTests
{
    [Theory]
    [InlineData(0, 1, 0, 0)]
    [InlineData(1, -1, 0, 0)]
    [InlineData(2, 0, 1, 0)]
    [InlineData(3, 0, -1, 0)]
    [InlineData(4, 0, 0, 1)]
    [InlineData(5, 0, 0, -1)]
    public void AViewLooksOutOfItsFace(int face, float x, float y, float z)
    {
        Matrix4x4 rotation = CubeFaces.GetRotation(face);

        Assert.Equal(new Vector3(x, y, z), Vector3.TransformNormal(Vector3.UnitZ, rotation));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AViewIsNotMirrored(int face)
    {
        Matrix4x4 rotation = CubeFaces.GetRotation(face);

        Assert.Equal(1, rotation.GetDeterminant());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AViewIsNotStretched(int face)
    {
        Matrix4x4 rotation = CubeFaces.GetRotation(face);

        Assert.Equal(Matrix4x4.Identity, rotation * Matrix4x4.Transpose(rotation));
    }
}
