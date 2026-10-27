# Rebuild the approved code-drawn motion assets. No model or network is used.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$data = Join-Path $root '.tools/t21-motion-frames.json'
& node (Join-Path $root 'scripts/character-motion/export-frames.cjs') $data
if ($LASTEXITCODE -ne 0) { throw 'Motion export failed' }
Add-Type -AssemblyName PresentationCore, WindowsBase
$frames = Get-Content -LiteralPath $data -Raw | ConvertFrom-Json
$assets = Join-Path $root 'src/DesktopAgent/Assets/Character'
$manifestPath = Join-Path $assets 'character.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$manifest.source = '사용자 확정 흰 오리 XAML 원본 및 T21 승인 부위/공통 동작을 WPF로 렌더한 투명 PNG. 제작 원본: scripts/character-motion.'
foreach ($clip in @('walk', 'drag', 'land')) {
    $entries = @()
    foreach ($frame in $frames | Where-Object clip -eq $clip) {
        $visual = New-Object System.Windows.Media.DrawingVisual
        [System.Windows.Media.RenderOptions]::SetEdgeMode($visual, [System.Windows.Media.EdgeMode]::Aliased)
        $context = $visual.RenderOpen()
        foreach ($shape in $frame.shapes) {
            $geometry = New-Object System.Windows.Media.StreamGeometry
            $gc = $geometry.Open()
            $gc.BeginFigure([System.Windows.Point]::new($shape.points[0][0], $shape.points[0][1]), $true, $true)
            foreach ($pt in $shape.points | Select-Object -Skip 1) { $gc.LineTo([System.Windows.Point]::new($pt[0], $pt[1]), $true, $false) }
            $gc.Close()
            $fill = [System.Windows.Media.BrushConverter]::new().ConvertFromString($shape.fill)
            $pen = $null
            if ($shape.stroke) { $pen = [System.Windows.Media.Pen]::new([System.Windows.Media.BrushConverter]::new().ConvertFromString($shape.stroke), 2) }
            $context.DrawGeometry($fill, $pen, $geometry)
        }
        $context.Close()
        $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new(96,96,96,96,[System.Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($visual)
        $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [System.IO.File]::Create((Join-Path $assets $frame.file))
        try { $encoder.Save($stream) } finally { $stream.Dispose() }
        $entries += @{file=$frame.file; durationMs=$frame.durationMs}
    }
    $manifest.animations | Add-Member -NotePropertyName $clip -NotePropertyValue $entries -Force
}
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Output "Rendered $($frames.Count) transparent motion frames."
