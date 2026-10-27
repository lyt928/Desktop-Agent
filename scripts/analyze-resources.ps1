param(
    [ValidateSet('analyze', 'check', 'train', 'compare')]
    [string]$Action = 'analyze',
    [string]$Database = '',
    [string]$OutputDirectory = '',
    [string]$DatasetDirectory = '',
    [string]$FutureDatabase = ''
)
$ErrorActionPreference = 'Stop'
if ($Action -in @('train', 'compare') -and (!$DatasetDirectory -or $Database)) {
    throw 'Training/comparison requires DatasetDirectory and cannot use Database.'
}
if ($Action -notin @('train', 'compare') -and $DatasetDirectory) { throw 'DatasetDirectory is only for training/comparison.' }
if ($Action -ne 'compare' -and $FutureDatabase) { throw 'FutureDatabase is only for chronological comparison.' }
if ($Action -eq 'check' -and ($Database -or $OutputDirectory)) {
    throw 'The check action uses isolated synthetic data; omit Database and OutputDirectory.'
}
$projectRoot = Split-Path $PSScriptRoot -Parent
# Resolve caller-supplied relative paths before entering the repository directory.
if ($Database) { $Database = [System.IO.Path]::GetFullPath($Database) }
if ($OutputDirectory) { $OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory) }
if ($DatasetDirectory) { $DatasetDirectory = [System.IO.Path]::GetFullPath($DatasetDirectory) }
if ($FutureDatabase) { $FutureDatabase = [System.IO.Path]::GetFullPath($FutureDatabase) }
Push-Location $projectRoot
try {
    $localDotnet = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
    $dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet -ErrorAction Stop).Source }
    $env:DOTNET_ROOT = Split-Path $dotnetCommand -Parent
    $env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/cli-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $project = if ($Action -eq 'check') {
        'tests/DesktopAgent.ResourceAnalysisTests/DesktopAgent.ResourceAnalysisTests.csproj'
    } else {
        'tools/DesktopAgent.ResourceAnalysis/DesktopAgent.ResourceAnalysis.csproj'
    }
    & $dotnetCommand restore $project --configfile NuGet.Config --ignore-failed-sources
    if ($LASTEXITCODE -ne 0) { throw "Resource analysis restore failed (exit $LASTEXITCODE)." }
    & $dotnetCommand build $project -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Resource analysis build failed (exit $LASTEXITCODE)." }
    $runArguments = @('run', '--project', $project, '-c', 'Release', '--no-build', '--no-restore', '--')
    if ($Action -eq 'analyze') {
        if ($Database) { $runArguments += @('--database', $Database) }
        if ($OutputDirectory) { $runArguments += @('--output', $OutputDirectory) }
    } elseif ($Action -eq 'train') {
        $runArguments += @('--train', $DatasetDirectory)
        if ($OutputDirectory) { $runArguments += @('--output', $OutputDirectory) }
    } elseif ($Action -eq 'compare') {
        $runArguments += @('--compare-change', $DatasetDirectory)
        if ($FutureDatabase) { $runArguments += @('--future-database', $FutureDatabase) }
        if ($OutputDirectory) { $runArguments += @('--output', $OutputDirectory) }
    }
    & $dotnetCommand @runArguments
    if ($LASTEXITCODE -ne 0) { throw "Resource analysis failed (exit $LASTEXITCODE)." }
} finally {
    Pop-Location
}
