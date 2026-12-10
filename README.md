# Transcriptor

Programa para Windows que convierte **fotos, escaneos y PDFs en texto** para copiarlo o guardarlo en Word, y que también **junta fotos y PDFs en un solo PDF**.

**Es privado:** el reconocimiento de texto lo hace el OCR que ya viene dentro de Windows, en la misma computadora. El programa no usa internet ni sube los documentos a ningún sitio.

## Descargar e instalar

1. Entra a **[Releases](../../releases/latest)** y descarga `Transcriptor.exe`. Es un solo archivo; no hay que instalar nada.
2. Si el navegador avisa que el archivo «no se descarga habitualmente», elige **Conservar**.
3. Guárdalo, por ejemplo, en `Documentos` y crea un acceso directo en el Escritorio (clic derecho → *Enviar a* → *Escritorio*).
4. La primera vez, Windows puede mostrar «Windows protegió su PC»: clic en **Más información** → **Ejecutar de todas formas**. Pasa porque el programa no está firmado digitalmente.

**Para actualizar:** cierra el programa, descarga el `Transcriptor.exe` nuevo y reemplaza el anterior. Los documentos guardados no se pierden (están en el usuario de Windows, no junto al programa). El programa no busca actualizaciones por su cuenta, porque no usa internet.

**Requisito:** Windows 10 u 11 con el idioma español instalado (si Windows está en español, ya lo tiene). Si falta, el programa avisa qué hacer.

## Qué guarda y dónde

- La lista de documentos y su texto (con las correcciones a mano) se quedan aunque se cierre el programa o se apague la PC. Se guardan solo en `%LOCALAPPDATA%\Transcriptor\Sesion`, dentro del usuario de Windows.
- Las contraseñas de los PDF **nunca** se guardan: al abrir el programa otro día, las vuelve a pedir para mostrar el original.
- **Borrar todo** (papelera junto a la lista, o *Más › Borrar todo*) elimina lo guardado. Los archivos originales no se tocan.
- Las preferencias (tamaño de letra, formato, idioma, paneles) están en `%APPDATA%\Transcriptor\ajustes.json`.

## Qué hace

- Abre JPG, PNG, HEIC (iPhone), WEBP, BMP, GIF, TIFF (incluidos los de varias páginas) y PDF.
- **Original junto al texto:** la página original se ve a un lado y sigue al texto al desplazarse (y al revés). Zoom con Ctrl + rueda, arrastrar para moverse, doble clic para ajustar.
- PDF hecho en computadora → copia el texto tal cual (exacto e instantáneo).
- PDF escaneado o foto → lo lee con OCR. Si la foto está de lado o de cabeza, la gira sola (y la muestra derecha).
- Corrige errores típicos del OCR en español: «EI inmueble» → «El inmueble», «en 10 sucesivo» → «en lo sucesivo», «l.» → «1.». No toca referencias como «artículo 10 es…». Se pueden desactivar en *Más* (se guarda siempre el texto sin corregir).
- Formato **Párrafos** (para Word) o **Saltos de línea** (respeta los renglones de la hoja, sin partirlos).
- **Copiar texto**, **Guardar en Word**, **Guardar .txt** y, en *Más*, **Guardar todos** de una vez.
- Se puede corregir el texto ahí mismo; las palabras dudosas se subrayan en rojo.
- Varios archivos a la vez (se leen en fila), arrastrar y soltar, pegar capturas (Ctrl+V). **Detener** y **Continuar lectura**; se puede copiar lo ya leído mientras termina.
- **Ordenar la lista:** al agregar varios archivos se acomodan por nombre como en el Explorador (1, 2, 10). Después se pueden mover arrastrándolos, con Alt+↑ / Alt+↓, con clic derecho (subir, bajar, al principio, al final) o con el botón de ordenar (por nombre, por fecha, invertir). El orden se recuerda.
- **Todos juntos** (botón arriba del texto, o Ctrl+J): todos los documentos como **una sola transcripción, en el orden de la lista**. Cada documento empieza con «═══ Documento N de M: nombre ═══»; el original y la lista siguen al documento que se está leyendo. **Copiar** y **Guardar** entregan todo junto, sin esos encabezados (salvo que se pidan en *Más*). Es solo para leer: las correcciones se hacen en cada documento.
- **Crear un PDF** (barra lateral o *Más*): junta las fotos y PDFs de la lista en un solo PDF. En la ventana se marcan cuáles van, se cambia el orden con flechas (es el mismo orden de la lista) y se elige la hoja: **Carta**, **A4** o **Igual que la foto**. Las fotos quedan derechas (con el giro que detectó la lectura) y centradas; los PDF se agregan con sus páginas tal cual, conservando su texto. No necesita internet.
- Los separadores «Página N de M» y «Documento N de M» solo se ven en pantalla; al copiar y guardar se quitan (opcional en *Más*).
- PDFs con contraseña: la pide.
- **Barra lateral contraíble** (botón de arriba a la izquierda o Ctrl+B): queda una franja de íconos y más espacio para leer. Abajo están el idioma (globo) y la **Ayuda** (?).
- Si un archivo de la lista se reemplaza por otro con el mismo nombre (p. ej. un escaneo nuevo), al abrirlo se vuelve a leer.
- Una sola ventana: si el programa ya está abierto y se abre otro archivo con él (doble clic, *Abrir con*, arrastrar al ícono), llega a la misma ventana.

