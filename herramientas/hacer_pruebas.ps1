# Vuelve a crear las imágenes de prueba (carta, foto, de lado, transparente, TIFF) y el HTML de los PDF.
# Los PDF se hicieron abriendo los .html en Edge › Imprimir › Guardar como PDF.
param([string]$Dir = "$PSScriptRoot\..\pruebas")
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $Dir | Out-Null

$titulo = "CONTRATO DE ARRENDAMIENTO"
$p1 = "En la Ciudad de México, a 15 de marzo de 2026, comparecen por una parte el señor José Ramírez Núñez, a quien en lo sucesivo se le denominará «el arrendador», y por la otra la señora María Fernanda López Peña, a quien se le denominará «la arrendataria», quienes manifiestan su voluntad de celebrar el presente contrato."
$p2 = "La renta mensual será de `$12,500.00 (doce mil quinientos pesos 00/100 M.N.), pagadera dentro de los primeros cinco días de cada mes mediante transferencia bancaria a la cuenta que indique el arrendador."
$lista = @("Cláusulas:", "1. El inmueble se destinará únicamente a casa habitación.", "2. Queda prohibido subarrendar sin autorización por escrito.", "3. El depósito en garantía equivale a un mes de renta.")

function New-Pagina([int]$W, [int]$H, $fondo, [bool]$transparente = $false) {
    $bmp = New-Object System.Drawing.Bitmap $W, $H, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
    if ($transparente) { $g.Clear([System.Drawing.Color]::Transparent) } else { $g.Clear($fondo) }
    $tinta = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 25, 25, 30))
    $fTitulo = New-Object System.Drawing.Font "Times New Roman", 44, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $fCuerpo = New-Object System.Drawing.Font "Times New Roman", 34, ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
    $m = 170; $ancho = $W - 2 * $m; $y = 190
    $fmtC = New-Object System.Drawing.StringFormat; $fmtC.Alignment = [System.Drawing.StringAlignment]::Center
    $g.DrawString($titulo, $fTitulo, $tinta, (New-Object System.Drawing.RectangleF 0, $y, $W, 80), $fmtC); $y += 140
    foreach ($p in @($p1, $p2)) {
        $sz = $g.MeasureString($p, $fCuerpo, $ancho)
        $g.DrawString($p, $fCuerpo, $tinta, (New-Object System.Drawing.RectangleF $m, $y, $ancho, ($sz.Height + 10)))
        $y += $sz.Height + 50
    }
    foreach ($l in $lista) { $g.DrawString($l, $fCuerpo, $tinta, [single]$m, [single]$y); $y += 52 }
    $g.Dispose()
    return $bmp
}

function Save-Jpeg($bmp, [string]$path, [int]$q) {
    $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
    $ep = New-Object System.Drawing.Imaging.EncoderParameters 1
    $ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]$q)
    $bmp.Save($path, $codec, $ep)
}

# 1) Escaneo limpio (PNG)
$limpia = New-Pagina 1700 2000 ([System.Drawing.Color]::White)
$limpia.Save("$Dir\carta.png", [System.Drawing.Imaging.ImageFormat]::Png)

# 2) "Foto" con el celular: papel amarillento, chueca, con ruido y en menor resolución
$papel = New-Pagina 1700 2000 ([System.Drawing.Color]::FromArgb(255, 236, 228, 205))
$foto = New-Object System.Drawing.Bitmap 1500, 1800
$g = [System.Drawing.Graphics]::FromImage($foto)
$g.Clear([System.Drawing.Color]::FromArgb(255, 90, 80, 70))
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.TranslateTransform(750, 900); $g.RotateTransform(2.2); $g.ScaleTransform(0.82, 0.82); $g.TranslateTransform(-850, -1000)
$g.DrawImage($papel, 0, 0, 1700, 2000)
$g.ResetTransform()
$rnd = New-Object System.Random 7
$sombra = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(40, 0, 0, 0))
$g.FillEllipse($sombra, -300, 1100, 1300, 1200)
for ($i = 0; $i -lt 9000; $i++) {
    $c = $rnd.Next(0, 255)
    $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(45, $c, $c, $c))
    $g.FillRectangle($b, $rnd.Next(0, 1500), $rnd.Next(0, 1800), 2, 2)
}
$g.Dispose()
Save-Jpeg $foto "$Dir\foto.jpg" 55

# 3) La misma foto, pero de lado (90°)
$lado = $foto.Clone()
$lado.RotateFlip([System.Drawing.RotateFlipType]::Rotate90FlipNone)
Save-Jpeg $lado "$Dir\de_lado.jpg" 70

# 4) Captura con fondo transparente
$trans = New-Pagina 1400 1300 ([System.Drawing.Color]::White) $true
$trans.Save("$Dir\transparente.png", [System.Drawing.Imaging.ImageFormat]::Png)

# 5) TIFF de 2 páginas (como los de un escáner)
$tiffCodec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/tiff' }
$ep = New-Object System.Drawing.Imaging.EncoderParameters 1
$ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::SaveFlag), ([long][System.Drawing.Imaging.EncoderValue]::MultiFrame)
$t1 = $limpia.Clone(); $t1.Save("$Dir\escaner.tif", $tiffCodec, $ep)
$ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::SaveFlag), ([long][System.Drawing.Imaging.EncoderValue]::FrameDimensionPage)
$t1.SaveAdd($papel, $ep)
$ep.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::SaveFlag), ([long][System.Drawing.Imaging.EncoderValue]::Flush)
$t1.SaveAdd($ep)
$t1.Dispose()

# 6) HTML para los PDF
$html = @"
<!doctype html><html lang="es"><meta charset="utf-8"><style>
body{font-family:Georgia,serif;font-size:13pt;line-height:1.45;margin:0}
h1{font-size:18pt;text-align:center} .cols{column-count:2;column-gap:28px}
.salto{page-break-after:always}
</style><body>
<h1>$titulo</h1><p>$p1</p><p>$p2</p><p>$($lista -join '<br>')</p>
<div class="salto"></div>
<h1>ANEXO: AVISO DE PRIVACIDAD</h1>
<div class="cols"><p>Primera columna. Los datos personales que se recaben serán utilizados exclusivamente para la administración del arrendamiento, la emisión de recibos y el cumplimiento de obligaciones fiscales.</p>
<p>Segunda parte de la primera columna. El titular podrá ejercer sus derechos de acceso, rectificación, cancelación u oposición en cualquier momento.</p>
<p>Segunda columna. Para cualquier duda, comuníquese al teléfono 55 1234 5678 de lunes a viernes, de 9:00 a 18:00 horas.</p></div>
</body></html>
"@
[System.IO.File]::WriteAllText("$Dir\digital.html", $html, (New-Object System.Text.UTF8Encoding $false))
$htmlImg = '<!doctype html><html><style>body{margin:0} img{width:100%;display:block} .s{page-break-after:always}</style><body><img src="carta.png"><div class="s"></div><img src="foto.jpg"></body></html>'
[System.IO.File]::WriteAllText("$Dir\escaneado.html", $htmlImg, (New-Object System.Text.UTF8Encoding $false))
"Listo"
