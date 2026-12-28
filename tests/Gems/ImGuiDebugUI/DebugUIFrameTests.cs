using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The copy of the frame that ImGui ended, made here from draw lists that a test fills.
/// </summary>
public sealed unsafe class DebugUIFrameTests
{
    [Fact]
    public void TheDrawsOfTheSecondListCountFromTheStartOfTheFrame()
    {
        ImDrawVert_t* vertices = stackalloc ImDrawVert_t[4];
        ushort* indices = stackalloc ushort[6];
        ImDrawCmd_t first = CreateDraw(count: 3, texture: 7);
        ImDrawCmd_t second = CreateDraw(count: 2, texture: 8);
        second.IdxOffset = 1;
        second.VtxOffset = 2;
        ImDrawList_t firstList = CreateList(vertices, 4, indices, 6, &first, 1);
        ImDrawList_t secondList = CreateList(vertices, 3, indices, 3, &second, 1);
        ImDrawList_t** lists = stackalloc ImDrawList_t*[] { &firstList, &secondList };
        ImDrawData_t data = CreateData(lists, 2);
        DebugUIFrame frame = new();

        frame.Copy(&data, 1);

        Assert.Equal(
            [
                new DebugUIDraw(new Vector4(1, 2, 3, 4), 7, 3, 0, 0),
                new DebugUIDraw(new Vector4(1, 2, 3, 4), 8, 2, 7, 6),
            ],
            frame.Draws
        );
    }

    [Fact]
    public void TheIndicesAndVerticesOfEachListFollowThoseOfTheListBefore()
    {
        ImDrawVert_t* vertices = stackalloc ImDrawVert_t[]
        {
            new() { col = 1 },
            new() { col = 2 },
            new() { col = 3 },
        };
        ushort* indices = stackalloc ushort[] { 0, 1, 65535 };
        ImDrawList_t firstList = CreateList(vertices, 2, indices, 2, null, 0);
        ImDrawList_t secondList = CreateList(vertices + 2, 1, indices + 2, 1, null, 0);
        ImDrawList_t** lists = stackalloc ImDrawList_t*[] { &firstList, &secondList };
        ImDrawData_t data = CreateData(lists, 2);
        DebugUIFrame frame = new();

        frame.Copy(&data, 1);

        Assert.Equal([1u, 2, 3], frame.Vertices.Select(static vertex => vertex.col));
        Assert.Equal([0u, 1, 65535], frame.Indices);
    }

    [Fact]
    public void ADrawThatCallsBackOrDrawsNothingIsLeftOut()
    {
        ImDrawCmd_t* draws = stackalloc ImDrawCmd_t[]
        {
            CreateDraw(count: 0, texture: 1),
            CreateDraw(count: 3, texture: 2),
            CreateDraw(count: 3, texture: 3),
        };
        draws[1].UserCallback = &DoNothing;
        ImDrawList_t list = CreateList(null, 0, null, 0, draws, 3);
        ImDrawList_t* lists = &list;
        ImDrawData_t data = CreateData(&lists, 1);
        DebugUIFrame frame = new();

        frame.Copy(&data, 1);

        Assert.Equal([3ul], frame.Draws.Select(static draw => draw.Texture));
    }

    [Fact]
    public void ADrawWithATextureOfImGuiNamesTheIdThatTheTextureWasGiven()
    {
        ImTextureData_t texture = new() { TexID = 42 };
        ImDrawCmd_t draw = CreateDraw(count: 3, texture: 0);
        draw.TexRef._TexData = &texture;
        ImDrawList_t list = CreateList(null, 0, null, 0, &draw, 1);
        ImDrawList_t* lists = &list;
        ImDrawData_t data = CreateData(&lists, 1);
        DebugUIFrame frame = new();

        frame.Copy(&data, 1);

        Assert.Equal(42ul, Assert.Single(frame.Draws).Texture);
    }

    [Fact]
    public void AFrameWithNothingToDrawHoldsNothingOfTheOneBefore()
    {
        ImDrawVert_t vertex = default;
        ushort index = 0;
        ImDrawCmd_t draw = CreateDraw(count: 1, texture: 1);
        ImDrawList_t list = CreateList(&vertex, 1, &index, 1, &draw, 1);
        ImDrawList_t* lists = &list;
        ImDrawData_t data = CreateData(&lists, 1);
        DebugUIFrame frame = new();
        frame.Copy(&data, 1);

        frame.Copy(null, 2);

        Assert.Equal((2u, 0, 0, 0), (frame.Index, frame.Vertices.Count, frame.Indices.Count, frame.Draws.Count));
    }

    private static ImDrawCmd_t CreateDraw(uint count, ulong texture) =>
        new()
        {
            ClipRect = new ImVec4_t
            {
                x = 1,
                y = 2,
                z = 3,
                w = 4,
            },
            ElemCount = count,
            TexRef = new ImTextureRef_t { _TexID = texture },
        };

    private static ImDrawList_t CreateList(
        ImDrawVert_t* vertices,
        int vertexCount,
        ushort* indices,
        int indexCount,
        ImDrawCmd_t* draws,
        int drawCount
    )
    {
        ImDrawList_t list = default;
        list.VtxBuffer.Data = vertices;
        list.VtxBuffer.Size = vertexCount;
        list.IdxBuffer.Data = indices;
        list.IdxBuffer.Size = indexCount;
        list.CmdBuffer.Data = draws;
        list.CmdBuffer.Size = drawCount;

        return list;
    }

    private static ImDrawData_t CreateData(ImDrawList_t** lists, int count)
    {
        ImDrawData_t data = default;
        data.CmdLists.Data = lists;
        data.CmdLists.Size = count;

        return data;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DoNothing(ImDrawList_t* list, ImDrawCmd_t* draw) { }
}
