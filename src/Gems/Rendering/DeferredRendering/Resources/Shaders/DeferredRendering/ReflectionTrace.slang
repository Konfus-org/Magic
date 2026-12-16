// The path of a reflection through the distances of the light of the reflections (ReflectionLight.cs): where the light
// holds what the path reaches, and whether the light's centre can see it.
//
// The method is that of McGuire et al. 2017, "Real-Time Global Illumination using Precomputed Light Field Probes", for
// one probe: a ray goes through the distances of the probe, and what it reaches is a hit, a miss or unknown. The code is
// not a port of the paper's code (THIRD-PARTY-NOTICES.md).
module "DeferredRendering/ReflectionTrace";
import Core.Heap;
import Core.Math;
import Core.Noise;
import DeferredRendering.EnvironmentLight;

// The distance of a texel that shows the sky (ReflectionLight.cs).
static const float SKY_DISTANCE = 65504.0;

// The distance of the far end of a path, which is past everything but the sky.
static const float END_DISTANCE = 1.0e9;

// The paths of a pixel in a frame: of a solid surface, and of each transparent layer, which is mostly clear glass with a
// cone as narrow as a texel of the distances. More paths leave less grain at the edges of what the surface reflects, and
// each costs the same time.
public static const uint SOLID_PATHS = 3u;
public static const uint LAYER_PATHS = 1u;

// The steps of the longest path, which turns by half a circle as the centre sees it. A step is then about 16 texels of
// the distances. The steps of each path start at another place, so the paths together meet what is thinner than a step.
static const uint MAX_STEPS = 16u;

// The halvings of a step that find where the path passes a surface, to about half a texel.
static const uint REFINE_STEPS = 5u;

// The thickness in metres that a surface has at least: a path that is this near behind a surface touches it.
static const float THICKNESS = 0.1;

// The length in metres of the hidden parts of a path from which the light starts to be unsure, and from which it knows
// nothing: what the centre does not see can stop the path. A path behind a pole or the leg of a table stays sure.
static const float UNSURE_LENGTH = 0.25;
static const float UNKNOWN_LENGTH = 1.0;

// How far in radians a path turns behind an edge, for what is behind the edge to be as what is beside it: alike up to
// the first, and unknown from the second.
static const float ALIKE_ANGLE = 0.2;
static const float UNLIKE_ANGLE = 0.8;

// The roughness that reads the light over that of the surface. The paths already spread over the cone of the surface,
// which makes the light of a surface that is read at its own roughness 6 to 8 % too wide: this takes that out, to
// within 2 % for each roughness that reads the light.
public static const float FILTER_ROUGHNESS_SCALE = 0.95;

// Where the light of the reflections holds a reflection.
public struct ReflectionSource
{
    // The direction from the centre to what the reflection shows.
    public float3 direction;
    // The distance from the surface to what it reflects over the distance from the centre to it, at most 1.
    public float distance_ratio;
    // The part of the reflection that comes from here, from 0 to 1.
    public float weight;
}

// What the light of the reflections knows of a reflection. The weights of the two are at most 1 together. What they
// leave is unknown.
public struct ReflectionPath
{
    // What the path meets.
    public ReflectionSource met;
    // For a path that goes out of the centre's sight, the surface beside the edge that hides it: what is behind a thing
    // is most likely as what is beside it.
    public ReflectionSource beside;
}

// A straight path from a point, as the centre sees it: it turns from the point's direction to the path's own direction.
struct Arc
{
    // The direction from the centre to the start, and the direction across it towards which the path turns.
    float3 start;
    float3 across;
    // The distance from the centre to the start.
    float start_distance;
    // The angle of the whole turn, with its sine and cosine.
    float angle;
    float sine;
    float cosine;
}

// A point of an arc.
struct ArcPoint
{
    float3 direction;
    // The distance from the centre, and from the start.
    float distance;
    float travelled;
    // How far the point is behind what the centre sees in its direction. Not over 0: the centre sees the point.
    float depth;
}

static const uint IN_SIGHT = 0u;
// At the start only: nearer behind a surface than its thickness, as on the surface that reflects.
static const uint TOUCHING = 1u;
static const uint HIDDEN = 2u;

