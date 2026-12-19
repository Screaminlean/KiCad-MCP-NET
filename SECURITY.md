# Security Policy

## Supported versions

Security fixes are applied to the latest project version. Older releases may not receive fixes.

## Reporting a vulnerability

Do not publish a suspected vulnerability in a public issue. Open a private security advisory in the repository's GitHub Security tab and include:

- The affected version or commit.
- A concise description and impact.
- Reproduction steps or a minimal example.
- Relevant logs, with credentials and machine-specific paths removed.

Please allow reasonable time for a fix and coordinated disclosure before public discussion.

## Security boundaries

The MCP server is a local desktop integration, not an authenticated network service. It talks to its MCP client over standard input and output, and to KiCad through KiCad's local IPC socket (a named pipe on Windows). It opens no network ports of its own. An MCP client with access to this server can ask it to:

- Start KiCad, the PCB editor and `kicad-cli` as the user running the server.
- Change the server's configuration (`~/kicad-mcp-net/config.json`): projects folders, auto-launch, timeouts, the API socket (local `ipc://` sockets only) and the output folder. The paths of the KiCad and `kicad-cli` executables are not exposed to clients: they are auto-detected or set by editing the file by hand, because the server runs those programs.
- Turn on KiCad's API server by editing KiCad's settings file (`kicad_common.json`) while KiCad is closed.
- Read KiCad projects at any path the account can reach, not only in the configured projects folders.
- Edit `.kicad_sch` files, move footprints on the board open in KiCad, and save that board.
- Write manufacturing outputs to any folder the account can write to, overwriting files of the same name.

KiCad's API server has no authentication: any local program running as the same user can connect to it while it is enabled. Turn it off in KiCad's preferences when you do not need it.

Only expose this server to MCP clients you trust, and review tool calls before approving them. Protect `config.json` like any file that names a program to run. Check board and schematic changes in KiCad, and run DRC and ERC, before ordering boards or releasing a design.

For details on data sent to MCP clients, possible AI-provider access, and local files and logs, see [PRIVACY.md](PRIVACY.md).
