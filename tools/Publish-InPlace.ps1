# Publishes one project to a fixed place, also while the program there is running. Called by Deploy-Mcp.ps1;
# returns how many files were in use.
#
# A file in use cannot be overwritten on Windows, but it can be renamed. So the project is published to a
# staging folder first, and a file that cannot be overwritten is renamed out of the way (*.old-<time>)
# before the new one is copied in. A running program keeps its old files; the next start runs the new
# build. Old files are deleted on a later deploy once nothing holds them.

param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Destination
)

$ErrorActionPreference = 'Stop'
$rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$staging = Join-Path ([System.IO.Path]::GetTempPath()) "ripresa-staging-$PID-$([guid]::NewGuid().ToString('N'))"

try {
    dotnet publish $Project -c Release -r $rid --no-self-contained -o $staging --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $Project" }

    New-Item -ItemType Directory $Destination -Force | Out-Null
    Get-ChildItem $Destination -Recurse -File -Filter '*.old-*' | ForEach-Object {
        try { Remove-Item -LiteralPath $_.FullName -Force } catch { } # still held by a running program: next time
    }

    $stamp = Get-Date -Format 'yyyyMMddHHmmssfff'
    $moved = 0
    foreach ($file in Get-ChildItem $staging -Recurse -File) {
        $relative = [System.IO.Path]::GetRelativePath($staging, $file.FullName)
        $target = Join-Path $Destination $relative
        New-Item -ItemType Directory (Split-Path $target) -Force | Out-Null
        try {
            Copy-Item -LiteralPath $file.FullName $target -Force
        }
        catch [System.IO.IOException] {
            Rename-Item -LiteralPath $target "$(Split-Path $target -Leaf).old-$stamp"
            Copy-Item -LiteralPath $file.FullName $target -Force
            $moved++
        }
    }
    $moved
}
finally {
    if (Test-Path $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
