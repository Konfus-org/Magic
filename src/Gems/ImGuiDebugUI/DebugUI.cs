using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Unicode;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Input;
using Magic.Platform;
using Magic.Projects;
using Magic.Utils;
using static Magic.ImGuiDebugUI.ImDrawFlags_;
using static Magic.ImGuiDebugUI.ImGui;
using static Magic.ImGuiDebugUI.ImGuiBackendFlags_;
using static Magic.ImGuiDebugUI.ImGuiComboFlags_;
using static Magic.ImGuiDebugUI.ImGuiCond_;
using static Magic.ImGuiDebugUI.ImGuiHoveredFlags_;
using static Magic.ImGuiDebugUI.ImGuiInputTextFlags_;
using static Magic.ImGuiDebugUI.ImGuiSelectableFlags_;
using static Magic.ImGuiDebugUI.ImGuiSliderFlags_;
using static Magic.ImGuiDebugUI.ImGuiTableColumnFlags_;
using static Magic.ImGuiDebugUI.ImGuiTableFlags_;
using static Magic.ImGuiDebugUI.ImGuiTreeNodeFlags_;
using static Magic.ImGuiDebugUI.ImGuiWindowFlags_;
using Color = Magic.Media.Color;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// Draws the widgets of gems' windows, and the text over the game, over the one ImGui context.
/// </summary>
/// <remarks>
/// ImGui's frame belongs to the game thread. <see cref="BeginFrame"/> starts it, so the widgets that gems after this
/// one make in their Update go into it. <see cref="EndFrame"/> draws the text over the game and ends the frame, which
/// <see cref="Renderer"/> then publishes. Text comes from any thread (<see cref="ScreenText"/>).
/// </remarks>
public sealed class DebugUI : Disposable, IDebugUI
{
    private const int InputBytes = 256;

    private const int TextAreaBytes = 8192;

    /// <summary>
    /// The height of a line of text before the UI's scale, which every widget is sized around.
    /// </summary>
    private const float FontSize = 20;

    /// <summary>
    /// How wide a window that fits what is in it is at least, in font sizes.
    /// </summary>
    private const float FittedWindowWidth = 16;

    /// <summary>
    /// How big a window the user sizes opens, in font sizes.
    /// </summary>
    private const float ScrollableWindowWidth = 32;

    private const float ScrollableWindowHeight = 18;

    /// <summary>
    /// How far a new window opens from the edges of the screen, in font sizes.
    /// </summary>
    private const float WindowMargin = 2;

    /// <summary>
    /// ImGui's -FLT_MIN width: up to the right edge of whatever the field is in.
    /// </summary>
    private const float Stretch = -1.17549435E-38f;

    /// <summary>
    /// How dark the plate behind a line on screen is, from 0, clear, to 1, black.
    /// </summary>
    private const float PlateOpacity = 0.75f;

    /// <summary>
    /// Metres from the camera beyond which text in the world is not shown.
    /// </summary>
    private const float WorldTextDistance = 50;

    /// <summary>
    /// The size ImGui lays out in without a window, the one the renderer then draws.
    /// </summary>
    private static readonly Vector2 _windowlessSize = new(1280, 720);

    /// <summary>
    /// How far the dark plate behind a line on screen reaches past the text, before the UI's scale.
    /// </summary>
    private static readonly Vector2 _platePadding = new(4, 2);
    private static readonly Vector2 _linesMargin = new(8, 8);

    private readonly ImGuiDebugUISettings _settings;
    private readonly App _app;
    private readonly IEcs _ecs;
    private readonly ScreenText _screenText;
    private readonly IInput? _input;
    private readonly IClipboard? _clipboard;
    private readonly unsafe ImGuiContext_t* _context;

    /// <summary>
    /// The engine's style at a scale of 1, which each change of the UI's scale starts again from.
    /// </summary>
    private readonly ImGuiStyle_t _style;

    /// <summary>
    /// What ImGui is told this frame, as the C strings it reads: labels, the text of fields and lines.
    /// </summary>
    private readonly TextArena _text = new();
    private readonly List<TextLine> _lines = [];
    private readonly List<WorldText> _inWorld = [];

    /// <summary>
    /// The cameras that draw into the window in this frame, each with where it stands and its part of the window, in
    /// the order that the renderer draws them.
    /// </summary>
    private readonly List<(Transform Eye, Camera Camera, Rectangle Part)> _windowCameras = [];

