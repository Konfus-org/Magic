# ErrorReport

ErrorReport writes an error report: one zip with what a person needs to see a fault again.

## Use it

- Push F8 in the game, or type `report` in the console. The gem pauses the world and opens the Error Report window.
  Type a summary of one line and a description of as many lines as you need, then click Create. Close the window to
  stop with no report.
- Or type `report <summary>` in the console. The gem does not ask, and captures at once with that summary.

While the gem captures, "Please wait, capturing bug..." shows in the middle of the screen, and the game takes no
input. Then the world runs again as before, and the gem writes the zip and shows it in the file manager.

Magic does not close from the start of the capture until the zip is written: a close waits until then. A report that
fails or is cancelled leaves no files.

The window and the notice need a debug UI gem, such as ImGuiDebugUI. Without one, `report` captures at once.

## The zip

The name is `Error_<domain>_<x>_<y>_<z>_<yyyyMMdd-HHmmss>.zip`: the open domains, the player's position and the
local time. Each character that a file name can not hold on some OS becomes `_`.

| File | What it holds |
| --- | --- |
| `screenshot.png` | The frame as it shows, before the window opens. |
| `screenshot.pfm` | The light of that view before the exposure, in linear floats. |
| `views/<Key>.png` | One picture for each other debug view, by its key, such as `views/ShadowMaps.Cascades.png`. When a debug view shows at the time of the report, `views/Final.png` is the finished picture. |
| `<time>_<process>.log` | The log of this run, up to the report. |
| `note.txt` | `Summary:` and the summary on one line, then `Description:` and the description on the lines below. |
| `report.json` | The state of the run. |

The report pauses the world, so each picture shows the same moment.

`report.json` holds:

- the time, the project and the domains;
- the player's position and rotation;
- the gems of the project;
- `shownView`: the key of the view that `screenshot.png` shows, `Final` for the finished picture;
- `lights`: each directional light, with its mode, its direction, its height over the horizon and its intensity;
- `settings`: each setting that the console reads, by its key, such as `Day.Hour`;
- `system`: the OS, the CPU architecture, the .NET runtime and the processor count.

The log in the zip names the GPU, its driver and the API.

## Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `ErrorReport.Key` | `KeyF8` | The key that opens the window. |
| `ErrorReport.Folder` | empty | The folder of the reports. Empty is `Magic/Bug Reports` in the user's local application data. |
| `ErrorReport.IncludesHdrScreenshot` | `true` | Adds `screenshot.pfm`, about 25 MB at 1080p before the zip compresses it. |
| `ErrorReport.IncludesDebugViews` | `true` | Adds `views/<Key>.png` for each debug view. The window shows each view for a moment while the report takes them. |
| `ErrorReport.OpensFolder` | `true` | Opens the folder when a report is written. |

The default folder on each OS:

| OS | Folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\Magic\Bug Reports` |
| macOS | `~/Library/Application Support/Magic/Bug Reports` |
| Linux | `$XDG_DATA_HOME/Magic/Bug Reports`, or `~/.local/share/Magic/Bug Reports` |

The file manager then shows the zip, through the platform gem's `IPlatform.RevealFile`: Explorer and Finder select it,
and `xdg-open` opens its folder on Linux. Without a platform gem, no file manager opens.

A Magic that a packaged Windows app starts (MSIX, such as the Claude desktop app) writes under the local application
data into that package's own store, `Packages/<package>/LocalCache/Local/Magic`. Explorer does not see that store, so the
SdlPlatform gem gives Explorer the real path of the zip, which Windows gives for an open handle to it.

## How it works

1. The window asks what is wrong. The world is paused from now until the capture ends.
2. Create blocks all input (`IInput.IsBlocked`) and opens a `MustFinish`, so that Magic does not close for up to a
   minute.
3. The capture reads the state on the game thread, and makes the report's own folder, `<Folder>/<name>/`.
4. It asks the renderer for one screenshot at a time (`ScreenshotRequested`) into that folder: first the frame as it
   shows, then each other debug view, which it shows with `DebugViews.Shown`. The renderer saves one screenshot a
   frame. After a change of the view, the capture waits for two frames of the game before it asks, so that no frame
   with the view before saves the screenshot.
5. It waits up to 15 s for each screenshot file. A screenshot that does not come is left out, with a warning.
6. It shows the view that showed before, or the finished picture when the gem of that view is gone. The input and the
   pause go back as they were.
7. The write reads the log, puts the files in the zip, and writes `<Folder>/<name>.zip` whole.
8. The report's folder is deleted, also when the capture or the write fails or is cancelled. Then Magic can close.

The pictures do not show the window or the notice: the screenshot is taken before the debug UI draws.
