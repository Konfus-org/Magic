# Command Line

Magic takes commands on its command line and from the terminal while it runs. This doc gives the commands of a run,
the output of Magic and its exit codes. `--help` lists the commands and the options of the command line
([Build and run](../README.md#build-and-run)).

## Supported Commands and Options

While Magic runs, you can type a command into the terminal. A typed command is the same as a command on the command
line. A typed option can omit the `--` at its start.

### The run

- `open <path>` opens a project and `headless false` shows a window. Each of them restarts the run.
- `exit` ends the run.
- `save <name>` saves the game, and `load <name>` puts the game back as that save holds it. The save gem adds them
  ([SaveFiles](GEMS.md#savefiles)). A project that does not list the gem has neither.
- `render-doc [--frames <n>]` captures the next frame, or the next `n` frames, with RenderDoc into `Captures/` beside
  Magic, when RenderDoc started Magic. The project must list the RenderDoc gem
  ([RenderDoc capture](DEBUGGING.md#renderdoc-capture)).

### Entities

`query <path>` reads the values of an entity, and `set <path> <value>` changes them.

- A path starts with the tag or the id of the entity, never with its name.
- A tag is case sensitive. `set sky.sky.brightness 2` finds the entity tagged `sky`, and
  `set Sky.sky.brightness 2` finds nothing.
- Each next part of the path is a name or its initials, as in `set player.camera.fov 100` or
  `query player.transform`.
- A path that ends at a component sets the whole component from JSON, as in
  `set player.camera '{"fieldOfView":70}'`. Put the JSON in single quotes, which keep its double quotes.
- A doubled quote inside a quoted word is one quote of the word.

### Settings and properties

- A setting of a gem has the path `Category.Member`, as in `set View.Resolution 2560 1440`. The words after it
  are members of its value, as in `query Sky.Sun.Direction`. A key is not case sensitive.
- `query settings` lists all the settings, and `query Rendering` lists one category. Each row tells whether the
  setting is read-only and whether it is saved.
- `save settings` keeps the settings that are not at their defaults, for this user. Magic opens the project with
  them from then on.
- At launch, `--configure` sets settings over the saved values, as in
  `--configure Window.Mode=windowed View.Resolution="1280 720"`.

Magic keeps the saved settings of a project under the local application data folder, in
`Magic/<project>/Settings.json`. The file holds each setting that is not at its default, by key. Magic does not read the
older files in `Magic/<project>/Settings/`.
The save gem keeps the saves in `Magic/<project>/Saves/`.

A part that a gem makes, such as the window, can give its properties a path too. They are settings that Magic does not
save. When the run restarts, as after a build of the code of the run, each value that `set` can write comes back as the
run left it.

- The window gives the path `Window`. `set Window.Title "my run"` names the window while the run goes on, and
  `query Window.Width` reads its width.
- Magic gives the path `World`, with `IsPaused` and `TimeScale`, as in `set World.TimeScale 0.5`.
- Magic gives the path `App`, with `ShouldExitOnError` and `Verbosity`.
- The shared gem of the samples gives the path `Day`. `set Day.Hour 12` holds the sun of each day cycle at that
  hour, and the moon 12 hours from it.
- The `Sky` gem gives the path `Sky`. `query Sky.Sun` prints the light that lights the world, by the rule of the
  world step: the direction towards it, its illuminance in lux, and its mode. `query Sky.Brightness` prints the
  factor of the light of the sky.

The sun and the brightness are as the world holds them at the call. To read a different hour, first hold the day
cycle at it (`set Day.Hour 12`), or set the rotation of each light. The lights are entities: `query domain` and
`query <tag>.DirectionalLight` print them.

### The world

- `open <domain>` opens a domain of the project that runs, by its path or its name, in place of the world. It puts
  the player at the spawn of the domain.
- `set player.transform.position 10 2 5` moves the player.
- `view <view>` puts the player's camera at a reference view: the entity tagged `render-reference` that is named
  `ReferenceView.<Name>`, as `view cabin-wall` or `view ReferenceView.CabinWall`. `view` alone lists the views. A script
  that turns the player goes on turning it, and the field of view stays.
- `spawn <prefab> [x y z]` puts a prefab, by its path or its name, at the position that you give. Without a
  position, it puts the prefab a few metres in front of the player. It prints the ids of the entities that it made
  as JSON.

### Assets

- `bake [path]` loads an asset by its path and caches what the importers and the gems make of it.
  - With a folder, as in `bake Materials`, it loads each asset under the folder.
  - Without a path, it loads every asset.
  - The lines after it wait until it ends. Thus `bake`, then `exit`, fills the caches and stops.
- `import <file> [folder]` copies a file into the project as an asset, as in `import C:/Art/Bark.png Textures`.
  - It gives the copy its `.meta`, with the next free id in the folder that it goes in, and loads the asset one
    time. Thus the ids of a project, of a gem and of Magic stay apart.
  - It prints the id, the path and the type of the asset as JSON.
  - Without a folder, the copy goes into the folder of the project.
  - If a file with that name is there, the import stops. With `--replace`, the import writes over the file, which
    keeps its `.meta` and thus its id.
  - A file that the project holds already is not copied. It gets its `.meta` where it is, and a file that has a
    `.meta` keeps its id.
  - `--meta <json>` puts import settings into the `.meta` that the import writes, as in
    `--meta '{"usage":"normal"}'` for a texture. It is an error for a file that is an asset already, and the import
    stops before it writes anything.
- `export <asset> [file]` loads an asset by its path or its id and writes it to a file, as in
  `export Textures/Bark.png C:/Art/Bark.png`.
  - The name of the file ends in the extension of the type.
  - Without a file, it writes the file of the asset itself and keeps its `.meta`, and thus its id. A value that
    `set` changed goes back into the project in this way.
  - If no gem of the project writes the type, the export fails and gives the reason.
  - The file of a prefab has the handle of each prefab that it places.
  - The file omits a value that holds the default of its type. With `--defaults`, the file has every value.
- `new asset <file>` makes a new asset in a folder that the run reads assets from, as in
  `new asset Materials/Spruce.mat`. The extension gives the type. The file gets the values of the default asset of
  that type, and its `.meta`. It prints the id, the path and the type of the asset as JSON.
  - A file that is there already stops it, and the command names the file. Use `set` and `export` to change the
    asset that stands there.
- `set <path> <value>` also changes a value of an asset.
  - The path starts with the path of the asset under its project, its gem or Magic, or with its id. Each next part
    is a member of the asset, as in `set Materials/Carpet.mat.transparency masked`.
  - A param of a material has its own name, letter for letter, and is set whole, as in
    `set 300124.params.color '{"r":0.1,"g":0.2,"b":0.3,"a":1}'`.
  - Magic loads the asset for the line, and the lines after it wait for the load. `export <asset>` then writes the
    change into the file of the asset.

### Queries

`query <subject>` prints what the run knows about a subject, as one JSON object. With `--out <file>`, it writes the
JSON to the file.

The subjects are `domain`, `components`, `asset`, `settings`, `stats`, `log`, `world` and `gems`, and each subject
that a gem adds, such as `gpu`. A first word that is not a subject is a path that `set` takes. `query <path>`
prints the settings of a category or a key, or the value on each entity that the path names.

- `query stats [category]` measures for one second and prints each instrument. With a category, as in
  `query stats gpu`, it prints each instrument with the category in its name. With `--every <seconds>`, it logs
  the instruments at that interval, and `--every 0` stops the log.
- `query log` prints the path of the log file of the run, and how many warnings and errors the run logged.
- `query world` prints the domains of the world and how many entities it holds.
- `query gems` prints each gem that the run started.
- `query gpu` prints the GPU that draws. The GPU provider adds this subject.
- `query resources` prints what Core keeps on the GPU by name:
  - `textures`, `buffers` and `samplers`, the count of each.
  - `frameUploads` and `frameUploadBytes`, the uploads of the last frame.
  - `uploads`, for each resource that got an upload: `bytes` since it was made, and `frameBytes` in the last frame.
    A pool, such as `World vertices`, also has `usedBytes`: the bytes of it that hold content. A pool keeps its
    buffer while a part of it is in use, so `usedBytes` shows what unloaded.
- `query vram` prints the memory that the GPU resources hold, and the bytes of each resource by name, largest first.
  The GPU provider adds this subject. The memory has these parts:
  - `vramBytes`, the blocks in device-local heaps, and `hostBytes`, the blocks in the heaps of system RAM.
  - `blocks`, the number of blocks in all heaps.
  - `driverUsageBytes` and `driverBudgetBytes`, the VRAM that the driver says that the process holds, and the VRAM
    that it can hold. They are null if the driver does not have `VK_EXT_memory_budget`.
  - `memoryBytes`, the device memory of the GPU.
- `query components` prints each component type that the run knows, from Magic and from each loaded gem. It gives
  the name, the type and the default value of each field, and the same for a material and its params. A tool reads
  the defaults from here, because `query domain` omits them.
- `query asset <path>` prints the id, the path and the type of an asset, by its path under its project or by the
  name of its file. `query asset --id 300124` prints the same from an id.

#### `query domain`

`query domain [--names <name>...] [--tags <tag>...] [--placed]` prints the open domain as the engine resolves it. A tool that
draws the same scene reads this file, not the asset files. The JSON has:

- The project.
- Each entity with its id, its name, its components and the material of each slot of its renderer.
- Each model that a renderer draws, with the box of its vertices in its own space.
- For each handle, the id, the path, the type and the file of its asset.

These rules apply to the values:

- The JSON omits a field that holds what a new value of its type holds, as an exported file does. A colour without
  `r` has an `r` of 0, also in a light whose own default colour is white.
- `base` holds what the prefab of the entity has, where the live world has a different value. An example is a value
  that a script moves.

These options select the entities:

- `--names` keeps only the entities whose name starts with one of the names, as in
  `query domain --names ReferenceView Cabin --out world.json`.
- `--tags` keeps only the entities that hold one of the tags, as in `query domain --tags render-reference`.
- `--placed` prints each entity as the domain's files place it: the components of its prefab part, at its place in
  the world. It keeps only the entities that the files place, and gives no `base`. A gem that changes an entity as it
  runs then changes nothing that it prints. `UpdateReferences.ps1` hashes the scene of each view from it.

## Output and exit codes

- Standard output holds only the result of a command, for example the values from `query` or the path of a screenshot.
  The log, the progress bars and the prompt go to standard error.
- The exit code is `0` for a clean exit. It is `1` for a bad command line, a command that failed or a project that
  does not open. It is `2` at the first error that Magic logs under `--fail-on-error`.
- Each run writes its log to a file of its own, `Logs/<time>_<process id>.log` next to the program. The file has
  each line that the terminal shows. Thus it has the verbose lines only with `--verbosity verbose`. The folder
  keeps the files of the last 20 runs.
- After a crash, Magic writes `Logs/<time>.crash` next to the program.