    /// <summary>
    /// The one-line field's text as the NUL-terminated UTF-8 ImGui edits.
    /// </summary>
    private readonly byte[] _typed = new byte[InputBytes];

    /// <summary>
    /// The text area's text as the NUL-terminated UTF-8 ImGui edits.
    /// </summary>
    private readonly byte[] _typedArea = new byte[TextAreaBytes];

    /// <summary>
    /// This UI, for ImGui's clipboard callbacks.
    /// </summary>
    private readonly GCHandle<DebugUI> _self;

    /// <summary>
    /// How far from the side of its corner the next new window at each <see cref="WindowPosition"/> goes, in font sizes.
    /// </summary>
    private readonly float[] _nextWindowInsets = new float[Enum.GetValues<WindowPosition>().Length];

    private bool _isWindowOpen;

    /// <summary>
    /// How many steps the open window's last header indented what follows it.
    /// </summary>
    private int _headerDepth;

    /// <summary>
    /// Whether ImGui shows the table open; rows go nowhere while it does not.
    /// </summary>
    private bool _isTableShown;

    internal unsafe DebugUI(
        ImGuiDebugUISettings settings,
        App app,
        IEcs ecs,
        ScreenText screenText,
        IInput? input,
        IClipboard? clipboard
    )
    {
        _settings = settings;
        _app = app;
        _ecs = ecs;
        _screenText = screenText;
        _input = input;
        _clipboard = clipboard;

        // ImGui writes no ini file, and is told the renderer takes the textures it makes and changes, and draws by vertex
        // offset; it takes the engine's style, scaled each frame (BeginFrame).
        _context = ImGui_CreateContext(null);
        ImGui_SetCurrentContext(_context);
        ImGuiIO_t* io = ImGui_GetIO();
        io->IniFilename = null;
        io->BackendFlags |= (int)(ImGuiBackendFlags_RendererHasTextures | ImGuiBackendFlags_RendererHasVtxOffset);
        io->DisplayFramebufferScale = Vector2.One.Im;
        ImGuiStyle_t* style = ImGui_GetStyle();
        Style.Apply(style);
        _style = *style;

        // ImGui's clipboard is the platform's, through callbacks that find this UI by the handle in the user data.
        _self = new GCHandle<DebugUI>(this);
        ImGuiPlatformIO_t* platform = ImGui_GetPlatformIO();
        platform->Platform_ClipboardUserData = (void*)GCHandle<DebugUI>.ToIntPtr(_self);
        platform->Platform_SetClipboardTextFn = &SetClipboard;
        platform->Platform_GetClipboardTextFn = &GetClipboard;

        // Tracked last first: the context ends before the text it was fed, and the handle its callbacks use ends last.
        Track(_self);
        Track(_text);
        Track(() => ImGui_DestroyContext(_context));
        Track(() => _input?.IsKeyboardTaken = false);
    }

    public bool IsEnabled { get; set; } = true;

    public void Text(Vector3 position, string text, Color? color = null, string? tooltip = null)
    {
        if (IsEnabled)
            _screenText.Add(position, text, color ?? ScreenText.White, tooltip);
    }

    public void Text(string text, Color? color = null)
    {
        if (IsEnabled)
            _screenText.Add(text, color ?? ScreenText.White);
    }

    public unsafe void Notice(string text)
    {
        ThrowIfOutsideFrame();
        if (_isWindowOpen)
            throw new InvalidOperationException($"End the debug UI window before the notice {text}.");

        // A window with no frame of its own, its center pinned to the middle of the screen whatever its size.
        ImGui_SetNextWindowPosEx((GetDisplaySize() / 2).Im, (int)ImGuiCond_Always, new Vector2(0.5f).Im);
        ImGui_Begin(
            _text.Add("##Notice"),
            null,
            (int)(
                ImGuiWindowFlags_NoDecoration
                | ImGuiWindowFlags_NoInputs
                | ImGuiWindowFlags_NoMove
                | ImGuiWindowFlags_NoSavedSettings
                | ImGuiWindowFlags_NoFocusOnAppearing
                | ImGuiWindowFlags_NoNav
                | ImGuiWindowFlags_AlwaysAutoResize
            )
        );
        ImGui_TextUnformatted(_text.Add(text));
        ImGui_End();
    }

