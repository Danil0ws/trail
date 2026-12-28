# Platform support in this fork: macOS Intel and Windows

Honest matrix. "Desktop" is the Trail Desktop GUI app; "CLI/MCP" is the
headless `trail` command and `trail mcp` stdio server that agents such as
Kiro connect to.

| Platform | Desktop app | CLI/MCP | Status |
| --- | --- | --- | --- |
| macOS Apple Silicon 26.3+ | Yes | Yes | Upstream |
| Windows x64 | No | Yes | Upstream since 0.6.0 |
| Linux x86_64 | No | Yes | Upstream since 0.6.0 |
| macOS Intel (e.g. 15.x) | No | Not yet | **Fork goal** |

## Windows

Nothing to port: upstream 0.6.0 ships the Rust CLI/MCP for Windows x64
with a PowerShell installer. In this fork, Windows work is documentation
and configuration:

- Install the CLI from the pinned upstream release; review the installer
  before running it.
- Register `trail mcp` in Kiro — see [kiro.md](kiro.md). If PATH lookup
  fails inside Kiro, use the full `trail.exe` path example.
- Android devices/emulators work from Windows. iOS work still needs a Mac
  (simulators are macOS-only); a Windows Kiro session can drive Android
  directly, or reach a Mac-hosted Trail through its remote pairing.

## macOS Intel

Trail Desktop cannot run on Intel: it requires Apple Silicon and
macOS 26.3+, and building it needs a newer SDK than Intel Macs on
macOS 15 provide. The realistic target is the headless CLI/MCP only:

- Build target: `x86_64-apple-darwin` for the Rust `trail`/`traild`
  binaries, packaged like the Linux/Windows CLI (no GUI, no Sparkle).
- Expected capability on an Intel Mac with macOS 15: Android
  emulator/device work and MCP serving. iOS Simulator capability depends
  on the Xcode version that macOS 15 can run and must be verified, not
  assumed.
- Release engineering needed: an Intel build job (Intel CI runner or
  cross-compile with verified linking), checksum-published archive, and a
  smoke test (`trail doctor`, `trail devices list`, one MCP session from
  Kiro) on real Intel hardware before claiming support.

Until that build exists and is smoke-tested, this fork does **not** claim
Intel support — it documents the plan and keeps Kiro configuration ready
so the same `mcp.json` works the day the binary lands.

## What this fork will not do

- No GUI port to Intel/Windows. The desktop app stays macOS Apple Silicon.
- No bundled third-party binaries. Optional tools (Maestro) are installed
  by the user from their official source.
