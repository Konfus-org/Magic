# Faults that fail a picture

Each fault here fails a picture, also when it is small, rare or far away. The rules are in [SKILL.md](SKILL.md).
For each fault, [Faults](../PROJECT.md#faults) of PROJECT.md gives the row of the visual tests that measures it, or
the manual check, and where to look first. That place is not a proof. Prove the cause with a run before you fix it.

| Fault | Looks like | Reject rule |
| --- | --- | --- |
| Light leak | Pale light on a seam, a corner, a wall's foot or a window's reveal, where no light can reach | **Automatic fail.** One leak row over its limit fails. Light through a wall, a roof or a seam that the eye sees fails, also when each row passes |
| Too dark or too bright | A room that is flat, grey, dim or glowing. A night that reads like dusk, or a blown-out day | A row outside its limit fails. A row of the brightness alone fails nothing |
| The wrong light for the hour | Daylight at night, a morning that looks like noon, a sun at the wrong height | A sun height, colour or lux that does not fit the hour fails. Light more than 2 times off a real value fails: about 100,000 lux for the noon sun, 0.1 to 0.3 lux for a full moon |
| Light or shadows that do not fit a room | No sun patch from a window, no darkening under furniture, even light with no fall-off from the openings | A sun patch that the reference has and the picture does not, a patch of another shape or place, or a contact with no darkening, fails |
| Wrong colour | A room too orange, a night too blue | A row over its limit fails |
| Black shadows and black corners | Shadows with no detail, near pure black | An open shadow at noon under 10 % of the sunlit light fails. Do not hide it with a constant fill |
| Light that changes with the camera | A surface that gets brighter as the camera turns, or light that drops when its source leaves the screen | A row over its limit fails. Only the exposure can adapt |
| Soft or lit contact | A gap of light or a pale outline where an object meets the floor | A lit gap or an outline at a contact fails. A number from a crop never proves that it is gone |
| Texel steps on the edge of a sun patch | A comb of small, even teeth along a straight edge of a sun patch near the camera | Teeth that the eye sees at full size with the normal sun fail. Teeth that show only with a small sun do not fail |
| A bright rim at a silhouette | A bright line, one to three pixels wide, along the edge of a mesh | Any rim fails |
| Shadow acne and peter-panning | Stripes on a lit surface, or a shadow that stands off its caster | Acne stripes, or a shadow off its caster, fail |
| Streaks and dashes in motion | Lit lines in a shadow, or dark dashes beside an edge, only while the camera moves | Any streak or dash fails |
| Shadow swim and flicker | A shadow edge that crawls or flickers under a still caster and a still light | A row over its limit fails. A shadow edge that moves under a still caster and a still light fails |
| A shadow cut off | A shadow that ends at a straight line on the ground | A shadow that ends where no geometry ends fails |
| A missing shadow | A thin or small object with little or no shadow | An object with a shadow in the reference and none in the picture fails |
| Grain, blotches and fireflies | Grain on a flat wall, blobs that move, single white dots | A row over its limit fails. Grain that the eye sees at full size fails. Do not cut noise with a filter that lowers the mean |
| Noise at the screen's edges | Grain in the strip that comes into view while the camera turns | A row over its limit fails |
| Smearing and ghosting | White smears that trail a bright window or a moving object | A row over its limit fails. Any trail fails |
| Slow settle, or light that holds after a change | A picture that takes many frames to come right after a move, or daylight that stays after the hour jumps | A row over its limit fails |
| Reflections that look off | A mottled rough surface, sky in a reflection indoors, a missing reflection | A reflection of what the scene does not hold fails. A mottled rough surface fails |
| Banding, shimmer and aliasing far away | Bands in a gradient, shimmer on far detail | **Automatic fail.** Any band or shimmer that the eye sees fails, also when each row passes |
| Impostors and far geometry | Foliage that goes flat, black or missing past a distance | A visible switch from a model to its impostor fails. Black speckles on foliage fail |
| Faceted or wrong light on a mesh | Facets on a curve, a lit gradient on a flat face in shadow | Shading that the model's normals cause fails. The fix is in the model, not in the shader |
| Resource warnings | Light where it cannot be, at random runs | One warning or error in the log fails the run, and its numbers prove nothing. Fix the warning first |
| A validation error or sync hazard | Often nothing, or a fault that shows on one GPU or one driver only | One validation error or sync hazard fails the change. Never hide it with a suppressed message, a barrier that you write by hand or a wait |
| Floating or sunk objects | A trunk in the air, or a model that sinks into the ground | A trunk that floats fails. A sink deeper than the ground's rise across the trunk fails |

## Checks before you trust a number

- Compare two pictures only at the same pose, hour and window size. The visual tests hold these. A screenshot of
  your own does not.
- A screenshot holds the exposure. After a change of the hour, wait for the exposure to settle, or read the light
  before the exposure.
- A run that loads a saved world can come up at another hour. Check the hour in the picture.
- A light that a script moves each frame makes a still picture of your own differ. Hold it still, as the tests do.
- A ratio against a reference of zero means nothing. Only the leak rows judge a view whose reference is black.
- A difference that the reference scene leaves out is the tool's gap, not a fault of the renderer. Read the gaps of
  the reference first.
- A limit that is smaller than the noise of a still frame never passes. Tell the user. Do not change the limit in a
  fix.
- The rules for a run, a control and its spread are in [The visual tests](SKILL.md#the-visual-tests).

An open limit of the project is a known cause, not a pass: a fault that it makes still fails the picture
([Known open limits](../PROJECT.md#known-open-limits)).