float LoadDistance(TextureRef distances, uint face_size, float3 direction)
{
    CubeUV cube_uv = dir_to_cube_uv(direction);
    uint2 texel = min(uint2(cube_uv.uv * float(face_size)), uint2(face_size - 1u));
    return distances.Load(uint2(cube_uv.face * face_size + texel.x, texel.y), 0u).r;
}

ReflectionSource CreateSource(ArcPoint point)
{
    ReflectionSource source;
    source.direction = point.direction;
    source.distance_ratio = min(point.travelled / point.distance, 1.0);
    source.weight = 0.0;
    return source;
}

// The point of the arc at an angle from its start, by the law of sines in the triangle of the centre, the start and the
// point.
ArcPoint GetPoint(Arc arc, TextureRef distances, uint face_size, float angle)
{
    ArcPoint point;
    float sine = sin(angle);
    float cosine = cos(angle);
    point.direction = arc.start * cosine + arc.across * sine;
    // The sine of the angle that is left.
    float remaining = arc.sine * cosine - arc.cosine * sine;
    bool is_end = angle >= arc.angle || remaining <= 1.0e-6;
    point.distance = is_end ? END_DISTANCE : arc.start_distance * arc.sine / remaining;
    point.travelled = is_end ? END_DISTANCE : arc.start_distance * sine / remaining;
    float seen = LoadDistance(distances, face_size, point.direction);
    point.depth = seen >= SKY_DISTANCE ? -SKY_DISTANCE : point.distance - seen;
    return point;
}

// Whether a point just behind a surface is on it, and not behind its edge. The thickness grows with the step of the
// distance between two texels, which is long on a surface that the centre sees at a flat angle.
bool IsOnSurface(Arc arc, ArcPoint point, TextureRef distances, uint face_size, float angle)
{
    float seen = point.distance - point.depth;
    float next_angle = angle + HalfPi / float(face_size);
    float next = LoadDistance(distances, face_size, arc.start * cos(next_angle) + arc.across * sin(next_angle));
    return point.depth <= THICKNESS + 2.0 * min(abs(next - seen), 0.05 * seen);
}

// A point of the unit disk for each path of a pixel. Each pixel's points cover the disk evenly, in a frame and over the
// frames: they follow the R2 sequence (Martin Roberts 2018, "The Unreasonable Effectiveness of Quasirandom
// Sequences"), from a start of the pixel's own.
float2 GetDiskNoise(float2 pixel, uint index)
{
    float2 start = float2(GetInterleavedGradientNoise(pixel, 0u), GetInterleavedGradientNoise(pixel.yx + 17.0, 0u));
    float2 value = frac(start + float(index % 4096u) * float2(0.7548776662, 0.5698402910));
    return float2(cos(TwoPi * value.x), sin(TwoPi * value.x)) * sqrt(value.y);
}

