# Contributing

Thanks for your interest in improving KiCad-MCP-NET.

## Before you start

- Install KiCad 10 (10.0.7 or newer) and the .NET 11 SDK.
- Windows is the tested platform. The code has paths for macOS and Linux that have not been tried yet; reports and fixes for them are welcome.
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

`KiCad-MCP-NET.Tests` holds unit tests that need no KiCad installation. They cover the footprint transform, the S-expression parser, the schematic field editor, the netlist parser, project lookup and the configuration. CI runs them on every push and pull request.

```powershell
dotnet test KiCad-MCP-NET.slnx
```

- Add or update tests for any change to these areas. A change to code that writes KiCad files should come with a test that the rest of the file is left exactly as it was.
- Test files go in `KiCad-MCP-NET.Tests/Fixtures/`. Write them for the tests, keep them small, and check that KiCad opens them (for example with `kicad-cli`). Do not copy KiCad's demo projects or other people's designs into the repository.

### Testing with KiCad

The API and `kicad-cli` paths need a real KiCad 10 installation and are tested by hand:

- Run the Debug build and the Release build.
- Start the server and verify MCP tool discovery.
- Exercise the changed tools on **copies** of projects, for example KiCad's demo projects; never on the only copy of a real design.
- For board and schematic changes, compare the files before and after, and run DRC and ERC on the result.
- Verify the published single-file executable with `dotnet publish KiCad-MCP-NET/KiCad-MCP-NET.csproj -c Release -r win-x64`.

Do not submit machine-specific paths, real customer designs, credentials, licence data, or personal information.
