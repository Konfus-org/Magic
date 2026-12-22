using System.Numerics;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Input;
using Magic.Media;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Moves its camera with the keyboard and turns it with the mouse. At the first input, it takes the
/// <see cref="Spin"/> off its entity.
/// </summary>
/// <remarks>
/// W, A, S and D move the camera, and Left Shift moves it faster. Mouse motion with the right button down turns it.
/// </remarks>
public sealed class CameraController : IBehavior
{
    private Entity _owner;
    private World? _world;
    private IInput? _input;

    /// <summary>
    /// How fast the camera moves, in metres a second.
    /// </summary>
    public float MetresPerSec { get; set; } = 5;

    /// <summary>
    /// How many times faster the camera moves while Left Shift is down.
    /// </summary>
    public float FastFactor { get; set; } = 5;

    /// <summary>
    /// How far the camera turns for each pixel that the mouse moves.
    /// </summary>
    public float DegreesPerPixel { get; set; } = 0.15f;

    /// <summary>
    /// The <see cref="Scripts.Spin"/> that the first input takes off the entity.
    /// </summary>
    [JsonInclude]
    private AssetHandle<Script> Spin { get; set; }

    public void Start(Entity owner, World world, Services services)
    {
        _owner = owner;
        _world = world;
        _input = services.Find<IInput>();
        Spin = services.Get<Assets>().Find<Script>("Samples/Code/Scripts/Spin.cs");
    }

    public void Update(in Frame frame)
    {
        // Start gives the world before the first update.
        if (_world is null)
            return;

        // A run with no input gem has nothing to steer the camera with.
        if (_input is null)
            return;

        // Right, up and forward, in the space of the camera.
        Vector3 move = new(GetAxis(_input, Control.KeyD, Control.KeyA), 0, GetAxis(_input, Control.KeyW, Control.KeyS));
        Vector2 look = _input[Control.MouseRight].IsDown
            ? new Vector2(_input[Control.MouseMotionX].Value, _input[Control.MouseMotionY].Value)
            : Vector2.Zero;
        if (move == Vector3.Zero && look == Vector2.Zero)
            return;

        if (_world.Get<ScriptContainer>(_owner).Has(Spin))
            _world.Mutate<ScriptContainer>(_owner).Remove(Spin);

        // Yaw turns about the world's up, and pitch about the camera's own right, so the camera never rolls.
        ref Transform transform = ref _world.Mutate<Transform>(_owner);
        float radiansPerPixel = DegreesPerPixel * MathF.PI / 180;
        Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, look.X * radiansPerPixel);
        Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, look.Y * radiansPerPixel);
        transform.Rotation = Quaternion.Normalize(
            Quaternion.Concatenate(Quaternion.Concatenate(pitch, transform.Rotation), yaw)
        );

        float speed = MetresPerSec * (_input[Control.KeyLeftShift].IsDown ? FastFactor : 1);
        transform.Position += Vector3.Transform(move, transform.Rotation) * speed * (float)frame.AppDeltaSec;
    }

    private static float GetAxis(IInput input, Control positive, Control negative) =>
        (input[positive].IsDown ? 1 : 0) - (input[negative].IsDown ? 1 : 0);
}