// Follows the reflection of the surface at `position` along `direction`, through the distances from `centre`. The path
// ends where it meets a surface that the centre sees, or in the sky. Where it goes behind what the centre sees, what it
// meets is less sure with each metre. Where it comes back through the surface that hid it, the surface stopped it.
// Each `index` is another path of the surface's cone, `roughness` wide, from another place in the footprint of a texel:
// the mean of the paths, and the temporal anti-aliasing, then blend the edges of what they meet.
public ReflectionPath TraceReflection(
    TextureRef distances,
    float3 centre,
    float3 position,
    float3 normal,
    float3 direction,
    float roughness,
    float2 pixel,
    uint index)
{
    uint face_size = distances.GetSize(0u).y;
    float texel_angle = HalfPi / float(face_size);
    float2 noise = GetDiskNoise(pixel, index);
    float3 aside = normalize(cross(direction, abs(direction.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
    float3 spread = aside * noise.x + cross(direction, aside) * noise.y;
    direction = normalize(direction + spread * max(roughness, texel_angle));

    // The start is a texel and a half off the surface, as the distances hold the surface in steps of a texel.
    float3 start = position - centre;
    start += (normal * 1.5 + spread * 0.5) * (texel_angle * length(start));

    Arc arc;
    arc.start_distance = max(length(start), 1.0e-4);
    arc.start = start / arc.start_distance;
    float turn = clamp(dot(arc.start, direction), -1.0, 1.0);
    arc.angle = acos(turn);
    arc.sine = sin(arc.angle);
    arc.cosine = turn;
    float3 across = direction - arc.start * turn;
    if (dot(across, across) < 1.0e-8)
        across = cross(arc.start, abs(arc.start.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0));
    arc.across = normalize(across);

    ArcPoint first = GetPoint(arc, distances, face_size, 0.0);
    ReflectionPath path;
    path.met = CreateSource(first);
    path.beside = path.met;
    // The likeness of what is beside the last edge to what is behind it.
    float likeness = 0.0;
    uint state = first.depth <= 0.0 ? IN_SIGHT
        : IsOnSurface(arc, first, distances, face_size, 0.0) ? TOUCHING
        : HIDDEN;
    float hidden_length = 0.0;
    float hidden_from = 0.0;
    float previous_angle = 0.0;
    uint steps = clamp(uint(ceil(arc.angle / Pi * float(MAX_STEPS))), 1u, MAX_STEPS);
    // The place of the steps, by the golden ratio.
    float phase = frac(GetInterleavedGradientNoise(pixel + 43.0, 0u) + float(index % 4096u) * 0.6180339887);
    for (uint i = 1u; i <= steps; i++)
    {
        float angle = i == steps ? arc.angle : arc.angle * (float(i) - phase) / float(steps);
        ArcPoint point = GetPoint(arc, distances, face_size, angle);
        bool is_behind = point.depth > 0.0;
        if (state == TOUCHING)
        {
            if (!is_behind)
            {
                state = IN_SIGHT;
            }
            else if (!IsOnSurface(arc, point, distances, face_size, angle))
            {
                // A path away from the centre goes behind the surface that reflects. A path towards the centre has that
                // surface behind it, so what it goes into is another surface, which it meets where it starts.
                if (turn < 0.0)
                {
                    path.met = CreateSource(GetPoint(arc, distances, face_size, previous_angle));
                    break;
                }

                state = HIDDEN;
            }
        }
        else if (is_behind != (state == HIDDEN))
        {
            // The path passes a surface or its edge in this step: find the last point behind it or the first.
            float seen_angle = is_behind ? previous_angle : angle;
            float behind_angle = is_behind ? angle : previous_angle;
            for (uint j = 0u; j < REFINE_STEPS; j++)
            {
                float middle = 0.5 * (seen_angle + behind_angle);
                if (GetPoint(arc, distances, face_size, middle).depth > 0.0)
                    behind_angle = middle;
                else
                    seen_angle = middle;
            }

            ArcPoint behind = GetPoint(arc, distances, face_size, behind_angle);
            bool is_on_surface = IsOnSurface(arc, behind, distances, face_size, behind_angle);
            if (is_behind && is_on_surface)
            {
                path.met = CreateSource(behind);
                break;
            }

            if (is_behind)
            {
                // A texel away from the edge, so that the light of what hides the path does not mix in.
                ArcPoint beside = GetPoint(arc, distances, face_size, max(seen_angle - texel_angle, 0.0));
                path.beside = CreateSource(beside);
                likeness = 1.0 - smoothstep(ALIKE_ANGLE, UNLIKE_ANGLE, arc.angle - seen_angle);
                hidden_from = behind.travelled;
            }
            else
            {
                hidden_length = is_on_surface ? UNKNOWN_LENGTH : hidden_length + behind.travelled - hidden_from;
            }

            state = is_behind ? HIDDEN : IN_SIGHT;
        }

        if (hidden_length + (state == HIDDEN ? point.travelled - hidden_from : 0.0) >= UNKNOWN_LENGTH)
        {
            hidden_length = UNKNOWN_LENGTH;
            break;
        }

        if (i == steps)
            path.met = CreateSource(point);

        previous_angle = angle;
    }

    path.met.weight = 1.0 - smoothstep(UNSURE_LENGTH, UNKNOWN_LENGTH, hidden_length);
    path.beside.weight = (1.0 - path.met.weight) * likeness;
    return path;
}
