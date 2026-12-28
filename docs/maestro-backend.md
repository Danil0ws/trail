# Optional Maestro backend

[Maestro](https://github.com/mobile-dev-inc/maestro) (Apache 2.0) drives
Android and iOS from declarative YAML flows. In this fork Maestro is an
**optional backend**: a separate program the user installs from its
official source, which Trail invokes as a subprocess. It is never
bundled, linked or required — Trail's native providers remain the
default, and everything works with Maestro absent.

## Why offer it

- YAML flows are a widely known format; teams with existing Maestro suites
  can run them through the same agent session (Kiro via `trail mcp`).
- It is a fallback driver on hosts where a native Trail provider is not
  available yet (for example, an Intel Mac or a Windows box driving
  Android).
- Deterministic replay: a flow the agent authored can be re-run in CI
  without AI, the same promise Trail Scenarios make natively.

## Invocation contract (design)

Configuration is environment-only, so no config file format changes:

| Variable | Meaning | Default |
| --- | --- | --- |
| `TRAIL_BACKEND` | `native` or `maestro` | `native` |
| `TRAIL_MAESTRO_BIN` | Path to the `maestro` executable | `maestro` on PATH |
| `TRAIL_MAESTRO_TIMEOUT_SECS` | Per-flow timeout | `600` |

Planned surface, mirroring existing Trail concepts:

- `trail maestro doctor` — report Maestro version, Java version (Maestro
  needs Java 17+), and visible devices; clear error when Maestro is not
  installed, with the official install pointer.
- `trail maestro run <flow.yaml> [--device <id>] [--env KEY=VALUE ...]` —
  run one flow, stream step results, exit non-zero on failure, and save
  screenshots/hierarchy artifacts next to Trail captures.
- MCP equivalents so Kiro can request a flow run and read the result in
  the same session as native tools.

Subprocess rules:

- Arguments are passed as an argv array, never through a shell string.
- Flow files are read from paths the user names; Trail does not fetch
  flows from the network.
- Environment passed to flows is explicit (`--env`), not the whole
  process environment, so secrets do not leak into flow scripts.
- A missing or too-old Maestro is a readable error, not a fallback that
  silently switches backends.

## Platform notes

- **macOS (Apple Silicon or Intel):** Maestro CLI installs via Homebrew
  tap or the official release zip; Java 17+ required. iOS flows need
  Xcode and a simulator runtime.
- **Windows:** Maestro is primarily a WSL2 story for Android; the release
  zip can also be unpacked and its `bin` added to PATH. iOS flows still
  need a Mac. Document which path was used when reporting results.
- **Linux:** official install script or release zip; Android only.

## Status

Design only. No daemon code in this fork calls Maestro yet. Implementation
order when it happens: `doctor` first (detection + versions), then `run`
for Android, then iOS, then the MCP surface, each with tests that fake
the `maestro` executable so CI needs no device.
