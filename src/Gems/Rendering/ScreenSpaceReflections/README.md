# ScreenSpaceReflections

The ScreenSpaceReflections gem adds Bevy's screen-space reflections to each view's lit picture. It is a port of
`crates/bevy_pbr/src/ssr.wesl` and `ssr/raymarch.wesl`, Bevy v0.20.1 (MIT or Apache-2.0). The notices name each file.

## How it plugs in

`Renderer` has two steps. Each runs one time for each view.

- `IRender<SsrViewInputs, ScreenSpaceReflections>` uploads the constants. The forward shading reads them through
  `ForwardRendering/ScreenSpaceReflections.slang`: a surface whose perceptual roughness the reflections cover leaves
  the sky's specular light to them, as Bevy's `use_ssr` does.
- `IRenderFrom<SsrInputs>` takes the view, its `LitPicture`, the constants, and the `SkyLight`, `SkyOcclusion` and
  `AmbientOcclusion` records. In `ForwardStages.Reflections`, after the opaque surfaces and the sky and before the
  surfaces that light goes through, it copies the lit picture and adds the reflections to it.

The prepass writes the fields of Bevy's deferred gbuffer that the pass reads, in two RGBA8 targets: the base colour in
sRGB and the perceptual roughness, then the reflectance, the metallic and the occlusion.

## The pass

Each pixel whose perceptual roughness lies between `MinPerceptualRoughness` and `MaxPerceptualRoughness`:

1. Draws a direction from its GGX BRDF with PCG noise, and marches it through the prepass depth: `LinearSteps`
   steps, `BisectionSteps` steps of bisection and the secant method, over surfaces `Thickness` metres thick.
2. Where the ray hits, takes the lit picture there, times the BRDF's weight, faded at the ends of the roughness range.
3. Where it misses, adds the sky's specular light, as Bevy does, also dimmed by the sky's occlusion and the bent-normal
   specular occlusion, so that the sky does not shine in a closed room.

The other pixels keep what the forward shading lit.

## Limits

- It reflects only what is on the screen.
- There are no local reflection probes: a miss falls back to the sky.
- Bevy's defaults leave out surfaces under a perceptual roughness of 0.08, such as still water and polished steel.

## Settings

The gem has no settings. `Renderer` keeps Bevy's defaults as constants: `MinPerceptualRoughness`
0.08, `MinPerceptualRoughnessFullyActive` 0.12, `MaxPerceptualRoughnessStartsToFade` 0.55, `MaxPerceptualRoughness`
0.6, `Thickness` 0.25 m, `LinearSteps` 10, `LinearMarchExponent` 1, `BisectionSteps` 5, and the
secant method. The reflections do not fade at the edges of the screen.
