using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.ShadowMaps;

/// <summary>
/// The shadows at the surfaces of a view: Bevy's contact shadows of the directional light, and the pass that writes
/// the shadows of the maps and the contact shadows into Core's <see cref="SurfaceImages.DirectionalVisibility"/>
/// and <see cref="SurfaceImages.LocalLightVisibility"/>. Render thread.
/// </summary>
internal sealed class SurfaceShadows(Assets assets, IGraphicsApi gpu)
{
    /// <summary>
    /// Bevy's contact shadows of the sun or the moon: the steps that a ray from each pixel takes through the depth
    /// towards the light, to find the shadows where two surfaces meet that the shadow map is too coarse to hold, such
    /// as a seam of a roof.
    /// </summary>
    private const uint ContactShadowSteps = 8;

    /// <summary>
    /// The metres that a contact shadow's ray reaches towards the light.
    /// </summary>
    private const float ContactShadowLength = 0.3f;

    /// <summary>
    /// The metres that each depth of the picture counts as thick for the contact shadows: a ray that passes further
    /// behind a surface than this passes it.
    /// </summary>
    private const float ContactShadowThickness = 0.1f;

    private readonly ShaderEntry _contactShadows = PassShaders.GetEntry(
        assets,
        "ShadowMaps/ContactShadows",
        "cs_contact_shadows"
    );

    private readonly ShaderEntry _surfaceShadows = PassShaders.GetEntry(
        assets,
        "ShadowMaps/SurfaceShadows",
        "cs_surface_shadows"
    );

    private readonly ShaderEntry _cascades = PassShaders.GetEntry(
        assets,
        "ShadowMaps/SurfaceShadows",
        "DrawCascadesPixel",
        ShaderStage.Pixel
    );

    private readonly Fullscreen _fullscreen = new(assets, gpu);

    /// <summary>
    /// The indices of the lights that cast a shadow, kept so that a frame makes no new list.
    /// </summary>
    private readonly List<uint> _shadowed = [];

