param(
    [ValidateSet('build', 'run', 'test')]
    [string]$Action = 'build'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Push-Location $projectRoot
try {
    $localDotnet = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
    $dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet -ErrorAction Stop).Source }
    $env:DOTNET_ROOT = Split-Path $dotnetCommand -Parent
    $env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/cli-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    & $dotnetCommand restore DesktopAgent.slnx --configfile NuGet.Config
    if ($LASTEXITCODE -ne 0) { throw "SDK/restore failed (exit $LASTEXITCODE). See README.md." }
    & $dotnetCommand build DesktopAgent.slnx -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)." }
    if ($Action -eq 'run') {
        # Use the apphost EXE so the Windows DPI manifest is applied.
        & ./src/DesktopAgent/bin/Release/net10.0-windows/DesktopAgent.exe
    } elseif ($Action -eq 'test') {
        & ./tests/DesktopAgent.SmokeTests/bin/Release/net10.0-windows/DesktopAgent.SmokeTests.exe
        if ($LASTEXITCODE -ne 0) { throw "Smoke test failed (exit $LASTEXITCODE)." }
    }
} finally {
    Pop-Location
}
