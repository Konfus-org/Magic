# Magic

Magic is a game engine in C#. A project adds parts to the engine as plugins, which Magic calls gems. This repository
holds the `Magic` program, the gems that come with it, the samples and the build rules.

## Requirements

- The .NET SDK that `global.json` names.
- PowerShell for the scripts in `tools/`: `pwsh`, or Windows PowerShell 5.1 on Windows.
- To build the native libraries: git, CMake, Ninja and a C++ toolchain. On Windows, Visual Studio with its
  "Desktop development with C++" workload gives CMake, Ninja and the toolchain.

## Build and run

Do these steps in a terminal in the root folder of the repository. They are for a person: an agent starts Magic only
with `tools/Scripts/Run.ps1` ([Commands](tools/Agents/skills/PROJECT.md#commands)).

### Build

Build the solution:

```powershell
dotnet build src/Magic.slnx
```

The first build also builds the native libraries, so it takes some minutes. The build puts Magic in
`Build/bin/<Configuration>/`.

### Run

1. Open a project with the built program. This command opens a sample:

   ```powershell
   Build/bin/Debug/Magic open samples/Samples.magic
   ```

   A window shows the project.
2. To end the run, close the window or type `exit` into the terminal.

A project's own code, such as its scripts, is the csproj next to its `.magic` file. Magic loads the build of that code
from `Projects/<csproj name>/` beside Magic. The code can use the types of Magic and of the gems that the project lists.
The code is a gem of the project ([A project's code is a gem](docs/GEMS.md#a-projects-code-is-a-gem)).

When you build a gem that the open project lists, or the project's code, Magic restarts the run with the new build. The
world stays where it was.

[Command Line](docs/CLI.md) gives the commands and the options of Magic, its output and its exit codes.

## Folders

| Folder | Holds |
| --- | --- |
| `src/Core/` | The engine: the parts that Magic is made from, and the API that the gems compile against |
| `src/Host/` | The `Magic` program: the command line, the console commands, and the loop that runs a project |
| `src/Gems/` | The gems that come with Magic ([Gems](docs/GEMS.md)) |
| `samples/` | The samples: one project |
| `tools/` | The scripts, the templates and the analyzer ([Tools](docs/TOOLS.md)) |
| `docs/` | The docs for contributors |
| `Build/` | The build output. It is not in git. |

## Samples

The samples show what Magic does. They are one project, `samples/Samples.magic`, and each sample is a domain of it:

| Domain | What it shows |
| --- | --- |
| `Cabin` | A cabin in a forest on a mountain. The project opens it first |
| `Mountain` | The far landscape and its trees |
| `Volumes` | The volumes and their effects, and the light lab of the rect lights |
| `LightLeaks` | A sealed room and a cave, where no light must get in |

`samples/Samples.csproj` holds all the code of the samples: their scripts and the day that the console holds. It is a
gem of the project ([A project's code is a gem](docs/GEMS.md#a-projects-code-is-a-gem)).

- To open the samples headless, a person runs `dotnet run --project samples`. This command builds Magic first. To
  end the run, type `exit`.
- To open the samples with a window, do the steps of [Build and run](#build-and-run) with `samples/Samples.magic`.
- To open another domain, type `open <Domain>` into the terminal, as `open Volumes`.

## Contributing

Read [Contributing](docs/CONTRIBUTING.md) first.
