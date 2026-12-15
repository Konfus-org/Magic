# Faults that fail a picture

Each fault here fails a picture, also when it is small, rare or far away. The rules are in [SKILL.md](SKILL.md).

How to read the table:

- **Row or limit key:** the row of the visual tests that measures the fault, with its limit key in
  `tools/Scripts/VisualTests.json`. `(Full)` marks what only `-Tier Full` gives. "No row" means that no row measures
  the fault. Do the manual check that the cell names.
- **Look first at:** a debug view, a setting or a gem to start with
  ([Debug views and stage settings](VALUES.md#debug-views-and-stage-settings)). It is not a proof. Prove the cause
  with a run before you fix it.
- A view name, such as `cabin-room`, is a view of [VALUES.md](VALUES.md#views). `side.png`, `ratio.png`, `flip.png`
  and the crops are files of a run ([Reference views](../../DEBUGGING.md#reference-views)).

| Fault | Looks like | Row or limit key | Reject rule | Look first at |
| --- | --- | --- | --- | --- |
| Light leak | Pale light on a seam, a corner, a wall's foot or a window's reveal, where no light can reach | `leak at <point>` and `leak at the brightest pixel` of `leak-room` (`leakNits`). The `terms/indirect/` crops. The inside views at hour 22 | **Automatic fail.** One leak row over its limit fails. Light through a wall, a roof or a seam that the eye sees fails, also when each row passes | `SkyOcclusion.Visibility`, `ShadowMaps.SunVisibility`, `DeferredRendering.IndirectDiffuse` |
| Too dark or too bright | A room that is flat, grey, dim or glowing. A night that reads like dusk, or a blown-out day | `patch ratio 10th, relative` (`patchRelativeLow`), `patch ratio 90th, relative` (`patchRelativeHigh`), `contrast` | A row outside its limit fails. `patch ratio median` alone fails nothing | `DeferredRendering.LightingOnly`, `DeferredRendering.IndirectDiffuse`, the `indirect` rows |
| The wrong light for the hour | Daylight at night, a morning that looks like noon, a sun at the wrong height | No row. `set Day.Hour <hour>`, then `query Sky.Sun` | A sun height, colour or lux that does not fit the hour fails. Light more than 2 times off a real value fails: about 100,000 lux for the noon sun, 0.1 to 0.3 lux for a full moon | The directional lights of the domain, in `query domain` |
| Light or shadows that do not fit a room | No sun patch from a window, no darkening under furniture, even light with no fall-off from the openings | No row. `side.png` and `ratio.png` of the inside views | A sun patch that Cycles has and Magic does not, a patch of another shape or place, or a contact with no darkening, fails | `ShadowMaps.SunVisibility`, `AmbientOcclusion.Raw`, the stage settings |
| Wrong colour | A room too orange, a night too blue | `colour of <point>` (`pointColour`) | A row over its limit fails | `DeferredRendering.Albedo` and the `albedo colour off, median` row, then the light's colour in `query Sky.Sun` |
| Black shadows and black corners | Shadows with no detail, near pure black | No row. `tools/Reference/Probe.py` on Magic's HDR picture, at a point in an open shadow and at a sunlit point | An open shadow at noon under 10 % of the sunlit light fails. Do not hide it with a constant fill | `SkyOcclusion.Visibility`, `AmbientOcclusion.Raw`, `Rendering.IsAmbientFloorLit` |
| Light that changes with the camera | A surface that gets brighter as the camera turns, or light that drops when its source leaves the screen | `<point> at three angles` (`pointAcrossAngles`) | A row over its limit fails. Only the exposure can adapt | The stages that read the screen or follow the camera: `AmbientOcclusion.Raw`, `ScreenSpaceReflections.Raw`, `ShadowMaps.Cascades`, `SkyOcclusion.Visibility` |
| Soft or lit contact | A gap of light or a pale outline where an object meets the floor | No row. `side.png` at full size, close up and far | A lit gap or an outline at a contact fails. A number from a crop never proves that it is gone | `ShadowMaps.SunVisibility`, which shows the maps with the contact shadows |
| A far blocker that blurs a near edge | A sun patch with a round soft outline, where the window's frame must give a straight edge | No row. The sun patch in `side.png` of `cabin-room` at hours 8 and 16 | A patch edge from a near caster that is as soft as the shade of a far caster fails | `ShadowMaps.SunVisibility`, one time as it is and one time with a small sun (the scale of the sun's entity). Straight edges only with the small sun: the filter is the cause, not the maps |
| Texel steps on the edge of a sun patch | A comb of small, even teeth along a straight edge of a sun patch near the camera | No row. A screenshot of the edge at full size, with the normal sun and with a small sun (`set sun.transform.scale '{"x":0.01,"y":0.01,"z":0.01}'`). Then the same with `ShadowMaps.DirectionalShadowMapSize` at two times the value: teeth that get half as long are the texels of the map | Teeth that the eye sees at full size with the normal sun fail. Teeth that show only with the small sun do not fail | `ShadowMaps.SunVisibility`, and `ShadowMaps.Cascades` for the cascade that holds the edge |
| A bright rim at a silhouette | A bright line, one to three pixels wide, along the edge of a mesh | No row. `side.png` at full size | Any rim fails | `ScreenSpaceReflections.Raw`, `ShadowMaps.SunVisibility` |
| Shadow acne and peter-panning | Stripes on a lit surface, or a shadow that stands off its caster | No row. `side.png`, close up, with the sun at a grazing angle | Acne stripes, or a shadow off its caster, fail | `ShadowMaps.SunVisibility`, `ShadowMaps.Cascades` |
| Streaks and dashes in motion | Lit lines in a shadow, or dark dashes beside an edge, only while the camera moves | No row. (Full) The frames of each turn and of the strafe, at full size | Any streak or dash fails | `DeferredRendering.Motion`, the TemporalAntiAliasing gem |
| Shadow swim and flicker | A shadow edge that crawls or flickers under a still caster and a still light | `flicker` (`flickerPart`), `flicker map 99th` (`noiseFlickerHigh`), the `flicker/` crops. (Full) The frames of each turn | A row over its limit fails. A shadow edge that moves under a still caster and a still light fails | `ShadowMaps.Cascades`: the cascades fit the depth of each frame |
| A shadow cut off | A shadow that ends at a straight line on the ground | No row. `cabin-trees` and `cabin-outside` at full size | A shadow that ends where no geometry ends fails | `ShadowMaps.Cascades`, `ShadowMaps.MaximumDistance` |
| A missing shadow | A thin or small object with little or no shadow | No row. `ratio.png` of the inside views shows a missing shadow as a bright shape | An object with a shadow in Cycles and none in Magic fails | `ShadowMaps.MaxPointLightShadowMaps`, `ShadowMaps.MaxSpotLightShadowMaps`, `IsShadowless` of the light or the renderer, the limit of four lights below |
| Grain, blotches and fireflies | Grain on a flat wall, blobs that move, single white dots | `fireflies in a million` (`firefliesPerMillion`), `grain excess 99th` (`noiseGrainHigh`), the `grain/` crops | A row over its limit fails. Grain that the eye sees at full size fails. Do not cut noise with a filter that lowers the mean | `ScreenSpaceReflections.Raw`, `AmbientOcclusion.Raw` |
| Noise at the screen's edges | Grain in the strip that comes into view while the camera turns | (Full) `turn<speed> edge noise`, `strafe whole picture noise` (`edgeNoise`) | A row over its limit fails | The TemporalAntiAliasing gem: the count of the frames of its history |
| Smearing and ghosting | White smears that trail a bright window or a moving object | `mean FLIP` (`meanFlip`) and `flip.png`. (Full) The frames of each turn and of the strafe | A row over its limit fails. Any trail fails | `DeferredRendering.Motion`: a surface that writes no motion leaves a trail |
| Slow settle, or light that holds after a change | A picture that takes many frames to come right after a move, or daylight that stays after the hour jumps | (Full) `<move> settle frames` and `light change settle frames` (`settleFrames`) | A row over its limit fails | The TemporalAntiAliasing gem, then the filter of the Sky gem, which runs when the sky changes |
| Reflections that look off | A mottled rough surface, sky in a reflection indoors, a missing reflection | No row. `cabin-surfaces` and `cabin-surfaces-close` in `side.png` and `ratio.png` | A reflection of what the scene does not hold fails. A mottled rough surface fails | `ScreenSpaceReflections.Raw`, and the limits in the README of the gem |
| Banding, shimmer and aliasing far away | Bands in a gradient, shimmer on far detail | `banding` (`bandingPart`), `flicker` (`flickerPart`). Each view at full size, still and in motion | **Automatic fail.** Any band or shimmer that the eye sees fails, also when each row passes | The TemporalAntiAliasing gem, `GpuCulling.LodPixelError` |
| Impostors and far geometry | Foliage that goes flat, black or missing past a distance | No row. `cabin-trees` at full size, still and in motion, and its point `far foliage past the impostor switch` | A visible switch from a model to its impostor fails. Black speckles on foliage fail | The README of the Impostors gem, `GpuCulling.LodPixelError` |
| Faceted or wrong light on a mesh | Facets on a curve, a lit gradient on a flat face in shadow | No row. `side.png` | Shading that the model's normals cause fails. The fix is in the model, not in the shader | `DeferredRendering.Normal` |
| Resource warnings | Light where it cannot be, at random runs | `warnings and errors in the log` (`logWarnings`) | One warning or error fails the run, and its numbers prove nothing. Fix the warning first | `magic.log` in the folder of the view and hour |
| A validation error or sync hazard | Often nothing, or a fault that shows on one GPU or one driver only | No row in a run that measures. A run of its own with sync validation ([Verification loop](SKILL.md#verification-loop)) | One `VUID-` or `SYNC-HAZARD-` line fails the change. Never hide it with a suppressed message, a barrier that you write by hand or a wait | The reads and writes that the pass declares |
| Floating or sunk objects | A trunk in the air, or a model that sinks into the ground | No row. A picture at ground level at a tree's base, from `cabin-trees` | A trunk that floats fails. A sink deeper than the ground's rise across the trunk fails | The place of the entity in `query domain` |

## Checks before you trust a number

- Compare two pictures only at the same pose, hour and window size. The visual tests hold these. A screenshot of
  your own does not.
- A screenshot holds the exposure. After a change of the hour, wait for the exposure to settle, or read the light
  with `screenshot --hdr`.
- A run that loads a saved world can come up at another hour. Check the hour in the picture.
- The fire and the lantern each hold a `Flicker` script, which moves their intensity each frame. Before a still
  picture of your own, take the script off and set each intensity, as the tests do.
- A ratio against a reference of zero means nothing. The sealed room is black in Cycles, so only its leak rows judge
  it.
- A difference that the Cycles scene leaves out is the tool's gap, not a fault of the renderer. Read the gaps in
  [Reference views](../../DEBUGGING.md#reference-views) first.
- A limit that is smaller than the noise of a still frame never passes. Tell the user. Do not change the limit in a
  fix.
- The rules for a run, a control and its spread are in [The visual tests](SKILL.md#the-visual-tests).

## Known open limits

An open limit is a known cause, not a pass: a fault that it makes still fails the picture. The limits of each gem
are in the `Limits` section of its README, in `src/Gems/Rendering/<Gem>/README.md`.

- No gem makes bounce light (SkyOcclusion). A closed room gets no light of the sky through its windows. The light
  that a surface gives off lights no other surface.
- A surface in the range of more than four lights with shadow maps takes no shadow of the fifth and later ones
  (ShadowMaps).
- Only the first two cascades of the sun have a far caster map. Two casters in the same map share one mean
  distance, so the edge of the caster nearer to the receiver is too soft (ShadowMaps).
- An edge of a sun patch in the second cascade shows the texels of its map as small teeth. In the first cascade,
  the teeth show only with a small sun (ShadowMaps).
- The screen-space reflections show only what the screen holds. A ray that misses takes the sky, also indoors. They
  leave out the smoothest surfaces, such as still water and polished steel (ScreenSpaceReflections).
- A transparent surface writes no depth and no motion, so its history can smear (TemporalAntiAliasing).
- Magic draws a window pane clear where its `Glass` material asks for a frosted pane
  ([Reference views](../../DEBUGGING.md#reference-views)).
