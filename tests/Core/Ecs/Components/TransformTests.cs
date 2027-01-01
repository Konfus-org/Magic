using System.Numerics;
using Magic.Resources.Components;
using Xunit;

namespace Magic.Tests.Ecs.Components;

/// <summary>
/// A transform: its matrix, and where it is under a parent.
/// </summary>
public sealed class TransformTests
{
    private const float Tolerance = 1e-5f;

    [Fact]
    public void TheMatrixScalesThenRotatesThenMoves()
    {
        Transform transform = new()
        {
            Position = new Vector3(1, 0, 0),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
            Scale = new Vector3(2),
        };

        Vector3 moved = Vector3.Transform(new Vector3(1, 0, 0), transform.Matrix);

        Assert.Equal(
            new Vector3(1, 0, -2),
            moved,
            (expected, actual) => Vector3.Distance(expected, actual) < Tolerance
        );
    }

    [Fact]
    public void UnderMovesTheChildByThePositionOfTheParent()
    {
        Transform child = new() { Position = new Vector3(1, 0, 0) };
        Transform parent = new() { Position = new Vector3(0, 5, 0) };

        Transform world = child.Under(parent);

        Assert.Equal(new Vector3(1, 5, 0), world.Position);
    }

    [Fact]
    public void UnderScalesThePositionOfTheChildByTheParent()
    {
        Transform child = new() { Position = new Vector3(1, 0, 0) };
        Transform parent = new() { Scale = new Vector3(3) };

        Transform world = child.Under(parent);

        Assert.Equal(new Vector3(3, 0, 0), world.Position);
    }

    [Fact]
    public void UnderRotatesThePositionOfTheChildByTheParent()
    {
        Transform child = new() { Position = new Vector3(1, 0, 0) };
        Transform parent = new() { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) };

        Transform world = child.Under(parent);

        Assert.Equal(
            new Vector3(0, 0, -1),
            world.Position,
            (expected, actual) => Vector3.Distance(expected, actual) < Tolerance
        );
    }

    [Fact]
    public void UnderMultipliesTheScales()
    {
        Transform child = new() { Scale = new Vector3(2, 3, 4) };
        Transform parent = new() { Scale = new Vector3(5) };

        Transform world = child.Under(parent);

        Assert.Equal(new Vector3(10, 15, 20), world.Scale);
    }

    [Fact]
    public void UnderGivesTheMatrixOfTheChildThenTheParent()
    {
        Transform child = new()
        {
            Position = new Vector3(1, 2, 3),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f),
            Scale = new Vector3(2),
        };
        Transform parent = new()
        {
            Position = new Vector3(4, 5, 6),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f),
            Scale = new Vector3(3),
        };
        Vector3 point = new(1, 1, 1);

        Vector3 moved = Vector3.Transform(point, child.Under(parent).Matrix);

        Vector3 expected = Vector3.Transform(point, child.Matrix * parent.Matrix);
        Assert.Equal(expected, moved, (one, other) => Vector3.Distance(one, other) < 1e-4f);
    }
}
