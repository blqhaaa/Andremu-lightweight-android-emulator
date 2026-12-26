$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$stream = [IO.File]::Create((Join-Path $PSScriptRoot '..\Native\mark.ico'))
$writer = [IO.BinaryWriter]::new($stream)
try {
    $sizes=16,24,32,48,64,128,256
    $writer.Write([int16]0)
    $writer.Write([int16]1)
    $writer.Write([int16]$sizes.Length)
    $offset=6+16*$sizes.Length
    $images=@()
    foreach ($s in $sizes) {
        $bitmap=[Drawing.Bitmap]::new($s,$s)
        $g=[Drawing.Graphics]::FromImage($bitmap)
        $g.SmoothingMode='AntiAlias'
        $g.ScaleTransform($s/64,$s/64)
        $green=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(28,28,28))
        $mint=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(215,215,215))
        $g.FillEllipse($green,0,0,64,64)
        $g.FillPolygon($mint,[Drawing.Point[]]@('8,48','29,10','36,10','43,23','35,36','31,28','20,48'))
        $g.FillPolygon([Drawing.Brushes]::White,[Drawing.Point[]]@('30,48','43,27','55,48'))
        $ms=[IO.MemoryStream]::new()
        $bitmap.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
        $writer.Write([byte]($s%256))
        $writer.Write([byte]($s%256))
        $writer.Write([int16]0)
        $writer.Write([int16]1)
        $writer.Write([int16]32)
        $writer.Write([int]$ms.Length)
        $writer.Write([int]$offset)
        $offset+=$ms.Length
        $images+=,($ms.ToArray())
        $ms.Dispose()
        $bitmap.Dispose()
        $g.Dispose()
        $mint.Dispose()
        $green.Dispose()
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
} finally { $writer.Dispose() }