    public unsafe void BeginWindow(
        string title,
        ref bool isOpen,
        bool scrollable = false,
        WindowPosition position = WindowPosition.TopRight
    )
    {
        ThrowIfOutsideFrame();
        if (_isWindowOpen)
            throw new InvalidOperationException($"End the debug UI window before {title} begins.");

        _isWindowOpen = true;
        _headerDepth = 0;

        // Each new window at its corner, beside the last one there toward the middle, so none opens on top of another:
        // ImGui keeps a window from its first Begin, so one it does not know is new. The pivot is the point of the
        // window that goes there. Sizes go by the font, which says how big the UI is.
        byte* name = _text.Add(title);
        float fontSize = ImGui_GetFontSize();
        float fontSizesWide = scrollable ? ScrollableWindowWidth : FittedWindowWidth;
        float width = fontSizesWide * fontSize;
        if (ImGui_FindWindowByName(name) == null)
        {
            Vector2 screen = GetDisplaySize() / fontSize;
            ref float inset = ref _nextWindowInsets[(int)position];
            float left = WindowMargin + inset;
            float right = screen.X - WindowMargin - inset;
            float bottom = screen.Y - WindowMargin;
            (Vector2 at, Vector2 pivot) = position switch
            {
                WindowPosition.TopRight => (new Vector2(right, WindowMargin), Vector2.UnitX),
                WindowPosition.TopLeft => (new Vector2(left, WindowMargin), Vector2.Zero),
                WindowPosition.BottomRight => (new Vector2(right, bottom), Vector2.One),
                WindowPosition.BottomLeft => (new Vector2(left, bottom), Vector2.UnitY),
                WindowPosition.Center => (screen / 2, new Vector2(0.5f)),
                _ => throw new ArgumentOutOfRangeException(nameof(position), position, null),
            };
            ImGui_SetNextWindowPosEx((at * fontSize).Im, (int)ImGuiCond_FirstUseEver, pivot.Im);
            inset += fontSizesWide + 1;
        }

        // A window that fits what is in it needs a least width, as its widgets stretch to the width it has.
        if (scrollable)
        {
            ImGui_SetNextWindowSize(
                new Vector2(width, ScrollableWindowHeight * fontSize).Im,
                (int)ImGuiCond_FirstUseEver
            );
        }
        else
        {
            ImGui_SetNextWindowSizeConstraints(
                new Vector2(width, 0).Im,
                new Vector2(float.MaxValue, float.MaxValue).Im,
                null,
                null
            );
        }

        fixed (bool* closable = &isOpen)
        {
            ImGui_Begin(
                name,
                closable,
                scrollable ? (int)ImGuiWindowFlags_None : (int)ImGuiWindowFlags_AlwaysAutoResize
            );
        }
    }

    public void EndWindow()
    {
        // ImGui stops the process for an End with no Begin.
        if (!_isWindowOpen)
            return;

        _isWindowOpen = false;
        ImGui_End();
    }

    public unsafe void Label(string text)
    {
        ThrowIfOutsideFrame();
        ImGui_TextUnformatted(_text.Add(text));
    }

    public unsafe bool Button(string label)
    {
        ThrowIfOutsideFrame();

        return ImGui_Button(_text.Add(label));
    }

    public unsafe bool Input(string label, ref string text, string? hint = null, bool focus = false)
    {
        ThrowIfOutsideFrame();
        if (focus && ImGui_IsWindowAppearing())
            ImGui_SetKeyboardFocusHere();

        // Text too long for the field is cut, not an error.
        Utf8.FromUtf16(text, _typed.AsSpan(0, InputBytes - 1), out _, out int written);
        _typed[written] = 0;

        byte* id = LabelField(label);
        bool isEntered;
        fixed (byte* buffer = _typed)
        {
            isEntered = hint is null
                ? ImGui_InputText(id, buffer, InputBytes, (int)ImGuiInputTextFlags_EnterReturnsTrue)
                : ImGui_InputTextWithHint(
                    id,
                    _text.Add(hint),
                    buffer,
                    InputBytes,
                    (int)ImGuiInputTextFlags_EnterReturnsTrue
                );
            if (isEntered || ImGui_IsItemEdited())
                text = CString.Read(buffer);
        }

        // The field keeps the keyboard, to type the next line.
        if (isEntered)
            ImGui_SetKeyboardFocusHereEx(-1);

        return isEntered;
    }

