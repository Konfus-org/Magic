# CLI

Magic's command line opens a project (`open`) or makes one from a template (`new`), with the options that set how
it runs. In a run, the CLI runs the lines of the terminal, which a person types or pipes in, or which a gem enters,
as Bridge does for an editor. Core and the gems of the project give the commands
([CLI commands](GEMS.md#cli-commands)). `Magic --help` lists the options of the command line, and `help` in a run
lists the commands of the run. This doc gives only what the help does not.

## Supported commands and options

The CLI runs one command at a time, so a command after a load or a bake runs when that work ended. The options of
the command line, such as `--headless`, apply to the process: a run does not take them.

### Entities and assets

`query <path>` reads a value, and `set <path> <value>` changes it.

- The path of an entity starts with its tag or its id, never with its name. A tag is case sensitive.
- Each next part of the path is a name or its initials, as in `set player.camera.fov 100`.
- A path that ends at a component sets the whole component from JSON, as in
  `set player.camera '{"fieldOfView":70}'`. Put the JSON in single quotes, which keep its double quotes.
- The path of an asset starts with the name of its project, its gem or Magic, or it is the id of the asset, as in
  `set Samples/Materials/Carpet.mat.transparency masked`. `query` with the same path reads the value.
  `export <asset>` then writes the change into the file of the asset.
- A param of a material is an entry of its `params`, as in
  `set Samples/Materials/Carpet.mat.params.color '{"r":1,"a":1}'`. The name is case sensitive, and the
  command refuses a new name that the shader of the material does not have. The value of a param is set whole.
- `import` gives a file its `.meta`, with the next free id in the asset directory that it goes in. Thus the ids of a
  project, of a gem and of Magic stay apart. A file that has a `.meta` keeps its id.
- `flush` forgets what the renderers keep from the frames before, and frees the memory that the run does not use.
- `open <path>` restarts the run on that project. `restart` restarts it on the code that is built now, and keeps the
  world.

### Settings

- A setting of a gem has the path `Category.Member`, as in `set Rendering.Resolution 2560 1440`. A category can hold
  a dot, as in `set Rendering.Shadows.MaxDistance 200`. A key is not case sensitive.
- `reset` puts a setting back at its default. With a category, it puts back each setting of that category and of the
  categories under it, as in `reset Rendering.Output`. A setting that a part of a gem gives has no default.
- `save settings` keeps the settings that are not at their defaults, for this user and project.
- At launch, `--configure` sets settings over the saved values, as in
  `--configure Window.Mode=windowed Rendering.Resolution="1280 720"`.
- A part that a gem makes, such as the window, can give its properties a path too
  ([CLI commands](GEMS.md#cli-commands)). Magic does not save these values.

### Queries

`query <subject>` prints what the run knows about a subject, as one JSON object. With `--out <file>`, it writes the
JSON to the file. `query settings` lists each setting, and `help` lists the subjects.

`query domain` prints the open domain as the engine resolves it. A tool that draws the same scene reads this JSON,
not the asset files.

- The JSON omits a field that holds what a new value of its type holds, as an exported file does.
- `base` holds what the prefab of the entity has, where the live world has a different value.
- `--placed` prints each entity as the files of the domain place it, so a gem that changes an entity as it runs
  changes nothing that it prints.

## Output and exit codes

- Standard output holds only the result of a command. The log, the progress bars and the prompt go to standard
  error, so a pipe never mixes the two.
- The terminal shows only the warnings and the errors of the log. The log file holds each line, and `query log`
  prints its path. The setting `Debug.LogFile.Enabled` turns the file off.
- The prompt appears after the startup load ends. Only `exit` runs before that, so that a long load has a way out.
- The exit code is `0` for a clean exit. It is `1` for a bad command line, a command that failed or a project that
  does not open. It is `2` at the first error that Magic logs under `--fail-on-error`.
- After a crash, Magic writes a crash file in `Crashes/` beside the executable.
