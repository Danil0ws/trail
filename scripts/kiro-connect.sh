#!/bin/sh
# Register Trail's MCP server (`trail mcp`) in the current project's Kiro
# workspace configuration: .kiro/settings/mcp.json
# Refuses to overwrite an existing file; merge by hand in that case.
set -eu

target_dir=".kiro/settings"
target="$target_dir/mcp.json"

if [ -e "$target" ]; then
  echo "$target already exists; add the trail server to it by hand:" >&2
  echo '  "trail": { "command": "trail", "args": ["mcp"], "disabled": false, "autoApprove": [] }' >&2
  exit 1
fi

if ! command -v trail >/dev/null 2>&1; then
  echo "warning: 'trail' is not on PATH yet; install the Trail CLI first." >&2
  echo "The config will still be written so Kiro picks it up once installed." >&2
fi

mkdir -p "$target_dir"
cat > "$target" <<'JSON'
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
JSON

echo "Wrote $target"
echo "Open the MCP servers panel in Kiro and confirm 'trail' connects."
echo "Keep autoApprove empty until you know which read-only tools you trust."
