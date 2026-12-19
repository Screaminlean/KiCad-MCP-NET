# Privacy

This page describes the data handling of the KiCad-MCP-NET server. It does not cover the separate MCP client, AI provider, KiCad, the operating system, or other software used with it. Review their privacy terms and settings before using confidential or regulated data.

## Where processing happens

The server runs on the machine where it is launched. It communicates with its MCP client over standard input and output, with KiCad through KiCad's local IPC socket (a named pipe on Windows), and with `kicad-cli` by running it as a local process. Projects must be accessible to the server's user account, including projects on any accessible network or synchronized drives.

The project source does not include a telemetry feature or any network upload of design data. This is not a guarantee about the behaviour of dependencies, KiCad, the operating system, the MCP client, or an AI provider.

## Information sent to the MCP client

The server returns tool results to the connected client. Depending on the tools used, these may include:

- Project names and paths, and the configured KiCad and projects-folder paths.
- Component references, values, footprints, symbols and all symbol fields, such as part numbers and manufacturers.
- Net names and connectivity, footprint positions, and board size, layers and statistics.
- DRC and ERC violations with their positions, and messages from `kicad-cli`.
- Lists of the manufacturing files written, and error messages that may contain paths or other details.

A client can display, store, or forward prompts, tool arguments, and tool results to an AI service or other connected systems. Whether that information leaves the machine, how long it is retained, and whether it is used for model training depend on the client and provider configuration and policies. The server cannot control those practices. Local processing does **not** mean that design information stays on the machine.

## Local files and logs

- The server keeps its settings in `~/kicad-mcp-net/config.json` (or the folder named by `KICAD_MCP_NET_HOME`). It creates the file on first start with the detected KiCad paths.
- `kicad_enable_api_server` edits KiCad's `kicad_common.json` and leaves a backup next to it (`kicad_common.json.kicad-mcp-net.bak`).
- `kicad_set_symbol_field` edits `.kicad_sch` files in place. `kicad_move_footprint` changes the board open in KiCad, and `kicad_save_board` saves it.
- Manufacturing tools and jobsets write Gerbers, drill files, zips, BOMs, position files, STEP models and PDFs to the project's output folder or the folder given. They stay there until you remove them.
- DRC, ERC, netlist and Gerber exports use temporary files and folders named `kicad-mcp-net-*` in the system temporary directory. The server deletes them after use, but they may remain if deletion fails or the process is interrupted.
- The server keeps the parsed netlist of each schematic in memory while it runs; it does not write it to disk.
- KiCad, `kicad-cli`, the operating system, the MCP client, or an AI provider may create their own caches, temporary files, backups, lock files, or logs.
- The server writes diagnostic logs to standard error. Error messages can include file paths and `kicad-cli` output. The MCP client or its host may capture and retain these logs and tool results.

## Reducing exposure

- Use only trusted MCP clients and review the AI provider's data handling, retention, and training settings. Do not assume a cloud-connected assistant is private or offline.
- Share only the projects necessary for the task; inspect tool approvals, output paths, and responses before proceeding. Use copies for sensitive or important designs.
- Limit the server's account permissions and access to folders, network shares, and synchronized drives as appropriate. Review and manage local outputs, logs, temporary files, and backups according to your organization's policies.
- For sensitive work, confirm that your chosen client, model, infrastructure, and configuration meet your confidentiality and compliance requirements before using them.

For the server's security boundaries and vulnerability reporting instructions, see [SECURITY.md](SECURITY.md).
