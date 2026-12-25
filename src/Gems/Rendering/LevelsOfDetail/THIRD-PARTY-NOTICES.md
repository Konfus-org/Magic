# Third-party notices

The gem calls meshoptimizer (https://github.com/zeux/meshoptimizer, tag `v1.3`). The build gets it from source and
builds it as a shared library (`LevelsOfDetail.csproj`). The chain of levels in `LevelsGenerator.cs` follows the
sections "Basic simplification" and "Advanced simplification" of meshoptimizer's `README.md`. meshoptimizer is under
this licence:

```
MIT License

Copyright (c) 2016-2026 Arseny Kapoulkine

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

## splitmix64

The fixed random order of the parts in `LevelsGenerator.cs` comes from `next()` of `splitmix64.c`, Sebastiano Vigna,
2015 (https://prng.di.unimi.it/splitmix64.c). The author dedicated it to the public domain (CC0 1.0).

## Stochastic pruning

The pruned levels and the area test of `LevelsGenerator.cs` follow Cook, Halstead, Planck and Ryu, "Stochastic
Simplification of Aggregate Detail", SIGGRAPH 2007 (https://graphics.pixar.com/library/StochasticSimplification/).
Magic copies no code. Changes from the paper:

- Each pruned level keeps half the small parts of the level before, in a fixed random order, where the paper prunes a
  fraction from the screen size of the aggregate. The culling picks a pruned level as any other level.
- A kept part grows about its centre so that the kept parts cover the area of all the small parts, as the paper's area
  scale, but its colour is not changed: the paper also shifts the colour to keep the contrast.
- The chain of levels stops before a level that keeps less than `MinAreaRatio` (0.9) of the mesh's area, and makes at
  most `MaxPrunedSteps` (4) pruned levels. Both values are Magic's own.
