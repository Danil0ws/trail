# Fork notes — Danil0ws/trail

This is a fork of [ailtonvivaz/trail](https://github.com/ailtonvivaz/trail),
licensed under the Apache License 2.0. The upstream `LICENSE`, `NOTICE` and
third-party notices are preserved unchanged, and all upstream code remains
attributed to its original authors. Changes made in this fork are listed
below; anything not listed here is upstream work.

## Why this fork exists

1. **Kiro as a first-class MCP client.** Upstream documents Claude Code and
   Codex integration. Trail already exposes a local stdio MCP server
   (`trail mcp`), so Kiro only needs configuration, not new protocol code.
   See [docs/kiro.md](docs/kiro.md) and [examples/kiro/](examples/kiro/).
2. **macOS Intel and Windows.** Trail Desktop requires Apple Silicon and
   macOS 26.3+. The Rust CLI/MCP already ships for Linux x86_64 and
   Windows x64 (upstream 0.6.0). The missing piece is an Intel Mac
   (`x86_64-apple-darwin`) CLI/MCP build for headless use. See
   [docs/platforms-intel-windows.md](docs/platforms-intel-windows.md).
3. **Maestro as an optional backend.** Maestro (Apache 2.0) can drive
   Android and iOS from YAML flows. This fork treats it as an optional,
   separately installed program that Trail may invoke — never bundled,
   never linked. See [docs/maestro-backend.md](docs/maestro-backend.md).

## Status

- Kiro configuration, examples and connect scripts: **done** in this fork.
- Windows x64 CLI/MCP: **already upstream**; this fork documents the Kiro
  setup on Windows and keeps it tested at the configuration level.
- macOS Intel CLI/MCP build: **implemented in CI** (`macos-15-intel`
  runner, deployment target macOS 15.0, packaged `trail-macos-x86_64`
  archive with checksum + daemon/MCP smoke test in
  `.github/workflows/fork-platforms.yml`). The Desktop app still cannot
  run on Intel or macOS 15; only the headless CLI/MCP is targeted.
  iOS Simulator capability on an Intel Mac depends on its Xcode and is
  not claimed.
- Maestro backend: **optional external wrapper implemented**
  (`scripts/trail-maestro.py doctor|run`, argv-only, explicit env,
  unit-tested with a fake executable). Maestro is never bundled; the
  daemon/MCP native providers remain the default.

## Ground rules inherited from upstream

- Only permissive licenses inside Trail. Optional external programs are
  installed by the user from their official source; Trail only runs or
  talks to them.
- Product logic lives in the daemon; CLI, MCP and apps share behavior.
- Pin a version: upstream is 0.x and interfaces may change between
  releases.
