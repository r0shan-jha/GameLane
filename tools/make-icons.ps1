# Draws the app and tray icons: two lane edges with a dashed centre line.
param([string]$OutDir = "$PSScriptRoot\..\src\GameLane\Assets")
Add-Type -AssemblyName System.Drawing
function New-IconFile($path, $back, $front) {
    $sizes = 16, 20, 24, 32, 48, 256
    $images = foreach ($s in $sizes) {
        $bmp = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $d = $s * 0.44
        $shape = New-Object Drawing.Drawing2D.GraphicsPath
        $shape.AddArc(0, 0, $d, $d, 180, 90); $shape.AddArc($s - $d - 1, 0, $d, $d, 270, 90)
        $shape.AddArc($s - $d - 1, $s - $d - 1, $d, $d, 0, 90); $shape.AddArc(0, $s - $d - 1, $d, $d, 90, 90)
        $shape.CloseFigure()
        $g.FillPath((New-Object Drawing.SolidBrush $back), $shape)
        $pen = New-Object Drawing.Pen $front, ([Math]::Max(1.6, $s * 0.1))
        $g.DrawLine($pen, [single]($s * 0.26), [single]($s * 0.8), [single]($s * 0.38), [single]($s * 0.2))
        $g.DrawLine($pen, [single]($s * 0.74), [single]($s * 0.8), [single]($s * 0.62), [single]($s * 0.2))
        foreach ($y in 0.22, 0.45, 0.68) { $g.DrawLine($pen, [single]($s * 0.5), [single]($s * $y), [single]($s * 0.5), [single]($s * ($y + 0.12))) }
        $g.Dispose()
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, 'Png'); $bmp.Dispose(); , $ms.ToArray()
    }
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($path))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $b = [byte]($sizes[$i] % 256)
        $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset); $offset += $images[$i].Length
    }
    foreach ($image in $images) { $w.Write([byte[]]$image) }
    $w.Close()
}
$out = (Resolve-Path $OutDir).Path
New-IconFile "$out\off.ico" ([Drawing.Color]::FromArgb(92, 96, 104)) ([Drawing.Color]::White)
New-IconFile "$out\on.ico" ([Drawing.Color]::FromArgb(22, 163, 74)) ([Drawing.Color]::White)
