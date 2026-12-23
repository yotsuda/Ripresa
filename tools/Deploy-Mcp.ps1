# Publishes the Ripresa MCP server (Ripresa.Mcp) to a fixed place, so an MCP client can be pointed at it
# once and keep using it across rebuilds of the repository.
#
# Usage: pwsh tools/Deploy-Mcp.ps1 [-Destination <dir>]
#   default destination: %LOCALAPPDATA%\Ripresa\mcp
# Register it once with Claude Code (user scope):
#   claude mcp add --scope user ripresa -- "<destination>\Ripresa.Mcp.exe"
#
# The server may be running while this deploys: see Publish-InPlace.ps1.

param([string]$Destination = (Join-Path $env:LOCALAPPDATA 'Ripresa\mcp'))

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\Ripresa.Mcp\Ripresa.Mcp.csproj' | Resolve-Path
$moved = & (Join-Path $PSScriptRoot 'Publish-InPlace.ps1') -Project $project -Destination $Destination

$exe = Join-Path $Destination 'Ripresa.Mcp.exe'
Write-Host "Deployed: $exe"
if ($moved -gt 0) { Write-Host "$moved file(s) were in use and were renamed aside: reconnect the server (/mcp in Claude Code) to run the new build." }
Write-Host "Register once:  claude mcp add --scope user ripresa -- `"$exe`""
