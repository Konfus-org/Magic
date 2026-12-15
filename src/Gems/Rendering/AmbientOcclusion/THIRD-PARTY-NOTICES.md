# Third-party notices

The AmbientOcclusion gem contains ports of the code below.

## XeGTAO

- Source: https://github.com/GameTechDev/XeGTAO, version 1.30, commit a5b1686c.
- Files: Source/Rendering/Shaders/XeGTAO.hlsli, Source/Rendering/Shaders/XeGTAO.h,
  Source/Rendering/Shaders/vaGTAO.hlsl and Source/Rendering/Effects/vaGTAO.cpp.
- Ported into: Resources/Shaders/AmbientOcclusion/XeGTAO.slang, Resources/Shaders/AmbientOcclusion/GTAO.slang,
  Constants.cs and Renderer.cs.
- Licence: MIT.

```text
MIT License

Copyright (C) 2016-2021, Intel Corporation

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

The gem writes the image that Core's `DeferredRendering/Occlusion.slang` reads. That module's ports of Bevy and
Filament are in the notices of Core's `Shading` folder.
