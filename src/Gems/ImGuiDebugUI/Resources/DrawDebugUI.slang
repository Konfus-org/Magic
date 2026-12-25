// Draws Dear ImGui's draw lists. A port of the vertex and fragment shaders of Dear ImGui's Vulkan backend
// (backends/imgui_impl_vulkan.cpp, glsl_shader.vert and glsl_shader.frag; tag v1.92.9b-docking, commit b48d1afb, MIT,
// see THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the vertices come from a heap buffer (Magic has no vertex input), the scale and translate
// of the backend's push constants come from the inverse size of the window, with +Y up as the GPU provider's viewport
// has it, and the vertex colour is decoded from sRGB with DecodeSrgb of Core/Math.slang, because the window's image is
// sRGB.
module "ImGuiDebugUI/DrawDebugUI";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Pass;

// ImGui's ImDrawVert: position in pixels from the top left, texture coordinates, and colour as RGBA8. The twin of
// ImDrawVert_t, which the binding of ImGui declares.
struct ImDrawVert
{
    float2 pos;
    float2 uv;
    uint col;
}

// The twin of DrawDebugUIConstants in DrawDebugUIConstants.cs.
struct DrawDebugUIConstants
{
    // One over the width and the height of the window's image, in pixels.
    float2 inverseSize;
    ArrayRef<ImDrawVert> vertices;
    SamplerRef sampler;
}

struct DrawDebugUIVaryings
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
}

// The header's y is the first vertex of the draw, which each index counts from.
[shader("vertex")]
DrawDebugUIVaryings DrawDebugUIVertex(uint vertexId : SV_VertexID)
{
    GpuConstants header = GetPassHeader();
    DrawDebugUIConstants constants = LoadConstants<DrawDebugUIConstants>();
    ImDrawVert vertex = constants.vertices[vertexId + header.y];

    // The backend's uScale is 2 / size and its uTranslate is -1. Y is negated for the viewport's +Y up.
    float2 scale = 2.0 * constants.inverseSize;
    float2 position = vertex.pos * scale - 1.0;
    float4 color = unpackUnorm4x8ToFloat(vertex.col);

    DrawDebugUIVaryings output;
    output.position = float4(position.x, -position.y, 0.0, 1.0);
    output.color = float4(DecodeSrgb(color.rgb), color.a);
    output.uv = vertex.uv;
    return output;
}

// The header's z is the texture of the draw.
[shader("pixel")]
float4 DrawDebugUIPixel(DrawDebugUIVaryings input) : SV_Target0
{
    GpuConstants header = GetPassHeader();
    DrawDebugUIConstants constants = LoadConstants<DrawDebugUIConstants>();
    TextureRef texture = { header.z };
    float4 color = input.color * texture.SampleLevel(constants.sampler, input.uv, 0.0);
    // BlendMode.Alpha takes the colour premultiplied.
    return float4(color.rgb * color.a, color.a);
}
