using Magic.Graphics.Api;
using Magic.Graphics.Shaders;

namespace Magic.GpuCulling;

/// <summary>
/// Cheap stand-ins that draw a mesh far away, which a gem makes once a frame: the size of each
/// mesh's stand-in for the culling, and the shaders that draw the quads of the culling gem's proxy draws.
/// </summary>
/// <remarks>
/// A pass that draws proxies puts the draw constants' heap id at its header's x and <see cref="Table"/>'s at its
/// y. The pixel entries take no material: the gem's table gives the surface.
/// </remarks>
/// <param name="Texels">A float for each mesh, by its index: the texels across a view of its proxy, or 0 for a mesh
/// with none. The culling draws an instance as its proxy when it covers fewer pixels than that, times the
/// magnification that the culling allows the view.</param>
/// <param name="Table">The gem's own row of each mesh, which only its shaders read. A pass that draws proxies reads
/// it.</param>
/// <param name="Vertex">The vertex entry of the quads.</param>
/// <param name="DepthPixel">The pixel entry of a shadow map, which cuts out the proxy's shape.</param>
public readonly record struct MeshProxies(
    GpuBuffer Texels,
    GpuBuffer Table,
    ShaderEntry Vertex,
    ShaderEntry DepthPixel
);
