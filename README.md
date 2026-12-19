# KiCad-MCP-NET

[![CI](https://github.com/Screaminlean/KiCad-MCP-NET/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Screaminlean/KiCad-MCP-NET/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Screaminlean/KiCad-MCP-NET?sort=semver)](https://github.com/Screaminlean/KiCad-MCP-NET/releases/latest)
[![License: MIT](https://img.shields.io/github/license/Screaminlean/KiCad-MCP-NET)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![KiCad 10](https://img.shields.io/badge/KiCad-10.0.7%2B-314CB0?logo=kicad&logoColor=white)](https://www.kicad.org)
[![Windows: tested](https://img.shields.io/badge/Windows-tested-0078D6)](#requirements)
[![Linux: tested](https://img.shields.io/badge/Linux-tested-FCC624?logo=linux&logoColor=black)](#linux-native-flatpak-and-snap)
[![macOS: help wanted](https://img.shields.io/badge/macOS-help%20wanted-000000?logo=apple&logoColor=white)](#help-wanted-macos-and-linux)

An [MCP](https://modelcontextprotocol.io) server, written in .NET, that lets an AI assistant work with
[KiCad 10](https://www.kicad.org) projects. With it, an assistant can:

- run design rule checks (DRC) and electrical rule checks (ERC), and explain the results
- export manufacturing files: Gerbers, drill files, BOM, pick-and-place, STEP
- query a schematic: list components and fields, and see which pins are on which nets
- set symbol fields such as MPN or Manufacturer across many parts at once
- inspect and move footprints on the board open in KiCad, live
- start KiCad when a tool needs it

## Requirements

- **KiCad 10**, 10.0.7 or newer. Tested with 10.0.9 on Windows, and on Linux (Ubuntu 24.04) with both
  KiCad's own package and the Flatpak from Flathub. See [Linux](#linux-native-flatpak-and-snap).
- **.NET 11 SDK**, only for building. The published exe is self-contained.
- **KiCad's API server turned on**, for the live board tools only. Turn it on in KiCad under
  Preferences > Plugins > **Enable KiCad API**, then restart KiCad. The `kicad_enable_api_server` tool can
  also turn it on, but only while KiCad is closed.

## Download

Download `KiCad-MCP-NET-<version>-win-x64.zip` from the
[latest release](https://github.com/Screaminlean/KiCad-MCP-NET/releases/latest) and extract
`KiCad-MCP-NET.exe` to a folder of your choice. Nothing else needs installing.

To check the download, compare its SHA-256 with the `.sha256` file, or verify that GitHub built it from
this repository:

```powershell
gh attestation verify KiCad-MCP-NET-<version>-win-x64.zip --repo Screaminlean/KiCad-MCP-NET
```

## Build from source

```powershell
dotnet publish KiCad-MCP-NET -c Release -r win-x64 -o publish
```

This produces one self-contained file, `publish\KiCad-MCP-NET.exe`. Releases are built for Windows only, so
on Linux or macOS, build it yourself with `-r linux-x64`, `-r linux-arm64` or `-r osx-arm64`; the result is
`publish/KiCad-MCP-NET`.

To run the unit tests, which need no KiCad installation:

```powershell
dotnet test KiCad-MCP-NET.slnx
```

## Add it to an MCP client

**Claude Code**

```powershell
claude mcp add kicad -- "C:\path\to\publish\KiCad-MCP-NET.exe"
```

**Claude Desktop** (`claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "kicad": {
      "command": "C:\\path\\to\\publish\\KiCad-MCP-NET.exe"
    }
  }
}
```

The server talks MCP over stdio. Its logs go to stderr.

## Configuration

Settings are stored in `~/kicad-mcp-net/config.json`, for example
`C:\Users\<you>\kicad-mcp-net\config.json`. The file is created on first run with detected values. You can
edit it by hand, or ask the assistant to use `kicad_set_config`. The server re-reads the file on every
call, so changes take effect without a restart.

`kicadExe`, `kicadCli` and `nngLibrary` can only be changed by editing the file. The server runs or loads
those files, so the assistant is not allowed to change them.

```json
{
  "kicadExe": "C:\\Program Files\\KiCad\\10.0\\bin\\kicad.exe",
  "kicadCli": null,
  "nngLibrary": null,
  "projectsFolders": [ "C:\\Users\\<you>\\Documents\\KiCad\\10.0\\projects" ],
  "autoLaunch": true,
  "launchTimeoutSeconds": 90,
  "apiSocket": null,
  "fabOutputFolder": "fab"
}
```

| Setting | Meaning |
|---|---|
| `kicadExe` | Path to `kicad.exe`. `kicad-cli`, `pcbnew` and `nng.dll` are found next to it. If null or missing, the newest install under Program Files is used. On Linux it can also be a Flatpak or Snap launcher (see [Linux](#linux-native-flatpak-and-snap)). |
| `kicadCli` | Path to `kicad-cli`, if it is not next to `kicadExe`. |
| `nngLibrary` | Path to the NNG library the board tools use to talk to KiCad, if it is not found automatically. If null, the server looks next to `kicadExe`, in `KiCad.app/Contents/Frameworks` on macOS, and in the system library folders (such as `/usr/lib/x86_64-linux-gnu`, where Linux packages of KiCad get `libnng.so.1`). `kicad_get_config` shows the library found, or every place it looked. |
| `projectsFolders` | Folders searched, including subfolders, when a project is given by name (e.g. `"my_board"`). Tools also accept a full path to a project folder, `.kicad_pro`, `.kicad_pcb` or `.kicad_sch`. |
| `autoLaunch` | When a board tool needs KiCad and no KiCad is running, open the project's board in the PCB editor. |
| `launchTimeoutSeconds` | How long to wait for a launched KiCad to answer. |
| `apiSocket` | KiCad API socket URL. If null, the server uses `KICAD_API_SOCKET`, then KiCad's default (`ipc://%TEMP%\kicad\api.sock`). `kicad_set_config` only accepts local `ipc://` URLs. |
| `fabOutputFolder` | Where fabrication outputs go: relative to the project folder, or an absolute path. |

To keep the config somewhere else, for example for testing, set the `KICAD_MCP_NET_HOME` environment variable.

## Tools

### Setup

| Tool | What it does |
|---|---|
| `kicad_get_config` | Shows the settings, the resolved KiCad paths, and whether KiCad is running and its API answers. |
| `kicad_set_config` | Changes settings: projects folders (replace, add or remove), auto-launch, timeouts, API socket, output folder. Not the KiCad executable or NNG library paths: edit `config.json` for those. |
| `kicad_list_projects` | Lists the projects in the projects folders, newest first, with their design variants. |
| `kicad_launch` | Starts KiCad on a project, by default with its board in the PCB editor, and waits for the API. |
| `kicad_enable_api_server` | Turns on KiCad's "Enable KiCad API" setting while KiCad is closed, and keeps a backup of the settings file. |

### Checks and manufacturing outputs

These tools use `kicad-cli` and work on the **saved** files, with or without KiCad open.

| Tool | What it does |
|---|---|
| `kicad_run_drc` | Runs a design rules check, with schematic parity by default. Returns counts by severity and type, plus the violations (errors first) with their positions. |
| `kicad_run_erc` | Runs an electrical rules check on all sheets, returned the same way. |
| `kicad_export_fab_outputs` | Writes Gerbers and Excellon drill files, plus a zip ready to upload. Can also write a pick-and-place CSV, a grouped BOM CSV, a STEP model and a schematic PDF, and supports KiCad 10 design variants. An unknown variant or layer name is an error, and other kicad-cli warnings are returned with the result. |
| `kicad_list_jobsets` | Lists the project's jobsets, in its folder and subfolders, without running them: each output (folder or zip archive), where its files go, and the jobs it receives. |
| `kicad_run_jobset` | Runs a `.kicad_jobset` saved in the project, or only one of its outputs (by id or saved description). Returns each output's folder or archive and the files written there. An unknown output is reported before anything runs. |

By default, Gerber layers and options come from the board's own Plot dialog settings. Pass `layers` to
override them.

### Schematic

KiCad 10's API has no schematic commands, so these tools work on the files:

- **Queries** read KiCad's own netlist export, so net names and connectivity match what the editor shows.
- **Edits** change the `.kicad_sch` files directly. Only the affected property lines change, and the rest of the file is left exactly as KiCad wrote it.

| Tool | What it does |
|---|---|
| `kicad_list_components` | Lists components with value, footprint, symbol, sheet, DNP/BOM flags and all fields. Can filter by text or wildcard (`C*`), or show only parts missing a field (e.g. `missingField: "MPN"`). |
| `kicad_get_connectivity` | Given a reference, lists every pin with its net and what else is on that net. Given a net name (partial names match), lists every pin on it. |
| `kicad_set_symbol_field` | Sets or adds a field on the given references, on all units and sheets. New fields are hidden unless `visible` is set. Use `dryRun` to preview. Refuses while the schematic is open in KiCad. For a sheet used more than once, the result lists the other references that share the change. |

### Board (live, through KiCad's API)

These tools act on the board **open in KiCad's PCB editor**, including unsaved changes. If KiCad is not
running and `autoLaunch` is on, the project's board is opened first.

| Tool | What it does |
|---|---|
| `kicad_get_board_summary` | Returns board size (from Edge.Cuts), copper and enabled layers, and counts of footprints (front, back, locked, DNP), nets, tracks (and their total length), vias and zones. |
| `kicad_list_footprints` | Lists footprints with reference, value, library footprint, position (mm), rotation and side. Can filter by text, wildcard or side. |
| `kicad_move_footprint` | Moves a footprint to an absolute position (`x`/`y`) or by an offset (`dx`/`dy`), and can set the angle (`rotation`) or turn it (`rotateBy`). Each call is one undo step in KiCad. Locked parts are refused unless `ignoreLock` is set. |
| `kicad_save_board` | Saves the open board. |

Coordinates are in mm, in KiCad's coordinate system, where y grows downward.

## Example prompts

- "Run DRC on USB_UPS_Raspberry and explain the errors."
- "Which components are missing an MPN?"
- "What's connected to U2's EN pin?"
- "Set Manufacturer to Texas Instruments on U2, U3 and U4."
- "Move J1 2 mm to the left and rotate it 90°, then save."
- "Make the fab package with a BOM and pick-and-place file."

## How it compares

| | KiCad-MCP-NET | [mixelpixx/KiCAD-MCP-Server](https://github.com/mixelpixx/KiCAD-MCP-Server) | [oaslananka/kicad-mcp-pro](https://github.com/oaslananka/kicad-mcp-pro) |
|---|---|---|---|
| **Runtime** | One self-contained .NET 11 executable (released for Windows; build it for Linux or macOS) | Node.js 18+ and Python 3.9+ | Python, installed with `uv` |
| **Licence** | MIT | MIT | AGPL-3.0 |
| **Platforms** | Windows and Linux tested (Linux: KiCad's package and the Flathub Flatpak); Snap supported but untested (it still has KiCad 9); macOS untested | Windows, Linux, macOS | Windows, Linux, macOS |
| **How it works with KiCad** | `kicad-cli`, line-preserving `.kicad_sch` edits, and KiCad 10's IPC API (protobuf over NNG) | Python SWIG, plus experimental IPC and S-expression edits | CLI and file workflows, a dashboard, read-only IPC preview |
| **Focus** | A focused companion: DRC/ERC, fab outputs and jobsets, netlist queries, batch field edits, live footprint moves with undo | Broad authoring: schematic, symbol and footprint generation, Freerouting, JLCPCB parts lookup | Controlled review, DFM checks, gated release workflows |

- **Choose KiCad-MCP-NET** for no runtime dependencies, schematic edits that keep Git diffs small, and KiCad
  10's live API, including on Linux with the Flatpak, without a large tool surface.
- **Choose mixelpixx/KiCAD-MCP-Server** for generating schematics and PCBs, auto-routing with Freerouting,
  or parts-catalogue workflows.
- **Choose oaslananka/kicad-mcp-pro** for profile-gated reviews, a local dashboard, or formal release gates.

The other projects' details are from their READMEs in December 2026; check them for current features.

## Known limitations

- **The board tools need the PCB editor.** If you start KiCad yourself, the PCB editor must be open: the
  KiCad 10 project manager cannot open it through the API. Auto-launch avoids this by opening the board in
  the PCB editor directly.
- **Schematic edits need the schematic closed.** KiCad would otherwise overwrite them on its next save. The
  server checks KiCad's lock files (`~name.kicad_sch.lck`) and refuses to edit an open schematic. A lock
  left behind by a KiCad crash has to be deleted by hand.
- **Sheets used more than once share their field values.** KiCad keeps one copy of the symbols of a
  sheet used several times, so setting a field on `U201` also sets it on `U301`. The result of
  `kicad_set_symbol_field` lists these references under `sharedWith`.
- **Changing the Reference field is not supported.** Use KiCad's annotation instead.
- **On Windows, only the first KiCad window serves the API.** KiCad 10 checks for its API socket as a file,
  which a Windows named pipe never is, so a second KiCad instance runs without an API. When KiCad is
  already running, the server will not start another instance for a different board; open that board in
  the running KiCad, or close KiCad and let the server open it.
- **Tracks do not follow a moved footprint.** `kicad_move_footprint` moves the footprint only, like
  setting its position in KiCad's properties dialog. Moving a routed part leaves its tracks behind, and
  KiCad may change the nets of nearby tracks. Run DRC after moving routed parts.
- **Some footprint contents cannot be moved.** KiCad's API rebuilds a moved footprint from what the server
  sends, so the server refuses what it cannot send back intact:
  - footprints that contain a dimension;
  - footprints with a bordered text box, because the API does not carry the border's line width and style;
  - text boxes and rounded rectangles at angles that are not multiples of 90°.

  Rectangles turned to such an angle become polygons, as they do in KiCad.
- **macOS has not been tested.** See [Help wanted](#help-wanted-macos-and-linux).
- **The Snap only works for the kicad-cli tools, and has KiCad 9.** See
  [Linux](#linux-native-flatpak-and-snap).

## Linux: native, Flatpak and Snap

The server finds KiCad on Linux in this order: `/usr/bin/kicad`, `/usr/local/bin/kicad`, `kicad` on `PATH`,
the Flatpak, then the Snap. To use a particular one, set `kicadExe` to its launcher:

| Install | `kicadExe` | kicad-cli tools | Board tools | Tested |
|---|---|---|---|---|
| Distribution or KiCad's own package (e.g. `ppa:kicad/kicad-10.0-releases`) | `/usr/bin/kicad` | Yes | Yes | KiCad 10.0.9, Ubuntu 24.04 |
| Flatpak from Flathub (`org.kicad.KiCad`) | `/var/lib/flatpak/exports/bin/org.kicad.KiCad`, or `~/.local/share/flatpak/exports/bin/org.kicad.KiCad` for `flatpak install --user` | Yes | Yes | KiCad 10.0.9, Ubuntu 24.04 |
| Snap (`kicad`) | `/snap/bin/kicad` | Expected to work once the Snap has KiCad 10 | No | Not tested: the Snap still has KiCad 9 |

Every tool was tested with both the package and the Flatpak, on a copy of a real project, under WSL 2 on
Windows 11. What differs with a sandboxed KiCad:

- **Projects must be where the sandbox can see them.** The Flatpak can use your home folder, `/media` and
  `/run/media`; the Snap your home folder (not hidden folders) and removable media. A project in `/tmp`, for
  example, does not work.
- **The server runs KiCad through the sandbox**, for example `flatpak run --command=kicad-cli org.kicad.KiCad`.
  `kicad_get_config` shows the commands in use. Its temporary files (netlists, reports) go in the app's own
  folder (`~/.var/app/org.kicad.KiCad/cache` or `~/snap/kicad/common`), because the sandbox has its own `/tmp`.
- **KiCad's settings** are in `~/.var/app/org.kicad.KiCad/config/kicad` for the Flatpak and
  `~/snap/kicad/current/.config/kicad` for the Snap, and `kicad_enable_api_server` changes those.
- **The board tools** connect to the Flatpak's API socket in `~/.var/app/org.kicad.KiCad/cache/tmp/kicad`,
  using the NNG library inside the Flatpak. A Snap gets a private `/tmp` that only root can open, so its
  socket is out of the server's reach.
- **The first start of a new install** shows KiCad's setup wizard, and the API does not answer until it is
  closed. Finish it once, and later launches start without it.

## Help wanted: macOS and Linux

KiCad-MCP-NET is tested on Windows and Linux (see [above](#linux-native-flatpak-and-snap)), but not on
**macOS**. If you use KiCad 10 on a Mac, or on a Linux setup not in the table (another distribution, an
Arm machine, KiCad built from source), please help by building it, trying it on a copy of one of your
projects, and reporting what works and what does not. Even a report that everything works is useful.

The most likely problems on macOS are in finding KiCad and in connecting to its API:

- **The NNG library.** The live board tools load the NNG library KiCad uses. The server looks next to the
  `kicad` program, in `KiCad.app/Contents/Frameworks`, and in Homebrew's library folders. If
  `kicad_get_config` does not find it, please report where it is; `nngLibrary` in `config.json` works around
  it meanwhile.
- **Finding KiCad.** The server looks in `/Applications/KiCad/KiCad.app` and on `PATH`.
- **The API socket** (`/tmp/kicad/api.sock`), starting KiCad, and the location of KiCad's settings
  (`~/Library/Preferences/kicad`).

[CONTRIBUTING.md](CONTRIBUTING.md#testing-on-macos-and-linux) explains how to build, what to try and how
to report it. Report results with the **Bug report** form under Issues, or send a pull request with a fix.

## How it works

```
MCP client ──stdio──► KiCad-MCP-NET ──► kicad-cli            (checks, exports, netlist)
                                     ──► .kicad_sch files     (field edits)
                                     ──► KiCad IPC API         (live board)
                                         protobuf over NNG, using KiCad's own nng.dll
```

| Path | Contents |
|---|---|
| `KiCad-MCP-NET/Tools/` | The MCP tools |
| `KiCad-MCP-NET/Config/` | Reading and writing `config.json` |
| `KiCad-MCP-NET/KiCad/` | Finding KiCad, resolving projects, running `kicad-cli`, launching KiCad |
| `KiCad-MCP-NET/Ipc/` | The NNG binding, the IPC API client and session, and the footprint move/rotate transform |
| `KiCad-MCP-NET/SExpr/` | A parser for KiCad's S-expression files that keeps source positions, so edits only replace the text that changes |
| `KiCad-MCP-NET/Schematic/` | Netlist reading and symbol field editing |
| `KiCad-MCP-NET/Proto/` | Hand-written `.proto` definitions for the part of KiCad's API the server uses, compiled to C# at build time |

### KiCad API definitions

The files in `KiCad-MCP-NET/Proto/` are this project's own. They describe only the messages and fields the
server uses. Two things must match KiCad exactly:

- **Package names**, because they form the protobuf `Any` type URLs.
- **Field numbers**, because they are the wire format.

Fields not listed are kept as unknown fields when a message is parsed, and sent back unchanged. That is
what lets the server update a footprint without describing every one of its properties.

To use another part of the API, add the messages or fields you need. Take their names and numbers from
KiCad's own definitions, which are in `api/proto` on the `10.0` branch of the
[KiCad source](https://gitlab.com/kicad/code/kicad).

**Moving footprints:** when KiCad applies an updated footprint, it rebuilds all of its pads, graphics and
texts from the message, at the absolute coordinates the message holds. `Ipc/FootprintTransform.cs`
therefore moves and rotates every child item itself, as KiCad's own rotate does. It refuses footprints
that contain item types it cannot transform, such as dimensions.

## Licence

[MIT License](LICENSE). The program, including its `.proto` definitions, is this project's own work.
