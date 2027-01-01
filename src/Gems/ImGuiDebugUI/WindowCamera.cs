using System.Drawing;
using System.Numerics;
using Magic.Ecs;
using Magic.Resources.Components;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// A camera that draws into the window: where it stands, and the section of the window that it draws into.
/// </summary>
internal readonly record struct WindowCamera(Transform Eye, Camera Camera, Rectangle Section)
{
    // Metres from the camera beyond which text in the world is not shown.
    private const float TextDistance = 50;

    /// <summary>
    /// Fills <paramref name="cameras"/> with the cameras that draw into the window, whose size is
    /// <paramref name="window"/>: the full window first, so a section of the window draws over it, as the renderer draws
    /// them.
    /// </summary>
    internal static void FindAll(IEcs ecs, Size window, List<WindowCamera> cameras)
    {
        cameras.Clear();
        int fullCount = 0;
        foreach (EcsChunk<Transform, Camera> chunk in ecs.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Camera camera = chunk.Second[i];
                if (!camera.Target.IsWindow)
                    continue;

                bool isFull = camera.Target.Section == ScreenSection.Full;
                cameras.Insert(
                    isFull ? fullCount++ : cameras.Count,
                    new WindowCamera(chunk.First[i], camera, camera.Target.GetWindowSection(window))
                );
            }
        }
    }

    /// <summary>
    /// The pixel of the window where the camera <paramref name="view"/> of <paramref name="cameras"/> shows text at
    /// <paramref name="position"/> in the world, or null where it shows none.
    /// </summary>
    /// <remarks>
    /// The view is framed as the renderer frames it: the field of view is vertical, and the width follows the shape of
    /// the section. A camera that draws later covers what is under its section.
    /// </remarks>
    internal static Vector2? Place(ReadOnlySpan<WindowCamera> cameras, int view, Vector3 position)
    {
        (Transform eye, Camera camera, Rectangle section) = cameras[view];

        // Within reach and in front of the camera, which looks along its +Z with +Y up.
        Vector3 relative = position - eye.Position;
        if (relative.LengthSquared() > TextDistance * TextDistance)
            return null;

        Vector3 local = Vector3.Transform(relative, Quaternion.Conjugate(eye.Rotation));
        if (local.Z <= camera.Near)
            return null;

        // Across and up the view at its depth, -1 to 1 from edge to edge, then pixels, which count down from the top.
        Vector2 size = new(section.Width, section.Height);
        float tanY = MathF.Tan(camera.FieldOfView * (MathF.PI / 360));
        Vector2 tangents = new(tanY * size.X / size.Y, tanY);
        Vector2 ndc = new Vector2(local.X, local.Y) / (local.Z * tangents);
        if (MathF.Abs(ndc.X) > 1 || MathF.Abs(ndc.Y) > 1)
            return null;

        Vector2 pixel =
            new Vector2(section.Left, section.Top) + (new Vector2((ndc.X * 0.5f) + 0.5f, 0.5f - (ndc.Y * 0.5f)) * size);
        foreach (WindowCamera later in cameras[(view + 1)..])
        {
            if (later.Section.Contains((int)pixel.X, (int)pixel.Y))
                return null;
        }

        return pixel;
    }
}
