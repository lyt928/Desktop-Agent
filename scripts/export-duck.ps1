# art/character/duck.aseprite -> src/DesktopAgent/Assets/Character/duck.png + duck.json
# Aseprite executable: ASEPRITE environment variable (process, then user).
# Layers whose name starts with '참고' are not exported; other visible layers are merged.
# Aseprite cannot open non-ASCII absolute paths (repository path contains '바탕 화면'), so the
# script moves to the repository root and passes only relative paths.
# The sheet is exported into obj/duck-export first and copied into the app only when it passes
# the same basic checks the app makes (48x48 frames, an 'idle' tag), so an unfinished drawing
# never replaces a working sheet.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $aseprite = $env:ASEPRITE
    if (-not $aseprite) { $aseprite = [Environment]::GetEnvironmentVariable('ASEPRITE', 'User') }
    if (-not $aseprite -or -not (Test-Path -LiteralPath $aseprite)) {
        throw 'ASEPRITE 환경 변수에 Aseprite 실행 파일 경로를 지정하세요.'
    }
    $source = 'art/character/duck.aseprite'
    if (-not (Test-Path -LiteralPath $source)) { throw "$source 이 없습니다." }
    $work = 'obj/duck-export'
    $target = 'src/DesktopAgent/Assets/Character'
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    New-Item -ItemType Directory -Path $work | Out-Null

    # Aseprite is a GUI-subsystem program: '&' neither waits for it nor captures its output,
    # so run it with Start-Process -Wait and read results from files.
    function Invoke-Aseprite([string[]]$arguments) {
        $line = ($arguments | ForEach-Object {
            if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
        }) -join ' '
        $process = Start-Process -FilePath $aseprite -ArgumentList $line -Wait -NoNewWindow -PassThru
        if ($process.ExitCode -ne 0) { throw "Aseprite 실패 (exit $($process.ExitCode)): $line" }
    }
    function Read-Json([string]$path) {
        [IO.File]::ReadAllText((Resolve-Path -LiteralPath $path), [Text.Encoding]::UTF8) | ConvertFrom-Json
    }

    Invoke-Aseprite @('-b', '--list-layers', $source, '--data', "$work/layers.json", '--format', 'json-array')
    $layers = @((Read-Json "$work/layers.json").meta.layers | ForEach-Object { $_.name })
    $excluded = @($layers | Where-Object { $_.StartsWith('참고') })

    $arguments = @('-b', '--list-tags')
    foreach ($name in $excluded) { $arguments += @('--ignore-layer', $name) }
    $arguments += @($source, '--sheet', "$work/duck.png", '--data', "$work/duck.json", '--format', 'json-array')
    Invoke-Aseprite $arguments

    $data = Read-Json "$work/duck.json"
    $bad = @($data.frames | Where-Object { $_.frame.w -ne 48 -or $_.frame.h -ne 48 })
    if ($data.frames.Count -eq 0 -or $bad.Count -gt 0) { throw '모든 프레임이 48×48이어야 합니다. 앱 시트는 그대로 둡니다.' }
    $tags = @($data.meta.frameTags | ForEach-Object { $_.name })
    if ($tags -notcontains 'idle') { throw "'idle' 태그가 없습니다. 앱 시트는 그대로 둡니다." }

    Copy-Item -LiteralPath "$work/duck.png" -Destination "$target/duck.png" -Force
    Copy-Item -LiteralPath "$work/duck.json" -Destination "$target/duck.json" -Force
    "내보냄: 프레임 $($data.frames.Count)개, 태그 $($tags -join ', '), 제외 레이어 $($excluded.Count)개"
} finally {
    Pop-Location
}