    public unsafe bool TextArea(string label, ref string text, int lines, bool focus = false)
    {
        ThrowIfOutsideFrame();
        if (focus && ImGui_IsWindowAppearing())
            ImGui_SetKeyboardFocusHere();

        // Text too long for the field is cut, not an error.
        Utf8.FromUtf16(text, _typedArea.AsSpan(0, TextAreaBytes - 1), out _, out int written);
        _typedArea[written] = 0;

        // As high as one line of a frame and a line of text for each line more, or, for 0 lines, down to one row above
        // the bottom of the window: ImGui takes a negative height as the space to leave below.
        float height =
            lines > 0
                ? ImGui_GetFrameHeight() + (ImGui_GetTextLineHeight() * (lines - 1))
                : -ImGui_GetFrameHeightWithSpacing();
        byte* id = LabelField(label);
        fixed (byte* buffer = _typedArea)
        {
            ImGui_InputTextMultilineEx(
                id,
                buffer,
                TextAreaBytes,
                new Vector2(0, height).Im,
                (int)ImGuiInputTextFlags_WordWrap,
                null,
                null
            );
            if (!ImGui_IsItemEdited())
                return false;

            text = CString.Read(buffer);
        }

        return true;
    }

    public unsafe bool Checkbox(string label, ref bool value)
    {
        ThrowIfOutsideFrame();
        fixed (bool* flag = &value)
        {
            return ImGui_Checkbox(LabelField(label), flag);
        }
    }

    public unsafe bool Number(string label, ref float value)
    {
        ThrowIfOutsideFrame();

        // A drag moves the value a hundredth of itself a pixel, and at least a tenth. The bounds 0 and 0 set no limit.
        float speed = Math.Max(Math.Abs(value) * 0.01f, 0.1f);
        fixed (float* held = &value)
        {
            return ImGui_DragFloatEx(
                LabelField(label),
                held,
                speed,
                0f,
                0f,
                // A u8 literal's bytes are in the assembly's static data and never move.
                (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference("%.6g"u8)),
                (int)ImGuiSliderFlags_None
            );
        }
    }

    public unsafe bool Choice(string label, ref int index, ReadOnlySpan<string> options)
    {
        ThrowIfOutsideFrame();
        byte* id = LabelField(label);
        if (
            !ImGui_BeginCombo(
                id,
                _text.Add(index >= 0 && index < options.Length ? options[index] : string.Empty),
                (int)ImGuiComboFlags_None
            )
        )
        {
            return false;
        }

        int chosen = index;
        for (int i = 0; i < options.Length; i++)
        {
            if (ImGui_SelectableEx(_text.Add(options[i]), i == index, (int)ImGuiSelectableFlags_None, default))
                chosen = i;
        }

        ImGui_EndCombo();
        if (chosen == index)
            return false;

        index = chosen;

        return true;
    }

    public unsafe bool Header(string label, bool isOpenAtStart = true, int depth = 0)
    {
        ThrowIfOutsideFrame();

        // Indented a step a level from where the window's last header left it; Begin starts at none.
        float steps = (depth - _headerDepth) * ImGui_GetStyle()->IndentSpacing;
        if (steps > 0)
            ImGui_IndentEx(steps);
        else if (steps < 0)
            ImGui_UnindentEx(-steps);

        _headerDepth = depth;

        return ImGui_CollapsingHeader(_text.Add(label), isOpenAtStart ? (int)ImGuiTreeNodeFlags_DefaultOpen : 0);
    }

    public unsafe void BeginTable(string label, ReadOnlySpan<string> columns)
    {
        ThrowIfOutsideFrame();
        _isTableShown = ImGui_BeginTable(
            _text.Add(label),
            columns.Length,
            (int)(ImGuiTableFlags_Resizable | ImGuiTableFlags_SizingFixedFit | ImGuiTableFlags_RowBg)
        );
        if (!_isTableShown)
            return;

        foreach (string column in columns)
        {
            ImGui_TableSetupColumn(_text.Add(column), (int)ImGuiTableColumnFlags_None);
        }

        ImGui_TableHeadersRow();
    }

