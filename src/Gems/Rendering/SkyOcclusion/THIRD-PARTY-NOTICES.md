# Third-party notices

The shader `Resources/Shaders/SkyOcclusion/DrawHeights.slang` is a port of the vertex stage of Bevy
(https://github.com/bevyengine/bevy), v0.20.1: `crates/bevy_pbr/src/prepass/prepass.wesl`, with its
`UNCLIPPED_DEPTH_ORTHO_EMULATION` depth clamp. Bevy is under the MIT licence or the Apache License 2.0, at your
choice. This gem uses it under the MIT licence:

```
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

The part of the sky that a solid point sees (`get_sky_horizons` in `ForwardRendering/SkyOcclusion.slang`, which this
gem fills) is a port of two sources. Each is used under the MIT licence, whose text is above.

- xarray-spatial (https://github.com/xarray-contrib/xarray-spatial), commit a796dbf79ec813b682cd45c3899ab41ad89800be,
  Copyright (c) 2020-2026 makepath, MIT: `_svf_cpu` of `xrspatial/sky_view_factor.py`, the march over the heights along
  each direction and the horizon angle of each.
- Intel XeGTAO (https://github.com/GameTechDev/XeGTAO), version 1.30, commit a5b1686c, Copyright (C) 2016-2021 Intel
  Corporation, MIT: the slice integral of `XeGTAO_MainPass` in `Source/Rendering/Shaders/XeGTAO.hlsli`, the weight
  of an arc of the sky by the normal.

The thin cover has no source. It is Magic's own: a point under a cover takes the cover as a sheet at its height, and
sees the sky between the far horizon and the edge of the sheet.

The rest of the gem holds no third-party code. It is written from these talks, which give the method and no code:

- Bartlomiej Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and Atmospheric Effects", Ubisoft, 2014,
  slides 41 to 43, "World Ambient Occlusion": render the scene's depth from the top, blur it with a 7x7 Gaussian,
  sample it at an offset by the XY of the normal to get the height of the occluders, and apply it to the sky's
  ambient light only.
- Jean-Francois St-Amour, "Rendering Assassin's Creed III", GDC 2013, which first showed World Ambient Occlusion.

The talks give no numbers and no fade. The size of the map, the offset along the normal and the fade under the
occluders' height (`SkyOcclusionSettings`) are Magic's.