    /// <summary>
    /// Records the passes of the shadows at the surfaces of the view of <paramref name="input"/>, with the maps when
    /// they are drawn, and the cascade view when <paramref name="isCascadeView"/>.
    /// </summary>
    public Result Draw(RenderGraph graph, in SurfaceShadowInputs input, bool isCascadeView)
    {
        RenderView view = input.GBuffer.View;
        GpuScene scene = input.Scene;
        if (gpu.GetState(_surfaceShadows) != GpuState.Ready)
            return Result.Success();

        Result<GpuTexture> contact = DrawContactShadows(graph, view, scene.Sun);
        if (!contact.Ok)
            return Result.Failure(contact.Error);

        int shadowedPoints = CollectShadowed(scene.LightList.Span);
        bool hasSun = scene.Sun is not null && (input.Maps is not null || !contact.Value.Equals(GpuTexture.None));
        bool hasLocal = input.Maps is not null && _shadowed.Count > 0;
        if (!hasSun && !hasLocal)
            return Result.Success();

        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription("Surface shadows constants", Marshal.SizeOf<SurfaceShadowConstants>()),
            view.Index
        );
        Result<GpuBuffer> shadowed = gpu.GetBuffer(
            new BufferDescription(
                "Shadowed lights",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_shadowed.Count, 1) * sizeof(uint))
            ),
            view.Index
        );
        Result found = Result.FindFailure(buffer, shadowed);
        if (!found.Ok)
            return Result.Failure(found.Error);

        ImageRef sunVisibility = hasSun ? graph.Write(SurfaceImages.DirectionalVisibility, view.Size) : ImageRef.None;
        ImageRef localShadowMask = hasLocal
            ? graph.Write(SurfaceImages.LocalLightVisibility, view.Size)
            : ImageRef.None;
        SurfaceShadowConstants constants = new()
        {
            View = view.Row.Id,
            Depth = view.Depth.Id,
            Normals = input.GBuffer.Normals.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
            Layers = input.Surfaces.LayersId,
            Shadows = input.Maps?.Constants.Id ?? 0,
            ContactShadows = contact.Value.Id,
            Lights = scene.Lights,
            ShadowedLights = shadowed.Value,
            ShadowedPoints = (uint)shadowedPoints,
            ShadowedCount = (uint)_shadowed.Count,
            Sun = scene.Sun is { } sun ? GpuDirectionalLight.From(sun) : default,
            DirectionalVisibility = sunVisibility,
            LocalLightVisibility = localShadowMask,
        };
        Span<uint> rows = graph.Upload<uint>(shadowed.Value, Math.Max(_shadowed.Count, 1));
        if (rows.IsEmpty || !graph.Upload(buffer.Value, [constants]))
            return Result.Failure("the upload ring has no room for the constants of the surfaces' shadows.");

        rows.Clear();
        CollectionsMarshal.AsSpan(_shadowed).CopyTo(rows);
        ReadOnlySpan<GpuResource> maps = input.Maps is { } drawn ? drawn.Reads.Span : [];
        graph
            .Compute(
                "Shadows of the surfaces",
                _surfaceShadows,
                new GpuConstants(buffer.Value.Id),
                RenderStage.Lighting
            )
            .Reads(buffer.Value, shadowed.Value, view.Row, view.Depth, input.GBuffer.Normals, scene.Lights)
            .Reads(contact.Value)
            .Reads(maps)
            .Reads(input.Surfaces.LayerReads)
            .Writes(sunVisibility)
            .Writes(localShadowMask)
            .DispatchOver(view.Size.Width, view.Size.Height);

        return isCascadeView && scene.Sun is not null
            ? DrawCascades(graph, view, buffer.Value, maps)
            : Result.Success();
    }

    /// <summary>
    /// Collects the indices of the scene's lights that cast a shadow into <see cref="_shadowed"/>, in the order of the
    /// scene's lights, points first, and returns how many of them are points.
    /// </summary>
    private int CollectShadowed(ReadOnlySpan<SceneLight> lights)
    {
        _shadowed.Clear();
        int points = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            if (!lights[i].CastsShadows)
                continue;

            _shadowed.Add((uint)i);
            if (!lights[i].IsSpot)
                points++;
        }

        return points;
    }

    /// <summary>
    /// Records Bevy's contact shadows of the view's directional light into a mask, between the prepass and the
    /// surfaces' shadows: from each second pixel a short ray marches the prepass depth towards the light. None when
    /// there is no directional light, or the shader is not built yet.
    /// </summary>
    private Result<GpuTexture> DrawContactShadows(RenderGraph graph, in RenderView view, SceneSun? sun)
    {
        if (sun is not { } light)
            return Result.Success(GpuTexture.None);

        GpuState state = gpu.GetState(_contactShadows);
        if (state == GpuState.Failed)
            return Result.Failure("the contact shadows' shader was not built.");

        if (state != GpuState.Ready)
            return Result.Success(GpuTexture.None);

        // The mask has half the view's size: the light and the depth of each second pixel.
        int width = (view.Size.Width + 1) / 2;
        int height = (view.Size.Height + 1) / 2;
        Result<GpuTexture> mask = gpu.GetTransientTexture(
            new TextureDescription("Contact shadows", width, height, GpuFormat.R16G16Sfloat),
            view.Index
        );
        Result<GpuBuffer> constants = gpu.GetBuffer(
            new BufferDescription("Contact shadow constants", Marshal.SizeOf<ContactShadowConstants>()),
            view.Index
        );
        Result<GpuSampler> linear = gpu.GetSampler(Samplers.LinearClamp);
        Result<GpuSampler> nearest = gpu.GetSampler(Samplers.NearestClamp);
        Result found = Result.FindFailure(mask, constants, linear, nearest);
        if (!found.Ok)
            return Result.Failure(found.Error);

        ContactShadowConstants row = new()
        {
            View = view.Row.Id,
            Depth = view.Depth.Id,
            DepthLinearSampler = linear.Value.Id,
            DepthNearestSampler = nearest.Value.Id,
            Mask = mask.Value.Id,
            DirectionToLight = light.DirectionToLight,
            LinearSteps = ContactShadowSteps,
            Thickness = ContactShadowThickness,
            Length = ContactShadowLength,
            FrameCount = view.FrameCount,
        };
        if (!graph.Upload(constants.Value, [row]))
            return Result.Failure("the upload ring has no room for the contact shadows' constants.");

        graph
            .Compute("Contact shadows", _contactShadows, new GpuConstants(constants.Value.Id), RenderStage.Lighting)
            .Reads(constants.Value, view.Row, view.Depth)
            .Writes(mask.Value)
            .DispatchOver(width, height);

        return Result.Success(mask.Value);
    }

    /// <summary>
    /// Records the <c>ShadowMaps.Cascades</c> debug view: the colour of the sun's cascade at each opaque surface, over
    /// the base colour that the shading draws for the view.
    /// </summary>
    private Result DrawCascades(
        RenderGraph graph,
        in RenderView view,
        GpuBuffer constants,
        ReadOnlySpan<GpuResource> maps
    )
    {
        if (!_fullscreen.Prepare(graph))
            return Result.Failure("the upload ring has no room for the indices of the cascade view's triangle.");

        GpuConstants header = new(constants.Id);
        graph
            .Draw(
                "Show cascades",
                _fullscreen.GetShaders(_cascades, BlendMode.Alpha),
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = view.Color }] },
                header,
                RenderStage.Resolve
            )
            .Reads(constants, view.Row, view.Depth)
            .Reads(maps)
            .DrawIndexed(_fullscreen.Indices, [Fullscreen.GetDraw(new Rectangle(Point.Empty, view.Size), header)]);

        return Result.Success();
    }
}