    public unsafe void Row(ReadOnlySpan<string> cells)
    {
        ThrowIfOutsideFrame();
        if (!_isTableShown)
            return;

        ImGui_TableNextRow();
        int columns = ImGui_TableGetColumnCount();
        for (int i = 1; i < cells.Length && i < columns; i++)
        {
            ImGui_TableSetColumnIndex(i);
            ImGui_TextUnformatted(_text.Add(cells[i]));
        }

        // The first cell last, spanning the row, so the row is the item a tooltip after it rests on. Rows may start with
        // the same text, so the row's index, not its text, is its id.
        if (cells.Length == 0)
            return;

        ImGui_TableSetColumnIndex(0);
        ImGui_PushIDInt(ImGui_TableGetRowIndex());
        ImGui_SelectableEx(_text.Add(cells[0]), false, (int)ImGuiSelectableFlags_SpanAllColumns, default);
        ImGui_PopID();
    }

    public void EndTable()
    {
        ThrowIfOutsideFrame();
        if (_isTableShown)
            ImGui_EndTable();

        _isTableShown = false;
    }

    public unsafe void Tooltip(string text)
    {
        ThrowIfOutsideFrame();
        if (ImGui_BeginItemTooltip())
            WriteTooltip(text);
    }

    /// <summary>
    /// Hands ImGui the frame's input and starts its frame, which the widgets called in Update go into.
    /// </summary>
    internal unsafe void BeginFrame(in Frame frame)
    {
        _text.Reset();
        ImGuiIO_t* io = ImGui_GetIO();
        if (!IsEnabled)
        {
            // Hidden, ImGui lets go of the keys and buttons it holds and sees no mouse, so no widget answers to a click.
            ImGuiIO_AddFocusEvent(io, false);
            ImGuiIO_AddMousePosEvent(io, -float.MaxValue, -float.MaxValue);
            _input?.IsKeyboardTaken = false;
        }
        else if (_input is { } input)
        {
            // ImGui gets the real keys, also while one of its text fields has the keyboard.
            input.IsKeyboardTaken = false;
            ImGuiInput.Feed(io, input, _text);
        }

        // The style at the UI's scale and font size, made again from scale 1 only when either changed. ImGui scales the font
        // by FontScaleMain itself, and its spacing only by ScaleAllSizes.
        ImGuiStyle_t* style = ImGui_GetStyle();
        float scale = _settings.UiScale > 0 ? _settings.UiScale : (_app.Window?.DisplayScale ?? 1);
        if (style->FontScaleMain != scale || style->FontSizeBase != FontSize)
        {
            *style = _style;
            ImGuiStyle_ScaleAllSizes(style, scale);
            style->FontSizeBase = FontSize;
            style->FontScaleMain = scale;
        }

        // ImGui needs a time step of more than 0, which a frame's may not be.
        io->DisplaySize = GetDisplaySize().Im;
        io->DeltaTime = Math.Max((float)frame.AppDeltaSec, 1e-4f);
        ImGui_NewFrame();

        // What the user types into a text field must not also steer the game.
        _input?.IsKeyboardTaken = IsEnabled && io->WantTextInput;
    }

    /// <summary>
    /// Draws the text over the game under the frame's windows, then ends ImGui's frame.
    /// </summary>
    /// <remarks>
    /// Call it every frame: ImGui must end a frame before the next begins, even when nothing draws it. While the UI is
    /// hidden, the logged lines still go when their time is up, and nothing is drawn.
    /// </remarks>
    internal void EndFrame(in Frame frame)
    {
        if (_isWindowOpen)
        {
            _screenText.Add("A debug UI window was begun and not ended; it is ended for it.", ScreenText.Error);
            EndWindow();
        }

        _lines.Clear();
        _inWorld.Clear();
        _screenText.Take(frame.AppSec, _inWorld, _lines);
        if (IsEnabled)
            DrawText();

        ImGui_Render();
    }

    /// <summary>
    /// A linear colour as ImGui packs one, encoded to sRGB as the target wants: alpha, blue, green, red from the top byte
    /// down.
    /// </summary>
    private static uint PackColor(Color color)
    {
        return (Byte(color.A) << 24)
            | (Byte(Encode(color.B)) << 16)
            | (Byte(Encode(color.G)) << 8)
            | Byte(Encode(color.R));

        // The sRGB curve and its constants: IEC 61966-2-1:1999, "Default RGB colour space - sRGB".
        static float Encode(float linear) =>
            linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f;

        static uint Byte(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * 255);
    }

