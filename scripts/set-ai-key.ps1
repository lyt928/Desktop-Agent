$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$relayExe = Join-Path $projectRoot 'src/DesktopAgent.AiRelay/bin/Release/net10.0-windows10.0.19041.0/DesktopAgent.AiRelay.exe'
if (-not (Test-Path -LiteralPath $relayExe)) { throw 'Build the project first: ./scripts/dev.ps1 build' }
$localRuntime = Join-Path $projectRoot '.tools/dotnet'
if (Test-Path -LiteralPath $localRuntime) { $env:DOTNET_ROOT = $localRuntime }
& $relayExe configure-key
if ($LASTEXITCODE -ne 0) { throw 'Key setup cancelled or failed. No API request was sent.' }
