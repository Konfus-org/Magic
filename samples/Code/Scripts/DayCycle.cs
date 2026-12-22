using System.Numerics;
using System.Text.Json.Serialization;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Projects;
using Magic.Scripting;
using Magic.Worlds;

namespace Magic.Samples.Code.Scripts;

/// <summary>
/// Turns the directional light of its entity through a day: the sun rises at 6, is highest at noon, sets at 18 and is
/// below the horizon at night.
/// </summary>
/// <remarks>
/// The rotation of the prefab faces west, where the sun sets, and the sun rises opposite it. At noon the sun stands
/// toward the south, the left of that facing, as high as <see cref="Latitude"/> lets it. Its colour and its
/// intensity stay as they are, and the sky follows its direction. A prefab sets the hour it starts at and how fast the
/// day goes beside the handle of the script. While <see cref="Day.Hour"/> is set, the sun stays at that hour and the
/// moon 12 hours from it.
/// </remarks>
public sealed class DayCycle : IBehavior
{
    /// <summary>
    /// What the sun turns in an hour: one turn in a day of 24 hours.
    /// </summary>
    private const float RadiansPerHour = MathF.Tau / 24;

    private Entity _owner;
    private World? _world;
    private Day? _day;

    /// <summary>
    /// The time of day in hours, from 0 to 24: the sun is highest at 12, noon, and lowest at 0, midnight.
    /// </summary>
    public float Hour { get; set; } = 12;

    /// <summary>
    /// How many hours of the day pass in a minute of real time. 0 holds the sun where it is.
    /// </summary>
    public float HoursPerMinute { get; set; } = 1;

    /// <summary>
    /// How far north of the equator the place is, in degrees. The sun stands 90 minus this above the horizon at
    /// noon: 0 puts it straight overhead, and a negative value puts it toward the north.
    /// </summary>
    public float Latitude { get; set; } = 35;

    /// <summary>
    /// The rotation that the entity has at noon, which the rotation of the prefab gives.
    /// </summary>
    [JsonInclude]
    private Quaternion Noon { get; set; }

    /// <summary>
    /// The line that the sun turns about at the equator: the one through north and south, level with the ground.
    /// </summary>
    [JsonInclude]
    private Vector3 Axis { get; set; }

    /// <summary>
    /// The line through east and west, level with the ground, that <see cref="Latitude"/> tilts the path of the
    /// sun about.
    /// </summary>
    [JsonInclude]
    private Vector3 West { get; set; }

    public void Start(Entity owner, World world, Services services)
    {
        _owner = owner;
        _world = world;
        _day = services.Get<Day>();

        // A copy from a save has the path of the sun already: the entity has turned away from the prefab's rotation.
        if (Axis != Vector3.Zero)
            return;

        Quaternion rotation = world.Get<Transform>(owner).Rotation;

        // The light shines along the +Z of its entity, so the ground under that is the way the sun goes, and the
        // line across it is the one it turns about.
        Vector3 travel = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, rotation));
        Vector3 ground = travel with { Y = 0 };
        Axis = ground.Length() > 0 ? Vector3.Normalize(Vector3.Cross(Vector3.UnitY, ground)) : Vector3.UnitX;
        West = Vector3.Cross(Axis, Vector3.UnitY);

        // At the equator the sun is straight overhead at noon, so the rotation at noon there is the one of the prefab
        // turned until its light goes straight down.
        Noon = Turn(rotation, MathF.Acos(Math.Clamp(-travel.Y, -1, 1)));
    }

    public void Update(in Frame frame)
    {
        // Start gives the world before the first update.
        if (_world is null)
            return;

        // The moon goes the path of the sun 12 hours from it, so the hour that the console holds is the sun's.
        bool isMoon = _world.Get<DirectionalLight>(_owner).Mode == DirectionalLightMode.Moon;
        float gone = _day?.Hour is { } held
            ? held + (isMoon ? 12 : 0)
            : Hour + (HoursPerMinute * (float)frame.SimDeltaSec / 60);
        Hour = ((gone % 24) + 24) % 24;

        // A paused world, or a day that stands still, leaves the entity unchanged, so its renderer uploads nothing.
        // The path at the equator, tilted about the line through east and west: the sun still rises and sets there, and
        // stands lower toward the south at noon.
        Quaternion tilt = Quaternion.CreateFromAxisAngle(West, float.DegreesToRadians(Latitude));
        Quaternion atHour = Turn(Noon, (Hour - 12) * RadiansPerHour);
        Quaternion turned = Quaternion.Normalize(Quaternion.Concatenate(atHour, tilt));
        if (turned != _world.Get<Transform>(_owner).Rotation)
            _world.Mutate<Transform>(_owner).Rotation = turned;
    }

    /// <summary>
    /// <paramref name="rotation"/> turned <paramref name="radians"/> about <see cref="Axis"/> in the world.
    /// </summary>
    private Quaternion Turn(Quaternion rotation, float radians) =>
        Quaternion.Normalize(Quaternion.Concatenate(rotation, Quaternion.CreateFromAxisAngle(Axis, radians)));
}