    /// <summary>
    /// The UI ImGui's clipboard callbacks are for: the one the platform's user data names, set as the context is made.
    /// </summary>
    private static unsafe DebugUI GetSelf() =>
        GCHandle<DebugUI>.FromIntPtr((nint)ImGui_GetPlatformIO()->Platform_ClipboardUserData).Target;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void SetClipboard(ImGuiContext_t* context, byte* text)
    {
        if (GetSelf()._clipboard is { } clipboard)
            clipboard.Text = CString.Read(text);
    }

    /// <summary>
    /// The clipboard's text from the frame's arena: ImGui copies it within the call, which a widget makes during the frame.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe byte* GetClipboard(ImGuiContext_t* context)
    {
        DebugUI ui = GetSelf();

        return ui._clipboard is { } clipboard ? ui._text.Add(clipboard.Text) : null;
    }

    /// <summary>
    /// The window's size in pixels, which ImGui lays out in and the renderer draws the UI over.
    /// </summary>
    private Vector2 GetDisplaySize() =>
        _app.Window is { Width: > 0, Height: > 0 } window ? new Vector2(window.Width, window.Height) : _windowlessSize;

    /// <summary>
    /// Lays out a field: its label, up to any <c>##</c>, on the left, then the field stretched to the right edge.
    /// </summary>
    /// <returns>The field's hidden ImGui id: the whole label, so fields that show the same text stay apart.</returns>
    private unsafe byte* LabelField(string label)
    {
        int hidden = label.IndexOf("##", StringComparison.Ordinal);
        ReadOnlySpan<char> shown = hidden < 0 ? label : label.AsSpan(0, hidden);
        if (shown.Length > 0)
        {
            ImGui_AlignTextToFramePadding();
            ImGui_TextUnformatted(_text.Add(shown));
            ImGui_SameLine();
        }

        ImGui_SetNextItemWidth(Stretch);

        return _text.Add("##", label);
    }

    /// <summary>
    /// The text of a tooltip begun, wrapped to a readable width, and the tooltip ended.
    /// </summary>
    private unsafe void WriteTooltip(string text)
    {
        ImGui_PushTextWrapPos(ImGui_GetFontSize() * 30f);
        ImGui_TextUnformatted(_text.Add(text));
        ImGui_PopTextWrapPos();
        ImGui_EndTooltip();
    }

    /// <summary>
    /// Throws when no ImGui frame is open, because ImGui stops the process for a widget called outside its frame.
    /// </summary>
    private unsafe void ThrowIfOutsideFrame()
    {
        if (_context->WithinFrameScope)
            return;

        throw new InvalidOperationException(
            "The debug UI's widgets are drawn in Update, by a gem made after the UI gem."
        );
    }

