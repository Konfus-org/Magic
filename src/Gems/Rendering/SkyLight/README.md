# SkyLight

The SkyLight gem gives the surfaces the light of the sky. It is a port of Bevy's `GeneratedEnvironmentMapLight`
(Bevy v0.20.1): it filters the sky cube into a diffuse map and a specular map, and the forward shading samples them
with Bevy's `environment_map_light`.

## What it does

The gem has one render step. It runs once a frame. It takes `SkyLightInputs(SkyCube, GpuScene)` and makes the
`SkyLight` record, which the forward renderer's draw step takes.

The filter runs only when the cube's version changes, or when the step did not run in the frame before. Between, the
maps keep their light. When it runs, its passes run in Bevy's order, all in the stage `ForwardStages.Lighting`:

```mermaid
flowchart LR
    Cube[SkyCube] --> Copy[Copy level 0]
    Copy --> First[Downsample: levels 1 to 6]
    First --> Second[Downsample: levels 7 and more]
    Second --> Radiance[GGX filter: each level of the specular map]
    Second --> Irradiance[Irradiance: the diffuse map]
```

| Pass | Port of | What it does |
| --- | --- | --- |
| Copy | `copy.wesl` | Copies the cube into level 0 of the environment, in the faces of a cube texture. |
| Downsample | `downsample.wesl` | Makes the environment's mip chain with FidelityFX's single-pass downsampler. |
| Specular filter | `generate_radiance_map` | Filters each level with the GGX distribution of its roughness: 0 at level 0, 1 at the last. The samples are 32, doubled for each quarter of the roughness. |
| Diffuse filter | `generate_irradiance_map` | Finds the irradiance of a 32 by 32 face with 1024 samples. |

The diffuse light is that map of irradiance, as Bevy makes it. Bevy v0.20.1 has no spherical harmonics for the
diffuse light, so the gem has none.

The intensity is 1, because the sky is in nits.

## The maps

Magic has no cube textures and no texture arrays. So each map is six faces side by side in a 2D texture, in the order
of a cube texture: +X, -X, +Y, -Y, +Z, -Z. A face's UVs are those of Bevy's `dir_to_cube_uv`.

- The environment has the cube's size and its full mip chain. A level halves each face, so the faces stay apart down
  to one texel.
- The diffuse map is one texture. Each face is 32 texels, with a border.
- The specular map has a texture for each mip level. Each face of level n is the cube's size divided by 2 to the n,
  with a border.

### No seams

A sample at a face's edge must blend with the next face, as a cube texture's seamless filtering does. Each face of a
filtered map has a border of one texel all round. The filter fills each border texel with the light of its own
direction, just past the face's edge. So the forward shading samples each map with one bilinear sample, and the faces
meet with no seam. For the specular map, it blends the two levels round the wanted level, as a cube texture's linear
mip filter does.

The filter reads the environment as Bevy reads its texture array, with a sampler that clamps: in each level, it
clamps the UV to the centres of the face's edge texels.

## The directions

Bevy's world is right-handed with -Z forward, and its cube textures are left-handed. So Bevy negates the z of a world
direction before it samples a cube. Magic's world is left-handed, with +X right, +Y up and +Z forward. These are the
axes of a cube texture: from the cube's centre, the +Z face has +X to the right and +Y up. So the gem samples the maps
with the world direction as it is. Magic's sky has no rotation, so Bevy's view rotation is left out.

The sky cube has the layout of Bevy's `cubemap_uv`, which flips some faces. The copy pass loads, for each texel of the
environment, the texel of the cube that holds its direction. The two layouts only flip faces and change their order,
so the copy is exact.

## Failures

The gem tells the frame and gives no sky light when:

- A shader of the gem is not built: `RenderFailure.Shader`.
- The sky cube's faces are not a power of two from 2 to 4096 texels: `RenderFailure.Pass`.
- A texture or a buffer is not made, or the upload ring has no room: `RenderFailure.Resource`.
