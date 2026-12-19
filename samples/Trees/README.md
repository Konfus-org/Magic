# Trees

The models, materials and textures of the sample trees: fir, spruce and aspen.

## Sources

| Files | Source |
| --- | --- |
| `NeedlesColor.png`, `NeedlesNormal.png`, `AspenLeafColor.png`, `AspenLeafNormal.png` | Drawn by [`tools/Textures/Foliage.py`](../../tools/Textures/Foliage.py) in this repository. No third-party source. Run the script again to make them again |
| `PineBarkColor.png`, `PaleBarkColor.png` | Made 128 texels across from the bark textures of 1024 texels in the history of these files, by [`tools/Textures/Pixelate.py`](../../tools/Textures/Pixelate.py) |

The foliage textures are pixel textures: each texel is covered or clear, and the renderer reads them with nearest
filtering. Their materials, `Needles.mat` and `AspenLeaves.mat`, are masked, so the clear texels are cut out.
