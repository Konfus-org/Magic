using System.Linq;
using System.Numerics;
using Magic.Input;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using static Magic.ImGuiDebugUI.ImGui;
using static Magic.ImGuiDebugUI.ImGuiBackendFlags_;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The input of a frame, as ImGui sees it in the frame that it begins next.
/// </summary>
[Collection<ImGuiContexts>]
public sealed unsafe class ImGuiInputTests
{
    [Fact]
    public void AKeyThatGoesDownAndUpBetweenTwoFramesIsPressed()
    {
        using Context context = new();
        FakeInput input = new()
        {
            [Control.KeyEnter] = new ControlState(0, IsDown: false, WasPressed: true, WasReleased: true),
        };

        context.BeginFrame(input);

        Assert.True(ImGui_IsKeyPressed(ImGuiKey_Enter));
    }

    [Theory]
    [InlineData(Control.KeyLeftShift)]
    [InlineData(Control.KeyRightShift)]
    public void EitherShiftKeyGivesTheShiftModifier(Control key)
    {
        using Context context = new();
        FakeInput input = new();
        input.Press(key);

        context.BeginFrame(input);

        Assert.True(context.IO->KeyShift);
    }

    [Theory]
    [InlineData(true, "né")]
    [InlineData(false, "")]
    public void TypedTextArrivesOnlyWhileATextFieldHasTheKeyboard(bool hasField, string typed)
    {
        using Context context = new();
        context.IO->WantTextInput = hasField;

        context.BeginFrame(new FakeInput { Text = "né" });

        ImVector_ImWchar_t characters = context.IO->InputQueueCharacters;
        Assert.Equal(
            typed,
            string.Concat(
                new ReadOnlySpan<uint>(characters.Data, characters.Size)
                    .ToArray()
                    .Select(static character => (char)character)
            )
        );
    }

    // The one context of ImGui, after its first frame.
    private sealed class Context : Disposable
    {
        private readonly TextArena _text = new();

        internal Context()
        {
            ImGuiContext_t* context = ImGui_CreateContext(null);
            ImGui_SetCurrentContext(context);
            Track(_text);
            Track(() => ImGui_DestroyContext(context));
            IO = ImGui_GetIO();
            IO->IniFilename = null;
            IO->BackendFlags |= (int)ImGuiBackendFlags_RendererHasTextures;
            IO->DisplaySize = new Vector2(64, 32).Im;

            // The first frame moves the mouse into the window, and ImGui holds typed text back for a frame when the
            // mouse moves. So the frame of a test is the second one.
            BeginFrame(new FakeInput());
            ImGui_EndFrame();
        }

        internal ImGuiIO_t* IO { get; }

        internal void BeginFrame(IInput input)
        {
            ImGuiInput.Feed(IO, input, _text);
            ImGui_NewFrame();
        }
    }
}
