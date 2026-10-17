# Draws the RDP Hub icon at every Windows icon size and writes src/RdpHub/Assets/RdpHub.ico.
# Usage (Windows PowerShell): powershell -File tools\make-icon.ps1 -IcoPath src\RdpHub\Assets\RdpHub.ico -PreviewPath icon-preview.png
param([string]$IcoPath, [string]$PreviewPath)
# Draws the RDP Hub icon at every Windows icon size and packs them into one .ico (PNG-compressed entries).
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

function RoundedPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}

function Monitor($g, [single]$cx, [single]$cy, [single]$w, [single]$stroke, $color, [bool]$filled) {
    # Screen (16:10-ish) with a short neck and a base.
    $h = $w * 0.64
    $x = $cx - $w / 2; $y = $cy - $h / 2 - $w * 0.08
    $r = [Math]::Max(1, $w * 0.09)
    $screen = RoundedPath $x $y $w $h $r
    if ($filled) {
        # Opaque first so the monitor behind does not show through, then a light glass tint.
        $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 24, 112, 222))), $screen)
        $glass = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(50, 255, 255, 255))
        $g.FillPath($glass, $screen)
    }
    $pen = New-Object Drawing.Pen $color, $stroke
    $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawPath($pen, $screen)
    $neckTop = $y + $h; $neckBottom = $neckTop + $w * 0.14
    $g.DrawLine($pen, $cx, $neckTop + $stroke / 2, $cx, $neckBottom)
    $g.DrawLine($pen, $cx - $w * 0.22, $neckBottom, $cx + $w * 0.22, $neckBottom)
}

function Render([int]$s) {
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)

    # Tile: rounded square with a diagonal blue gradient and a soft top highlight.
    $inset = [single]($s * 0.04)
    $tile = RoundedPath $inset $inset ($s - 2 * $inset) ($s - 2 * $inset) ([single]($s * 0.22))
    $rect = New-Object Drawing.RectangleF $inset, $inset, ($s - 2 * $inset), ($s - 2 * $inset)
    $grad = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 74, 166, 255)), ([Drawing.Color]::FromArgb(255, 0, 84, 196)), 45
    $g.FillPath($grad, $tile)
    if ($s -ge 32) {
        $hl = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(70, 255, 255, 255)), ([Drawing.Color]::FromArgb(0, 255, 255, 255)), 90
        $g.FillPath($hl, $tile)
    }

    $white = [Drawing.Color]::White
    if ($s -le 24) {
        # Small sizes: one bold monitor, nothing that turns to mush.
        Monitor $g ($s / 2) ($s * 0.52) ($s * 0.66) ([Math]::Max(1.6, $s * 0.1)) $white $false
    } else {
        # A second, fainter monitor behind: several remote sessions in one hub.
        $back = [Drawing.Color]::FromArgb(150, 255, 255, 255)
        Monitor $g ($s * 0.60) ($s * 0.42) ($s * 0.50) ([single]($s * 0.055)) $back $false
        Monitor $g ($s * 0.44) ($s * 0.58) ($s * 0.56) ([single]($s * 0.065)) $white $true
        # Connection dot: the "hub" between them.
        $d = [single]($s * 0.11)
        $dot = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 108, 203, 95))
        $g.FillEllipse($dot, [single]($s * 0.74 - $d / 2), [single]($s * 0.70 - $d / 2), $d, $d)
        $ring = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 0, 84, 196)), ([single]([Math]::Max(1, $s * 0.025)))
        $g.DrawEllipse($ring, [single]($s * 0.74 - $d / 2), [single]($s * 0.70 - $d / 2), $d, $d)
    }
    $g.Dispose()
    $bmp
}

$images = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; $b = Render $s; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); [pscustomobject]@{ Size = $s; Bytes = $ms.ToArray() } }

# ICO container: header, one directory entry per size, then the PNG data.
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $dim = if ($img.Size -ge 256) { 0 } else { $img.Size }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$img.Bytes.Length); $w.Write([uint32]$offset)
    $offset += $img.Bytes.Length
}
foreach ($img in $images) { $w.Write($img.Bytes) }
$w.Flush()
[IO.File]::WriteAllBytes($IcoPath, $out.ToArray())

# Preview sheet on light and dark backgrounds.
$sheet = New-Object Drawing.Bitmap 760, 640
$g = [Drawing.Graphics]::FromImage($sheet)
$g.FillRectangle([Drawing.Brushes]::WhiteSmoke, 0, 0, 760, 320)
$g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(32, 32, 32))), 0, 320, 760, 320)
foreach ($band in 0, 320) {
    $x = 16
    foreach ($img in $images) {
        $b = [Drawing.Image]::FromStream((New-Object IO.MemoryStream (,$img.Bytes)))
        $g.DrawImage($b, $x, $band + 20 + (256 - $img.Size) / 2, $img.Size, $img.Size)
        $x += $img.Size + 12
        if ($x -gt 700) { break }
    }
}
$g.Dispose()
$sheet.Save($PreviewPath)
"wrote $IcoPath ($([IO.File]::ReadAllBytes($IcoPath).Length) bytes)"
