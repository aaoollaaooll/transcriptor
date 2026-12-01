# Dibuja el ícono del programa (Recursos\icono.ico) en varios tamaños.
param([string]$Salida = "$PSScriptRoot\..\Recursos\icono.ico")
Add-Type -AssemblyName System.Drawing

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $azul = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 29, 95, 168))
    $m = [single]($s * 0.03)
    $fondo = New-RoundRect $m $m ($s - 2 * $m) ($s - 2 * $m) ([single]($s * 0.22))
    $g.FillPath($azul, $fondo)

    # Hoja blanca
    $blanco = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $hx = [single]($s * 0.26); $hy = [single]($s * 0.17); $hw = [single]($s * 0.48); $hh = [single]($s * 0.66)
    $hoja = New-RoundRect $hx $hy $hw $hh ([single]([Math]::Max(1, $s * 0.05)))
    $g.FillPath($blanco, $hoja)

    # Renglones de texto
    $tinta = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 29, 95, 168))
    $grosor = [single]([Math]::Max(1.5, $s * 0.045))
    $anchos = @(0.34, 0.34, 0.26, 0.34, 0.20)
    if ($s -le 24) { $anchos = @(0.34, 0.26, 0.30) }
    $paso = ($hh * 0.72) / $anchos.Count
    for ($i = 0; $i -lt $anchos.Count; $i++) {
        $ly = $hy + $hh * 0.16 + $i * $paso
        $lw = [single]($s * $anchos[$i])
        $linea = New-RoundRect ($hx + $hw * 0.15) $ly $lw $grosor ([single]($grosor / 2))
        $g.FillPath($tinta, $linea)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$tamanos = @(256, 64, 48, 32, 24, 16)
$imagenes = @()
foreach ($t in $tamanos) { $imagenes += , (New-IconPng $t) }

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$tamanos.Count)
$offset = 6 + 16 * $tamanos.Count
for ($i = 0; $i -lt $tamanos.Count; $i++) {
    $t = $tamanos[$i]; $datos = $imagenes[$i]
    $dim = if ($t -ge 256) { 0 } else { $t }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$datos.Length); $bw.Write([UInt32]$offset)
    $offset += $datos.Length
}
foreach ($datos in $imagenes) { $bw.Write($datos) }
$bw.Flush()
New-Item -ItemType Directory -Force (Split-Path $Salida) | Out-Null
[System.IO.File]::WriteAllBytes($Salida, $out.ToArray())
"Icono creado: $((Get-Item $Salida).Length) bytes"
