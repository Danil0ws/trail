# Using Trail from Kiro (MCP)

Trail exposes a local stdio MCP server: `trail mcp`. Kiro connects to local
MCP servers declared in JSON, so no Trail code change is needed — only
configuration. This page covers Kiro IDE and Kiro CLI on macOS (Apple
Silicon today; Intel once the fork build exists), Windows and Linux.

## 1. Install the Trail CLI/MCP

- **macOS Apple Silicon:** install Trail Desktop (Homebrew cask or DMG from
  the upstream releases). The app bundles the `trail` command.
- **Windows x64 / Linux x86_64:** use the upstream CLI installer from the
  latest release (PowerShell on Windows, shell on Linux). Review the
  installer script before running it and pin a version; see the upstream
  README installation details.
- **macOS Intel:** no official build yet. See
  [platforms-intel-windows.md](platforms-intel-windows.md).

Verify:

```sh
trail --version
trail doctor
trail devices list
```

## 2. Register the MCP server in Kiro

Kiro reads two files and merges them (workspace wins):

- Workspace: `.kiro/settings/mcp.json` in the project root
- User: `~/.kiro/settings/mcp.json`

Minimal workspace configuration (also in
[examples/kiro/mcp.json](../examples/kiro/mcp.json)):

```json
{
  "mcpServers": {
    "trail": {
      "command": "trail",
      "args": ["mcp"],
      "disabled": false,
      "autoApprove": []
    }
  }
}
```

Notes:

- `command` must resolve on the PATH Kiro inherits. On Windows, if `trail`
  is not found, use the full path to `trail.exe` — see
  [examples/kiro/mcp.windows.json](../examples/kiro/mcp.windows.json).
- Keep `autoApprove` empty at first. Trail tools can tap, type, install
  apps and read device logs; approve calls deliberately, then allowlist
  only the read-only tool names you actually use. Never use `"*"` for a
  server that can drive a physical phone.
- `disabledTools` can hide tools you never want the agent to see.
- `requestTimeout` (milliseconds) can be raised for long device flows.

Helper scripts in this fork create the workspace file without overwriting
an existing one:

```sh
scripts/kiro-connect.sh          # macOS / Linux
```

```powershell
.\scripts\kiro-connect.ps1       # Windows PowerShell
```

## 3. Check the connection

Open the MCP servers panel in Kiro IDE (or `/mcp` in Kiro CLI) and confirm
`trail` shows as connected with its tools listed. Then ask for something
observable, for example:

> List the connected devices and take a screenshot of the running app.

## 4. Safety

- The agent gets the same device controls you have. Do not connect Kiro to
  a phone with banking, messaging or production accounts signed in unless
  you accept that the agent can see and tap everything on screen.
- Trail never unlocks a device; unlock it yourself before a session.
- The optional network-inspection proxy installs a CA the device must
  trust. Remove that trust when you finish debugging.
