# Builds the whole solution, runs the self-tests, builds the Ripresa VS Code extension with the language
# server inside it, and installs it into this machine's VS Code.
#
# Run it after changing the core, the language server or the extension (editors/vscode), then run
# "Developer: Reload Window" in the open VS Code windows. Open windows run the server from a copy in
# %TEMP%, so the reinstall can overwrite the installed one while they are open.
#
# Usage: pwsh tools/Package-And-Install.ps1 [-NoInstall]
#   -NoInstall  build and test, and make editors/vscode/ripresa.vsix; don't install it

param([switch]$NoInstall)

$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..' | Resolve-Path
$extension = Join-Path $root 'editors\vscode'

Push-Location $root
try {
    dotnet build Ripresa.slnx -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
    dotnet run --project tests\Ripresa.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'self-tests failed' }
}
finally {
    Pop-Location
}

Push-Location $extension
try {
    # The language server ships in server/: framework-dependent (.NET 8 must be installed), for this machine only.
    # The command line ships beside it (they share Ripresa.Core): the preview renders the video with it.
    if (Test-Path server) { Remove-Item server -Recurse -Force }
    $rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
    dotnet publish ..\..\src\Ripresa.LanguageServer\Ripresa.LanguageServer.csproj -c Release -r $rid --no-self-contained -o server --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    dotnet publish ..\..\src\Ripresa.Cli\Ripresa.Cli.csproj -c Release -r $rid --no-self-contained -o server --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed (cli)' }

    npm install --no-fund --no-audit
    if ($LASTEXITCODE -ne 0) { throw 'npm install failed' }
    npm run compile
    if ($LASTEXITCODE -ne 0) { throw 'npm run compile failed' }

    # The license and the notices go into the package with it, from the repository's root.
    foreach ($file in 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md') { Copy-Item (Join-Path $root $file) $extension -Force }

    # package.json names no repository yet: without this switch vsce stops to ask. Take it out when it does.
    $vsix = Join-Path $extension 'ripresa.vsix'
    npx --no vsce package -o $vsix --allow-missing-repository
    if ($LASTEXITCODE -ne 0) { throw 'vsce package failed' }
    Write-Host "Packaged: $vsix"

    if (-not $NoInstall) {
        code --install-extension $vsix --force
        if ($LASTEXITCODE -ne 0) { throw 'code --install-extension failed' }
        Write-Host 'Installed. Run "Developer: Reload Window" in the open VS Code windows.'
    }
}
finally {
    Pop-Location
}