    /// <summary>
    /// Draws each text over the game on a dark plate: text in the world, and the lines down the right of the picture.
    /// </summary>
    /// <remarks>
    /// Text in the world shows where each camera of the window sees it within <see cref="WorldTextDistance"/>, in the
    /// camera's part of the window, and shows its tooltip while the mouse rests on its plate and on no window. The lines
    /// show oldest first, as many of the last as fit. ImGui draws its background under every window, so the windows
    /// stay readable over the text.
    /// </remarks>
    private unsafe void DrawText()
    {
        ImDrawList_t* under = ImGui_GetBackgroundDrawList();
        Vector2 size = GetDisplaySize();

        // Plates are black at their opacity, as ImGui packs a colour, and as big as the UI's scale makes them.
        uint plate = (uint)(PlateOpacity * 255) << 24;
        float scale = ImGui_GetStyle()->FontScaleMain;
        Vector2 padding = _platePadding * scale;
        Vector2 margin = _linesMargin * scale;

        if (_inWorld.Count > 0)
        {
            FindWindowCameras(new Size((int)size.X, (int)size.Y));
            bool canHover = !ImGui_IsWindowHovered((int)ImGuiHoveredFlags_AnyWindow);
            for (int i = 0; i < _windowCameras.Count; i++)
            {
                DrawWorldText(i, canHover);
            }
        }

        // The lines, each against the right edge.
        float lineHeight = ImGui_GetTextLineHeightWithSpacing();
        int fitting = Math.Max(1, (int)((size.Y - (2 * margin.Y)) / lineHeight));
        float top = margin.Y;
        for (int i = Math.Max(0, _lines.Count - fitting); i < _lines.Count; i++)
        {
            byte* label = _text.Add(_lines[i].Text);
            Vector2 extent = ImGui_CalcTextSize(label).Vector;
            DrawPlate(new Vector2(size.X - margin.X - extent.X, top), extent, label, _lines[i].Color);
            top += lineHeight;
        }

        // The text in the world that one camera sees, as the renderer frames its view: the field of view is vertical,
        // and the width follows the shape of its part of the window.
        void DrawWorldText(int view, bool canHover)
        {
            (Transform eye, Camera camera, Rectangle part) = _windowCameras[view];
            Vector2 partMin = new(part.Left, part.Top);
            Vector2 partMax = new(part.Right, part.Bottom);
            Vector2 partSize = partMax - partMin;
            Quaternion inverse = Quaternion.Conjugate(eye.Rotation);
            float tanY = MathF.Tan(camera.FieldOfView * (MathF.PI / 360));
            Vector2 tangents = new(tanY * partSize.X / partSize.Y, tanY);
            ImDrawList_PushClipRect(under, partMin.Im, partMax.Im, false);
            foreach (WorldText text in _inWorld)
            {
                // Within reach and in front of the camera, which looks along its +Z with +Y up.
                Vector3 relative = text.Position - eye.Position;
                if (relative.LengthSquared() > WorldTextDistance * WorldTextDistance)
                    continue;

                Vector3 local = Vector3.Transform(relative, inverse);
                if (local.Z <= camera.Near)
                    continue;

                // Across and up the view at its depth, -1 to 1 from edge to edge, then pixels, which count down from
                // the top.
                Vector2 ndc = new Vector2(local.X, local.Y) / (local.Z * tangents);
                if (MathF.Abs(ndc.X) > 1 || MathF.Abs(ndc.Y) > 1)
                    continue;

                Vector2 center = partMin + (new Vector2((ndc.X * 0.5f) + 0.5f, 0.5f - (ndc.Y * 0.5f)) * partSize);
                if (IsCovered(view, center))
                    continue;

                byte* label = _text.Add(text.Text);
                Vector2 extent = ImGui_CalcTextSize(label).Vector;
                (Vector2 min, Vector2 max) = DrawPlate(center - (extent * 0.5f), extent, label, text.Color);
                (min, max) = (Vector2.Max(min, partMin), Vector2.Min(max, partMax));
                if (text.Tooltip is { } tooltip && canHover && ImGui_IsMouseHoveringRect(min.Im, max.Im))
                {
                    ImGui_BeginTooltip();
                    WriteTooltip(tooltip);
                }
            }

            ImDrawList_PopClipRect(under);
        }

        (Vector2 Min, Vector2 Max) DrawPlate(Vector2 corner, Vector2 extent, byte* label, Color color)
        {
            Vector2 min = corner - padding;
            Vector2 max = corner + extent + padding;
            ImDrawList_AddRectFilledEx(under, min.Im, max.Im, plate, 3f * scale, (int)ImDrawFlags_None);
            ImDrawList_AddText(under, corner.Im, PackColor(color), label);

            return (min, max);
        }
    }

    /// <summary>
    /// Finds the cameras that draw into the window, whose size is <paramref name="window"/>: the full window first, so
    /// a part of the window draws over it, as the renderer draws them.
    /// </summary>
    private void FindWindowCameras(Size window)
    {
        _windowCameras.Clear();
        int fullCount = 0;
        foreach (EcsChunk<Transform, Camera> chunk in _ecs.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Camera camera = chunk.Second[i];
                if (!camera.Target.IsWindow)
                    continue;

                bool isFull = camera.Target.Section == ScreenSection.Full;
                _windowCameras.Insert(
                    isFull ? fullCount++ : _windowCameras.Count,
                    (chunk.First[i], camera, camera.Target.GetWindowPart(window))
                );
            }
        }
    }

    /// <summary>
    /// Whether a camera that draws after the camera <paramref name="view"/> of <see cref="_windowCameras"/> draws over
    /// <paramref name="pixel"/>.
    /// </summary>
    private bool IsCovered(int view, Vector2 pixel)
    {
        for (int i = view + 1; i < _windowCameras.Count; i++)
        {
            if (_windowCameras[i].Part.Contains((int)pixel.X, (int)pixel.Y))
                return true;
        }

        return false;
    }
}