## Para programadores

- C# / WPF, **.NET 10**. OCR: `Windows.Media.Ocr`. PDF: `Windows.Data.Pdf` (dibujar páginas) + [PdfPig](https://github.com/UglyToad/PdfPig) (leer el texto que ya trae el PDF).
- Necesitas el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) (`winget install Microsoft.DotNet.SDK.10`).
- Compilar: `dotnet build`
- Generar el .exe: `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publicar`
- Comprobar la lectura: `.\herramientas\comparar.ps1` lee los 7 documentos de `pruebas\` con `publicar\Transcriptor.exe` (todos deben dar 120/120).
- Probar sin ventana: `Transcriptor.exe --prueba <archivo> <salida.txt>` (también deja un `.docx` junto a la salida).
- Captura de la ventana: `Transcriptor.exe --captura <salida.png> [--elegir N] [--tamano 1240x820] [--pagina N] [--estado renglones|arrastrar|leyendo|detener|continuar|reanudar|contraida|flotantes|borrar|editar:<texto>|pegar:<png>|aviso:<texto>] [--mover 2:0,1:2] [--juntos si] [--pdf <salida.pdf> [--hoja carta|a4|imagen]] <archivos…>` (no modifica las preferencias ni la sesión de la persona). Con `--mover` o `--juntos` deja además `.orden.txt`, `.pantalla.txt` y `.exportado.txt`.
- `--sesion <carpeta>` usa otra carpeta para el guardado automático (pruebas). Con `--captura` además deja `<salida.png>.txt` con el texto mostrado.
- `pruebas\` tiene documentos de ejemplo con datos inventados (`parte_1`, `parte_2` y `parte_10` sirven para probar el orden y «Todos juntos»). `herramientas\hacer_pruebas.ps1` y `herramientas\hacer_icono.ps1` vuelven a crear las imágenes de prueba y el ícono.

| Archivo | Qué hace |
|---|---|
| `MainWindow.xaml(.cs)` | La ventana y sus botones |
| `MainWindow.Orden.cs` | Ordenar la lista: arrastrar, Alt+↑/↓, clic derecho, ordenar por nombre o fecha |
| `MainWindow.Juntos.cs` | «Todos juntos»: un solo texto con todos los documentos en el orden de la lista |
| `MainWindow.Pdf.cs`, `CrearPdfDialog.cs` | «Crear un PDF»: la ventana para elegir y ordenar, y guardar el resultado |
| `Services\PdfExporter.cs` | Arma el PDF: fotos como páginas (derechas y centradas) y páginas copiadas de otros PDF |
| `Services\OcrService.cs` | Lectura con el OCR de Windows (giro automático, tamaño óptimo) |
| `Services\PdfReader.cs` | PDFs: texto directo o página como imagen |
| `Services\LayoutBuilder.cs` | Arma párrafos y listas a partir de la posición de cada renglón |
| `Services\SpanishFixes.cs` | Correcciones de errores típicos del OCR en español |
| `Services\TextFormatter.cs` | Texto final (párrafos o renglones, encabezados de página) |
| `Services\DocxWriter.cs` | Guardar en Word |
| `Sesion.cs` | Guardado automático de la lista y el texto; «Borrar todo» |
| `SingleInstance.cs` | Una sola ventana: los archivos abiertos después llegan a la que ya existe |
