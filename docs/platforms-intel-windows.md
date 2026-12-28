# Platform support in this fork: macOS Intel and Windows

Honest matrix. "Desktop" is the Trail Desktop GUI app; "CLI/MCP" is the
headless `trail` command and `trail mcp` stdio server that agents such as
Kiro connect to.

| Platform | Desktop app | CLI/MCP | Status |
| --- | --- | --- | --- |
| macOS Apple Silicon 26.3+ | Yes | Yes | Upstream |
| Windows x64 | No | Yes | Upstream since 0.6.0 |
| Linux x86_64 | No | Yes | Upstream since 0.6.0 |
| macOS Intel (15.x) | No | Yes | **This fork, CI-built** |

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

The fork workflow `.github/workflows/fork-platforms.yml` builds this on
the `macos-15-intel` runner with `MACOSX_DEPLOYMENT_TARGET=15.0`, packages
`trail-macos-x86_64.tar.gz` with a SHA-256 file, and smoke-tests
`--version`, the MCP catalog and daemon start/stop from the unpacked
archive. Download the workflow artifact, verify the checksum, unpack,
and point Kiro at the unpacked `trail` binary (see [kiro.md](kiro.md)).

## What this fork will not do

- No GUI port to Intel/Windows. The desktop app stays macOS Apple Silicon.
- No bundled third-party binaries. Optional tools (Maestro) are installed
  by the user from their official source.
