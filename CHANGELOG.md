# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Flatpak and Snap installs of KiCad on Linux. The server finds the Flathub Flatpak (`org.kicad.KiCad`, system
  or user install) and the Snap after any native install, or uses the one `kicadExe` points to, and runs
  KiCad's programs through the sandbox (`flatpak run --command=kicad-cli org.kicad.KiCad`,
  `/snap/bin/kicad.kicad-cli`). kicad-cli's temporary files go in a folder the sandbox can reach, and
  `kicad_enable_api_server` changes the sandbox's own settings. With the Flatpak, the board tools also work:
  they use its API socket in `~/.var/app/org.kicad.KiCad/cache/tmp/kicad` and its own NNG library.
  `kicad_get_config` shows the kind of install and the kicad-cli command. Every tool was tested with KiCad
  10.0.9 from Flathub and from KiCad's Ubuntu PPA on Ubuntu 24.04. The Snap is untested, because it still
  has KiCad 9. ([#9](https://github.com/Screaminlean/KiCad-MCP-NET/issues/9))

- `nngLibrary` setting in `config.json` for the NNG library the board tools load, for when it is not found
  automatically. Like `kicadExe`, it can only be set by editing the file. ([#8](https://github.com/Screaminlean/KiCad-MCP-NET/issues/8))

### Fixed

- The board tools could not connect to KiCad on Linux, because the server looked only for `libnng.so` next to
  `kicad`. Linux packages of KiCad use the system's `libnng.so.1` (for example in `/usr/lib/x86_64-linux-gnu`).
  The server now also looks in the system library folders and, on macOS, in `KiCad.app/Contents/Frameworks`.
  `kicad_get_config` shows the library found or every place it looked, and a missing library is reported with
  that list instead of a .NET loader error. Tested with KiCad 10.0.9 on Ubuntu 24.04.
  ([#8](https://github.com/Screaminlean/KiCad-MCP-NET/issues/8))

### Changed

- The README compares KiCad-MCP-NET with two other KiCad MCP servers.
- The README, CONTRIBUTING and the bug report form say Linux is tested, with which installs, and keep asking
  for help with macOS and other Linux setups.
- CI runs the unit tests on Linux and macOS as well as Windows. The test for a locked `config.json` on save
  runs on Windows only; on Linux and macOS a new test checks that saving replaces the file even while another
  program has it open. ([#7](https://github.com/Screaminlean/KiCad-MCP-NET/issues/7))

## [1.1.0] - 2026-12-19

### Added

- `kicad_list_jobsets` lists a project's jobsets without running them: each output's id, type (folder or
  zip archive), description and resolved path, and the jobs it receives.
  ([#3](https://github.com/Screaminlean/KiCad-MCP-NET/issues/3))

### Fixed

- A tool call no longer fails when it reads or saves `config.json` while an editor is saving the file. The
  server waits briefly (up to about 0.75 s) for a locked, briefly missing or half-written file. It reads
  the file without blocking other programs. If the file stays locked, the error names it, and no temporary
  file is left behind. ([#1](https://github.com/Screaminlean/KiCad-MCP-NET/issues/1))
- `kicad_list_components` and `kicad_get_connectivity` no longer return out-of-date results after a sheet
  is deleted or renamed, after an older copy of a sheet is restored, or after a change to a sheet outside
  the project folder. The cached netlist is now checked against every sheet file in the design, by path,
  size and write time. ([#2](https://github.com/Screaminlean/KiCad-MCP-NET/issues/2))

### Changed

- The netlist cache checks only the design's own sheet files, instead of searching the whole project folder
  on every call. Calls for a project that is not cached yet share one `kicad-cli` export, and the cache
  keeps the 8 most recently used projects. ([#2](https://github.com/Screaminlean/KiCad-MCP-NET/issues/2))
- `kicad_run_jobset` returns each output's folder or archive and the files written there, and finds
  jobsets in subfolders of the project (a file name alone is enough). An unknown `output` is reported with
  the jobset's outputs before `kicad-cli` runs; `kicad-cli` itself fails without a message. The log leaves
  out colour codes and the per-file lines that name KiCad's temporary folders.
  ([#3](https://github.com/Screaminlean/KiCad-MCP-NET/issues/3))
- `kicad_list_projects` also lists jobsets in subfolders, with their path relative to the project folder.
  ([#3](https://github.com/Screaminlean/KiCad-MCP-NET/issues/3))
- README and CONTRIBUTING ask for help building and testing on macOS and Linux, and list what to try.

## [1.0.0] - 2026-12-19

First version: an MCP server for KiCad 10.

### Added

- **Configuration** in `~/kicad-mcp-net/config.json`, created on first run with the detected KiCad install
  and projects folder. Includes the `kicad_get_config` and `kicad_set_config` tools. The
  `KICAD_MCP_NET_HOME` environment variable moves the config folder. The KiCad and `kicad-cli`
  executable paths can only be changed by editing the file, so a client cannot make the server run
  another program. `kicad_set_config` accepts only local `ipc://` API sockets.
- **Project lookup** by name across the configured projects folders, or by path to a folder or a
  `.kicad_pro`, `.kicad_pcb` or `.kicad_sch` file. Includes the `kicad_list_projects` tool.
- **Starting KiCad:**
  - Board tools open the project's board in the PCB editor when KiCad is not running (`autoLaunch`).
  - `kicad_launch` starts KiCad on request.
  - `kicad_enable_api_server` turns on KiCad's "Enable KiCad API" setting while KiCad is closed.
- **Checks** through kicad-cli: `kicad_run_drc`, with schematic parity, and `kicad_run_erc`. Results are
  grouped by severity and type, with errors first.
- **Manufacturing outputs** through kicad-cli:
  - `kicad_export_fab_outputs` writes Gerbers and drill files with an upload-ready zip, plus optional
    pick-and-place, BOM, STEP and schematic PDF. It supports design variants.
  - `kicad_run_jobset` runs a project's `.kicad_jobset`.
- **Schematic tools:**
  - `kicad_list_components` and `kicad_get_connectivity` read KiCad's own netlist export.
  - `kicad_set_symbol_field` sets or adds symbol fields by editing only the affected lines of the
    `.kicad_sch` files, keeping the file's line endings (LF as KiCad writes them, or CRLF after a Git
    checkout on Windows). It has a dry-run option and refuses while the schematic is open in KiCad.
- **Live board tools** through KiCad's IPC API (protobuf over NNG): `kicad_get_board_summary`,
  `kicad_list_footprints`, `kicad_move_footprint` and `kicad_save_board`. `kicad_move_footprint` moves
  and rotates the footprint's pads, graphics, texts and zones with it, as one undo step.
- When several KiCad windows have boards open, the board tools find the one with the requested project's
  board, and ask which board to use when no project is given.
- Clearer errors:
  - `kicad_export_fab_outputs` rejects unknown variant and layer names; kicad-cli accepts both silently.
  - `kicad_run_jobset` lists the jobset's outputs when the run fails.
  - `kicad_move_footprint` refuses footprints with a bordered text box, whose border KiCad's API would
    reset.
  - `kicad_set_symbol_field` tells a stale lock file (left after a crash) apart from a schematic open
    in KiCad.
- `kicad_set_symbol_field` reports, as `sharedWith`, the other references that a change on a reused sheet
  also affects.
- `kicad_list_projects` lists each project's design variants.
- Hand-written `.proto` definitions for the part of KiCad 10's IPC API the server uses, compiled to C# at
  build time.
- MIT licence for the project's own code.
- Unit tests (`KiCad-MCP-NET.Tests`) for the footprint transform, schematic field editor, S-expression and
  netlist parsers, project lookup and configuration, and a GitHub Actions workflow that builds and runs
  them on Windows, and a release workflow that publishes the Windows executable to a draft GitHub
  release when a version tag is pushed.

### Changed

- The project builds without `icon.ico`: the application icon is only applied when the file exists.

