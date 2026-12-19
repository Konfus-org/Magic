# Third-party notices

`AlphaTestCoverage` and `ScaleAlphaToCoverage` in `Importer.cs` are ports of `FloatImage::alphaTestCoverage` and
`FloatImage::scaleAlphaToCoverage` in `src/nvimage/FloatImage.cpp` of NVIDIA Texture Tools
(https://github.com/castano/nvidia-texture-tools), commit `adce1a00da096570f0c396fc038809979ec281d5`.

Where the port differs from the source: a level one texel wide or high counts its texels, as the source's other
branch does, because it has no 2 x 2 texels to blend.

It is under the MIT licence:

```
NVIDIA Texture Tools is licensed under the MIT license.

Copyright (c) 2009-2020 Ignacio Castaño
Copyright (c) 2007-2009 NVIDIA Corporation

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
