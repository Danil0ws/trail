# Register Trail's MCP server (`trail mcp`) in the current project's Kiro
# workspace configuration: .kiro\settings\mcp.json
# Refuses to overwrite an existing file; merge by hand in that case.
$ErrorActionPreference = 'Stop'

$targetDir = Join-Path '.kiro' 'settings'
$target = Join-Path $targetDir 'mcp.json'

if (Test-Path $target) {
    Write-Error "$target already exists; add the trail server to it by hand."
}

$trail = Get-Command trail -ErrorAction SilentlyContinue
if ($trail) {
    $command = $trail.Source
} else {
    Write-Warning "'trail' is not on PATH yet; install the Trail CLI first."
    Write-Warning "Writing the config with the default install path; fix it if yours differs."
    $command = Join-Path $env:LOCALAPPDATA 'Programs\Trail\trail.exe'
}

New-Item -ItemType Directory -Force -Path $targetDir | Out-Null

$config = [ordered]@{
    mcpServers = [ordered]@{
        trail = [ordered]@{
            command     = $command
            args        = @('mcp')
            disabled    = $false
            autoApprove = @()
        }
    }
}

$config | ConvertTo-Json -Depth 5 | Set-Content -Path $target -Encoding UTF8

Write-Host "Wrote $target"
Write-Host "Open the MCP servers panel in Kiro and confirm 'trail' connects."
Write-Host "Keep autoApprove empty until you know which read-only tools you trust."
