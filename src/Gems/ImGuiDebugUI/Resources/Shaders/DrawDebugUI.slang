// Draws Dear ImGui's draw lists. A port of the vertex and fragment shaders of Dear ImGui's Vulkan backend
// (backends/imgui_impl_vulkan.cpp, glsl_shader.vert and glsl_shader.frag; MIT, see THIRD-PARTY-NOTICES.md).
//
// Changes from the source: the vertices come from a heap buffer (Magic has no vertex input), the scale and translate
// of the backend's push constants come from the inverse size of the window, with +Y up as the GPU provider's viewport
// has it, and the vertex colour is decoded from sRGB, because the window's image is sRGB.
module "DrawDebugUI";
import Core.Heap;
import Core.Pass;

// The twin of DebugUIConstants in DebugUIOverlay.cs.
struct DebugUIConstants
{
    float2 inverseSize;
    uint vertices;
    uint sampler;
}

// ImGui's ImDrawVert: position in pixels from the top left, texture coordinates, and colour as RGBA8.
struct ImDrawVert
{
    float2 pos;
    float2 uv;
    uint col;
}

struct DebugUIVaryings
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
}

float3 ToLinear(float3 srgb)
{
    return select(srgb <= 0.04045, srgb / 12.92, pow((srgb + 0.055) / 1.055, 2.4));
}

[shader("vertex")]
DebugUIVaryings DrawDebugUIVertex(uint vertexId : SV_VertexID)
{
    PassHeader header = GetPassHeader();
    DebugUIConstants constants = LoadConstants<DebugUIConstants>();
    ArrayRef<ImDrawVert> vertices = { constants.vertices };
    ImDrawVert vertex = vertices[vertexId + header.y];

    // The backend's uScale is 2 / size and its uTranslate is -1. Y is negated for the viewport's +Y up.
    float2 scale = 2.0 * constants.inverseSize;
    float2 position = vertex.pos * scale - 1.0;
    float4 color = unpackUnorm4x8ToFloat(vertex.col);

    DebugUIVaryings output;
    output.position = float4(position.x, -position.y, 0.0, 1.0);
    output.color = float4(ToLinear(color.rgb), color.a);
    output.uv = vertex.uv;
    return output;
}

[shader("pixel")]
float4 DrawDebugUIPixel(DebugUIVaryings input) : SV_Target0
{
    PassHeader header = GetPassHeader();
    DebugUIConstants constants = LoadConstants<DebugUIConstants>();
    TextureRef texture = { header.z };
    SamplerRef sampler = { constants.sampler };
    float4 color = input.color * texture.SampleLevel(sampler, input.uv, 0.0);
    // BlendMode.Alpha takes the colour premultiplied.
    return float4(color.rgb * color.a, color.a);
}
