# Lee los 7 documentos de prueba con el programa y cuenta cuántas de las 120 palabras esperadas salen bien.
# Uso: .\herramientas\comparar.ps1   (usa publicar\Transcriptor.exe y la carpeta pruebas)
param([string]$Dir = "$PSScriptRoot\..\pruebas", [string]$Exe = "$PSScriptRoot\..\publicar\Transcriptor.exe")
New-Item -ItemType Directory -Force "$Dir\resultados" | Out-Null
$esperado = @"
CONTRATO DE ARRENDAMIENTO
En la Ciudad de México, a 15 de marzo de 2026, comparecen por una parte el señor José Ramírez Núñez, a quien en lo sucesivo se le denominará «el arrendador», y por la otra la señora María Fernanda López Peña, a quien se le denominará «la arrendataria», quienes manifiestan su voluntad de celebrar el presente contrato.
La renta mensual será de `$12,500.00 (doce mil quinientos pesos 00/100 M.N.), pagadera dentro de los primeros cinco días de cada mes mediante transferencia bancaria a la cuenta que indique el arrendador.
Cláusulas:
1. El inmueble se destinará únicamente a casa habitación.
2. Queda prohibido subarrendar sin autorización por escrito.
3. El depósito en garantía equivale a un mes de renta.
"@
$palabras = ($esperado -split '\s+') | Where-Object { $_ }
foreach ($f in "carta.png","foto.jpg","de_lado.jpg","transparente.png","escaner.tif","escaneado.pdf","digital.pdf") {
    $out = "$Dir\resultados\$f.txt"
    Start-Process -FilePath $Exe -ArgumentList "--prueba","`"$Dir\$f`"","`"$out`"" -Wait
    $t = Get-Content -Raw -Encoding UTF8 $out
    $ms = ([regex]'(\d+) ms').Match($t).Groups[1].Value
    $parr = $t.Substring(0, $t.IndexOf('## RENGLONES'))
    $pag1 = ($parr -split '———— Página 2')[0]
    $obtenidas = [System.Collections.Generic.List[string]]::new()
    ($pag1 -split '\s+') | Where-Object { $_ } | ForEach-Object { $obtenidas.Add($_) }
    $faltan = @()
    foreach ($p in $palabras) { if (-not $obtenidas.Remove($p)) { $faltan += $p } }
    "{0,-17} {1,5} ms   aciertos {2}/{3}   faltan/errores: {4}" -f $f, $ms, ($palabras.Count - $faltan.Count), $palabras.Count, ($faltan -join ' ')
}
