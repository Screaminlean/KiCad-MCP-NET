# Contributing

Thanks for your interest in improving KiCad-MCP-NET.

## Issues

Report bugs and suggest features with the forms under the repository's **Issues** tab. For a larger change, open an issue before starting work, so the approach can be agreed first. Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## Before you start

- Install KiCad 10 (10.0.7 or newer) and the .NET 11 SDK.
- Windows is the only tested platform. **Help is wanted to build and test on macOS and Linux**: see [Testing on macOS and Linux](#testing-on-macos-and-linux).
- Do not commit `bin/`, `obj/`, `.vs/`, publish output, or local Visual Studio settings.

## Development

```powershell
dotnet restore KiCad-MCP-NET/KiCad-MCP-NET.csproj
dotnet build KiCad-MCP-NET/KiCad-MCP-NET.csproj
dotnet run --project KiCad-MCP-NET/KiCad-MCP-NET.csproj --no-build
```

The server communicates over MCP stdio. Do not write normal output to `stdout`; log through `ILogger`, which is configured to write to standard error.

To keep test runs away from your own settings, point the server and KiCad at separate folders:

- `KICAD_MCP_NET_HOME` moves the server's config folder (default `~/kicad-mcp-net`).
- `KICAD_CONFIG_HOME` moves KiCad's settings folder, for testing `kicad_enable_api_server`.

## Adding or changing MCP tools

1. Add the tool to the appropriate class under `KiCad-MCP-NET/Tools/`.
2. Apply `[McpServerTool(Name = "kicad_...", ...)]` and `[Description(...)]` attributes. Set `ReadOnly`, `Idempotent` and `Destructive` to match what the tool does.
3. Wrap the body in `ToolJson.Run(...)`. Throw `InvalidOperationException` with a message written for the user; `ToolJson.Run` passes it to the client as an MCP error.
4. Use millimetres and degrees in tool arguments and results. KiCad's API uses nanometres.
5. Resolve projects with `ProjectLocator`, and use `KiCadSession` for anything that needs the running KiCad.
6. Update `README.md` and `CHANGELOG.md` for user-visible behaviour.

## KiCad API guidance

- The `.proto` files under `KiCad-MCP-NET/Proto/` are this project's own, hand-written, MIT-licensed subset of KiCad's IPC API. Do not copy KiCad's `.proto` files into the repository: they are GPL. Write the messages you need, keeping KiCad's package names and field numbers, and note the KiCad version that added any field you rely on.
- KiCad rebuilds a footprint from the message it receives, so `kicad_move_footprint` must transform and send back every child item (see `Ipc/FootprintTransform.cs`). Refuse item types that cannot be sent back intact rather than lose data.
- Schematic edits go through `SExpr/SNode.cs` and splice only the changed text, leaving the rest of the file as KiCad wrote it. Keep that property.
- Do not change files that KiCad has open: check KiCad's lock files (`~name.ext.lck`).

## Validation

### Unit tests

`KiCad-MCP-NET.Tests` holds unit tests that need no KiCad installation. They cover the footprint transform, the S-expression parser, the schematic field editor, the netlist parser and cache, jobsets, project lookup and the configuration. CI runs them on Windows, Linux and macOS for every push and pull request.

```powershell
dotnet test KiCad-MCP-NET.slnx
```

- Add or update tests for any change to these areas. A change to code that writes KiCad files should come with a test that the rest of the file is left exactly as it was.
- Tests must pass on all three platforms. For behaviour that really differs by platform, such as file locking, use `[WindowsFact("reason")]` or `[UnixFact("reason")]` from `TestSupport.cs`, which skip the test elsewhere and report why.
- Test files go in `KiCad-MCP-NET.Tests/Fixtures/`. Write them for the tests, keep them small, and check that KiCad opens them (for example with `kicad-cli`). Do not copy KiCad's demo projects or other people's designs into the repository.

### Testing with KiCad

The API and `kicad-cli` paths need a real KiCad 10 installation and are tested by hand:

- Run the Debug build and the Release build.
- Start the server and verify MCP tool discovery.
- Exercise the changed tools on **copies** of projects, for example KiCad's demo projects; never on the only copy of a real design.
- For board and schematic changes, compare the files before and after, and run DRC and ERC on the result.
- Verify the published single-file executable with `dotnet publish KiCad-MCP-NET/KiCad-MCP-NET.csproj -c Release -r win-x64`.

Do not submit machine-specific paths, real customer designs, credentials, licence data, or personal information.

## Testing on macOS and Linux

The server has been tested with KiCad on Windows, and on Linux (Ubuntu 24.04, with KiCad's own package and
with the Flatpak; see the README's Linux section). CI runs the unit tests on Windows, Linux and macOS, but
they do not use KiCad. Nobody has tried it with KiCad on macOS yet, nor on other Linux setups. If you use
KiCad 10 on one of those, a test run is one of the most useful contributions you can make.

### Build

Install the .NET 11 SDK and KiCad 10 (10.0.7 or newer), then run:

```bash
dotnet test KiCad-MCP-NET.slnx
dotnet publish KiCad-MCP-NET -c Release -r <rid> -o publish
```

Use the runtime identifier for your machine: `linux-x64`, `linux-arm64`, `osx-arm64` (Apple silicon) or
`osx-x64` (Intel). The result is `publish/KiCad-MCP-NET`, which you can add to an MCP client as shown in
the README.

### What to try

Use a **copy** of a project, never the only copy of a real design. In order:

1. **Unit tests:** whether `dotnet test` passes. They need no KiCad, so a failure here is a portability problem
   in the code itself.
2. **`kicad_get_config`:** whether it finds KiCad, `kicad-cli` and KiCad's NNG library. Under
   `resolved.nngLibrary` it shows the library it found, or every place it looked. If it is not found, note where
   it actually is (for example with `find / -name "libnng*" 2>/dev/null`), set `nngLibrary` to that path in
   `config.json`, and carry on.
3. **kicad-cli tools:** `kicad_run_drc`, `kicad_run_erc`, `kicad_export_fab_outputs`, `kicad_list_components`
   and `kicad_get_connectivity`. These do not need KiCad's API.
4. **Schematic edits:** `kicad_set_symbol_field` with `dryRun`, then for real, on the copy.
5. **Starting KiCad:** `kicad_launch`, and a board tool with KiCad closed and `autoLaunch` on.
6. **Live board tools:** with the API turned on (`kicad_enable_api_server`, or KiCad's preferences),
   `kicad_get_board_summary`, `kicad_list_footprints`, then `kicad_move_footprint` and `kicad_save_board`.

Say how KiCad was installed: the official installer or app, a distribution package, Flatpak, Snap, or built from
source. Flatpak and Snap keep KiCad in a sandbox: `kicad_get_config` shows under `resolved` which kind of
install the server found (`kicadPackaging`) and the commands and paths it uses for it.

To try the Flatpak and the package side by side, set `kicadExe` in `config.json` to
`/var/lib/flatpak/exports/bin/org.kicad.KiCad` or `/usr/bin/kicad`. Keep the test project in your home folder,
where the Flatpak can see it.

### Reporting

Open a **Bug report** under Issues, with the operating system and version, the KiCad version and how it was
installed, the steps above that worked and the ones that failed, and the tool results and server log for the
failures. Remove personal paths before posting. A pull request with a fix is just as welcome. Add tests where the
fix can be tested without KiCad.

## Releasing

Releases are built by the `Release` workflow (`.github/workflows/release.yml`) when a version tag is pushed.

1. Set `<Var-Version>` in `KiCad-MCP-NET/KiCad-MCP-NET.csproj` to the new version (`major.minor.patch`).
2. In `CHANGELOG.md`, rename `## [Unreleased]` to `## [x.y.z] - YYYY-MM-DD` and add a new empty `## [Unreleased]` above it.
3. Commit, push, and wait for CI to pass.
4. Tag the commit and push the tag:

   ```powershell
   git tag v1.2.3
   git push origin v1.2.3
   ```

The workflow checks that the tag matches the project version and that the changelog has a section for it, runs the tests, publishes the self-contained `win-x64` executable, and creates a **draft** release. The draft has a zip of the executable with the README, LICENSE and CHANGELOG, plus a SHA-256 checksum and a build provenance attestation. The release notes come from the version's changelog section. Check the draft on GitHub, then publish it.

If the workflow fails, delete the tag (`git push --delete origin v1.2.3` and `git tag -d v1.2.3`), fix the problem, and tag again.
