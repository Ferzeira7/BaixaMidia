# Gera o ícone do BaixaMidia (AppIcon.ico com vários tamanhos + AppIcon.png 256px).
# Uso: powershell -ExecutionPolicy Bypass -File tools\gerar-icone.ps1
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot "..\BaixaMidia.Windows\Assets"
$assets = [System.IO.Path]::GetFullPath($assets)
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Fundo: quadrado arredondado com degradê violeta -> turquesa.
    $inset = [single]([Math]::Max(0.5, $s * 0.03))
    $box = New-RoundedPath $inset $inset ($s - 2 * $inset) ($s - 2 * $inset) ([single]($s * 0.24))
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 134, 104, 255)), ([System.Drawing.Color]::FromArgb(255, 56, 205, 196)), ([single]50)
    $g.FillPath($bg, $box)

    # Brilho suave no topo.
    if ($s -ge 32) {
        $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(70, 255, 255, 255)), ([System.Drawing.Color]::FromArgb(0, 255, 255, 255)), ([single]90)
        $g.SetClip($box)
        $g.FillEllipse($hl, [single](-$s * 0.2), [single](-$s * 0.55), [single]($s * 1.4), [single]($s * 0.95))
        $g.ResetClip()
    }

    # Seta para baixo + bandeja (traço branco arredondado).
    $stroke = [single]([Math]::Max(1.6, $s * 0.1))
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $stroke
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $cx = [single]($s * 0.5)
    $top = [single]($s * 0.22); $tip = [single]($s * 0.60)
    $wing = [single]($s * 0.17)
    $g.DrawLine($pen, $cx, $top, $cx, $tip)
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($cx - $wing), ($tip - $wing)),
        (New-Object System.Drawing.PointF $cx, $tip),
        (New-Object System.Drawing.PointF ($cx + $wing), ($tip - $wing))))
    $trayY = [single]($s * 0.77)
    $g.DrawLine($pen, [single]($s * 0.28), $trayY, [single]($s * 0.72), $trayY)

    $g.Dispose()
    return $bmp
}

$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $assets "AppIcon.png"), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    $pngs += , @($s, $ms.ToArray())
}

# Monta o .ico (entradas PNG, suportadas desde o Windows Vista).
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($entry in $pngs) {
    $s = $entry[0]; $data = $entry[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($entry in $pngs) { $w.Write([byte[]]$entry[1]) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets "AppIcon.ico"), $out.ToArray())
Write-Host "Icone gerado em $assets"
