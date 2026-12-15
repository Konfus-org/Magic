# Third-party notices

The ImGuiDebugUI gem compiles the code below into its native library, and contains a port of one part of it.

## Dear ImGui

- Source: https://github.com/ocornut/imgui, tag `v1.92.9b-docking`, commit b48d1afb.
- Compiled into the gem: `imgui.cpp`, `imgui_draw.cpp`, `imgui_tables.cpp`, `imgui_widgets.cpp` and `imgui_demo.cpp`,
  with the headers that they include.
- File of the port: `backends/imgui_impl_vulkan.cpp`: the shaders `glsl_shader.vert` and `glsl_shader.frag`.
- Ported into: `Resources/Shaders/ImGuiDebugUI/DrawDebugUI.slang`.
- Licence: MIT.

```text
The MIT License (MIT)

Copyright (c) 2014-2026 Omar Cornut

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

## dear_bindings

- Source: https://github.com/dearimgui/dear_bindings, release `DearBindings_v0.24_ImGui_v1.92.9b-docking`: the C API
  that dear_bindings 0.24 generated from the headers of Dear ImGui at the tag above.
- Compiled into the gem: `dcimgui.cpp` and `dcimgui_internal.cpp`. The C# API of the gem is generated from
  `dcimgui.h` and `dcimgui_internal.h`.
- Licence: MIT. The `LICENSE.txt` of the release is the licence of Dear ImGui above, with the same copyright line.

## Parts inside the sources of Dear ImGui

The sources of Dear ImGui hold these parts of other authors, and the gem compiles them with it.

### stb_truetype, stb_rect_pack and stb_textedit

- Source: https://github.com/nothings/stb, as Dear ImGui holds them: `imstb_truetype.h` (stb_truetype v1.26),
  `imstb_rectpack.h` (stb_rect_pack v1.01) and `imstb_textedit.h` (stb_textedit v1.14).
- Licence: MIT or public domain. Each of the three files ends with this text.

```text
This software is available under 2 licenses -- choose whichever you prefer.
------------------------------------------------------------------------------
ALTERNATIVE A - MIT License
Copyright (c) 2017 Sean Barrett
Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:
The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
------------------------------------------------------------------------------
ALTERNATIVE B - Public Domain (www.unlicense.org)
This is free and unencumbered software released into the public domain.
Anyone is free to copy, modify, publish, use, compile, sell, or distribute this
software, either in source code form or as a compiled binary, for any purpose,
commercial or non-commercial, and by any means.
In jurisdictions that recognize copyright laws, the author or authors of this
software dedicate any and all copyright interest in the software to the public
domain. We make this dedication for the benefit of the public at large and to
the detriment of our heirs and successors. We intend this dedication to be an
overt act of relinquishment in perpetuity of all present and future rights to
this software under copyright law.
THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN
ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### ProggyClean

- Source: https://github.com/bluescan/proggyfonts. `imgui_draw.cpp` holds the font `ProggyClean.ttf` as data.
- Licence: MIT, as `imgui_draw.cpp` states: "MIT License / Copyright (c) 2004, 2005 Tristan Grimmer".

### ProggyForever

- Source: https://github.com/ocornut/proggyforever. `imgui_draw.cpp` holds the font
  `ProggyForever-Regular-minimal.ttf` as data.
- Licence: MIT, as `imgui_draw.cpp` states: "MIT license / Copyright (c) 2026 Disco Hello, Copyright (c) 2019,2023
  Tristan Grimmer".
