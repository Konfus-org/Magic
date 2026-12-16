# ScreenSpaceReflections

The ScreenSpaceReflections gem adds Bevy's screen-space reflections to each view's lit picture. It is a port of
`crates/bevy_pbr/src/ssr.wesl` and `ssr/raymarch.wesl`, Bevy v0.20.1 (MIT or Apache-2.0). The notices name each file.

## How it plugs in

`Renderer` has two steps. Each runs one time for each view.

- `IRender<GBuffer, SsrRays>` takes the `GBuffer`. In `DeferredStage.Lighting`,
  before the light pass, `MarchReflectionRays` marches each pixel's ray and keeps where it hits in the `SsrRays`
  record. It also writes the renderer's image `SurfaceImages.EnvironmentVisibility`: it scales the specular channel
  by what the rays miss, Bevy's `1 - (1 - miss) * fade`, and writes 1 in the layers of the transparency.
- `IRenderFrom<SsrInputs>` takes the `GBuffer` and the `SsrRays`. In `DeferredStage.Reflections`, after the opaque
  surfaces and the sky and before the surfaces that light goes through, `AddReflections` copies the lit picture
  (`GBuffer.Final`) and adds the light at each hit to it.

The prepass writes the fields of Bevy's deferred gbuffer that the pass reads, in two RGBA8 targets: the base colour in
sRGB and the perceptual roughness, then the reflectance, the metallic and the occlusion.

## The pass

Each pixel whose perceptual roughness lies between `MinPerceptualRoughness` and `MaxPerceptualRoughness`:

1. Draws a direction from its GGX BRDF with PCG noise, and marches it through the prepass depth: `LinearSteps`
   steps, `BisectionSteps` steps of bisection and the secant method, over surfaces `Thickness` metres thick.
2. Where the ray hits, takes the lit picture there, times the BRDF's weight, faded at the ends of the roughness range.
3. Where it misses, keeps the light that the renderer gives without it. That is the `ReflectionLight` of a
   reflections gem when one gives it, or else the sky's specular light. The light pass adds it for every surface,
   and a ray that hits takes its part away.

The other pixels, and the layers of the transparency, keep that light whole.

## Limits

- It reflects only what is on the screen.
- There are no local reflection probes: a miss falls back to the light of a reflections gem when one gives it, else
  to the sky.
- Bevy's defaults leave out surfaces under a perceptual roughness of 0.08, such as still water and polished steel.

## Settings

The gem has no settings. `Renderer` keeps Bevy's defaults as constants: `MinPerceptualRoughness` 0.08,
`MinPerceptualRoughnessFullyActive` 0.12, `Thickness` 0.25 m, `LinearSteps` 10 and `BisectionSteps` 5. The shader
keeps Bevy's other defaults: a march with an exponent of 1, and the secant method. The reflections do not fade at the
edges of the screen.

While a reflections gem gives a `ReflectionLight`, the reflections fade from a perceptual roughness of 0.25 and end at
0.3. Otherwise they keep Bevy's range, which ends at 0.6.
