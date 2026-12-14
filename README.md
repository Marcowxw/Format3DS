# Format3DS

Formateador FAT32 para tarjetas microSD de **Nintendo 3DS**, al estilo de GUIFormat, para Windows.
Es un único `.exe` pequeño, sin instalación ni dependencias (usa el .NET Framework 4.x que ya trae Windows 10/11).

### [⬇ Descargar la última versión](https://github.com/Marcowxw/Format3DS/releases)

> [!WARNING]
> **Formatear borra todo el contenido de la tarjeta.** Haz antes una copia de tus archivos y comprueba que eliges la
> unidad correcta.
>
> **Versión preliminar:** el formateo está probado sobre imágenes de disco y tarjetas falsas simuladas, pero todavía
> no sobre una microSD física ni en una consola. Si lo pruebas, cuenta cómo te fue en
> [Issues](https://github.com/Marcowxw/Format3DS/issues). Se ofrece tal cual, sin garantía.

![Captura](docs/screenshot.png)

## Uso

1. Descarga `Format3DS-<versión>.zip` y extráelo en tu equipo (no en la microSD que vas a formatear).
2. Inserta la microSD en el lector.
3. Abre `Format3DS.exe`. Pedirá permisos de administrador: son necesarios para escribir directamente en la tarjeta.
4. Elige la tarjeta, deja las opciones por defecto y pulsa **Formatear**.
5. Al terminar, la tarjeta tendrá letra de unidad y estará lista para copiar los archivos de la 3DS.

Opciones por defecto (las recomendadas para 3DS):

| Opción | Valor | Motivo |
|---|---|---|
| Modo | Reparticionar toda la tarjeta | La 3DS sólo lee MBR y la primera partición; esto arregla tarjetas exFAT, GPT o con varias particiones. |
| Clúster | 32 KB | Recomendación habitual para 3DS. Si la tarjeta es pequeña (≤ 2 GB) se reduce automáticamente para seguir siendo FAT32 válido. |
| Etiqueta | `3DS` | Hasta 11 caracteres ASCII. |
| Prueba de capacidad | Activada | Detecta en segundos la mayoría de microSD falsificadas (ver abajo). |
| Borrado completo | Desactivado | Escribe ceros en toda la tarjeta; tarda mucho y no es necesario. |

**Cancelar** sólo omite las fases largas (prueba de capacidad, borrado completo): el formato rápido final se completa
igualmente, para no dejar la tarjeta a medias. La tarjeta se borra en cualquier caso.

## Qué escribe exactamente

En modo **Reparticionar**, siguiendo la especificación FAT de Microsoft (fatgen103) y la de la SD Association:

- **MBR** nuevo con una única partición primaria de tipo `0x0C` (FAT32 LBA) que empieza en **4 MiB**
  (límite de bloque de borrado de tarjetas SDHC/SDXC, igual que el SD Formatter oficial). Se borran restos de MBR/GPT
  anteriores, incluida la cabecera GPT de respaldo al final de la tarjeta.
- **FAT32**: sector de arranque (BPB `MSWIN4.1`, 2 FAT, descriptor `F8`), FSInfo, copias de seguridad en los sectores 6
  y 7, ambas FAT inicializadas y directorio raíz con la etiqueta de volumen.
- Los sectores reservados se calculan para que el **área de datos quede alineada a 4 MiB**: cada clúster cae dentro de
  un bloque de borrado de la flash (mejor rendimiento y menos desgaste).
- La FAT tiene el **tamaño mínimo exacto** para el número de clústeres (sin sectores desperdiciados).
- El sector de arranque se escribe el **último**: un formateo interrumpido nunca parece un volumen válido.
- La tabla de particiones se escribe después del sistema de archivos, así Windows no llega a ver un volumen a medias.

En modo **Formatear sólo la primera partición** (como GUIFormat) se conserva la tabla de particiones, se formatea la
primera partición y su tipo se cambia a `0x0C`. Requiere que la tarjeta ya use MBR.

## Verificaciones

- Antes de escribir: se recalcula todo sin tocar la tarjeta (vista previa en la ventana) y se comprueba que el disco
  sigue siendo el mismo que se eligió (tamaño, modelo, número de serie).
- Después de escribir: se **relee la tarjeta** y un validador independiente comprueba MBR, BPB, copia del sector de
  arranque, FSInfo y su copia, FAT1 = FAT2, entradas iniciales de la FAT y directorio raíz.
- Por último, se espera a que **Windows monte el volumen** y se confirma con su propio controlador que lo reconoce como
  FAT32 con el tamaño de clúster correcto. Si Windows no le asigna letra, Format3DS asigna una libre.

## Prueba de capacidad (microSD falsas)

Las tarjetas falsificadas anuncian más capacidad de la real: al llenarse, descartan datos o sobrescriben el principio de
la tarjeta, y en la 3DS eso corrompe partidas y juegos. La prueba escribe ~900 bloques únicos repartidos por toda la
superficie (incluidas todas las potencias de dos, donde estas tarjetas suelen "dar la vuelta") y luego los relee.
Si alguno falla, avisa y recomienda no usar la tarjeta.

Es una prueba por muestreo que tarda segundos. Para una verificación exhaustiva de toda la superficie usa **H2testw**.

## Seguridad

- Nunca muestra el disco donde está Windows ni volúmenes repartidos entre varios discos.
- Por defecto sólo lista medios extraíbles (lectores de tarjetas, pendrives). Los discos internos y los discos duros
  externos USB requieren marcar una casilla y una segunda confirmación.
- Sólo preselecciona una unidad si es la única extraíble conectada; si hay varias, tienes que elegirla tú.
- No permite formatear la tarjeta desde la que se está ejecutando el propio programa.
- Antes de escribir, bloquea y desmonta todos los volúmenes de la tarjeta (incluso los que no tienen letra).
- Exige sectores de 512 bytes (la 3DS no funciona con otro tamaño) y tarjetas de hasta 2 TiB (límite de MBR/FAT32).
- Impide que el equipo entre en suspensión durante el proceso.

## Antivirus, SmartScreen y firma digital

**Estado actual:** Microsoft Defender no detecta ninguna amenaza en `Format3DS.exe`. `release.ps1` lo vuelve a
comprobar con las firmas más recientes en cada publicación y la cancela si Defender detecta algo.

Lo que hace el proyecto para que los antivirus lo identifiquen como software legítimo:
- Código fuente legible, sin empaquetadores, compresores ni ofuscación (lo primero que hace sospechar a un antivirus).
- Información de versión completa (descripción, producto, versión, copyright) y manifiesto que declara exactamente
  los permisos que usa (administrador) y las versiones de Windows compatibles.
- Huella SHA-256 publicada junto al ejecutable (`SHA256SUMS.txt`) para comprobar que no ha sido modificado.

Aunque ningún antivirus lo detecte, Windows puede mostrar avisos que **no son detecciones**, sino falta de identidad
o de reputación:

| Aviso | Causa | Solución |
|---|---|---|
| "Windows protegió su PC" (SmartScreen) | Archivo descargado de Internet sin reputación todavía. | Firma digital + reputación acumulada con las descargas. |
| Control inteligente de aplicaciones (Windows 11) | Bloquea programas sin firma y sin reputación conocida. | Firma digital. |
| "Editor: Desconocido" en la ventana de permisos | El ejecutable no está firmado. | Firma digital. |

El ejecutable publicado **todavía no está firmado**, así que es normal ver estos avisos. Si no te fías, compara su
huella SHA-256 con la publicada o compílalo tú mismo: basta con `build.ps1` (ver [Compilar](#compilar)).

### Para quien mantiene el proyecto: cómo firmarlo

1. **Firma con un certificado de firma de código de una entidad pública** (los autofirmados no sirven en otros equipos;
   `tools\sign.ps1` los rechaza). Opciones para una persona física:
   - Certificado *Open Source Code Signing* de Certum (unos 69 €, para desarrolladores de código abierto).
   - Certificado OV de una entidad comercial (Sectigo, SSL.com, DigiCert…).
   - Azure Artifact Signing (antes Trusted Signing): a fecha de hoy, sólo para personas de EE. UU. y Canadá.

   Después: `powershell -ExecutionPolicy Bypass -File release.ps1 -Thumbprint <huella>` (o `-PfxPath cert.pfx`).
   Firma con SHA-256 y sello de tiempo RFC 3161, y verifica la firma como la verá Windows.
2. **Envía el ejecutable a Microsoft para su análisis** como desarrollador:
   <https://www.microsoft.com/en-us/wdsi/filesubmission>. Sirve sobre todo si Defender llegara a dar un falso positivo.
3. **Opcional:** súbelo a <https://www.virustotal.com> para comprobarlo con ~70 antivirus. Si alguno da un falso
   positivo, cada fabricante tiene un formulario para notificarlo.
4. **Deja que acumule reputación:** desde 2024 ni siquiera los certificados EV dan confianza inmediata en SmartScreen.
   La reputación crece con las descargas y se asocia al certificado: firma siempre con el mismo y no vuelvas a compilar
   sin necesidad, porque cada compilación cambia la huella del archivo.

## Publicar

```powershell
powershell -ExecutionPolicy Bypass -File release.ps1 [-Thumbprint <huella> | -PfxPath cert.pfx]
```

Compila, ejecuta todas las pruebas, firma (si se indica certificado), analiza el ejecutable final con Microsoft
Defender y crea `dist\Format3DS-<versión>.zip` con `Format3DS.exe`, `LEEME.txt` y `SHA256SUMS.txt`.

## Compilar

No hace falta Visual Studio: se usa el compilador C# incluido en Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1          # genera bin\Format3DS.exe y bin\Format3DS.Tests.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Test    # además ejecuta las pruebas automáticas
```

`tools\make-icon.ps1` regenera el icono (`assets\Format3DS.ico`).

## Pruebas

- **Automáticas** (`bin\Format3DS.Tests.exe`, sin administrador): geometría para tarjetas de 1 GB a 2 TB, estructuras
  binarias byte a byte, formateo completo de imágenes de disco de 256 MB a 1 TB validadas con la FAT entera,
  modo conservar partición, limpieza de GPT, rechazos de seguridad y detección de tarjetas falsas simuladas.
- **De extremo a extremo** con un disco virtual (PowerShell como administrador, no toca ninguna tarjeta):
  `powershell -ExecutionPolicy Bypass -File tests\vhd-e2e.ps1`. Crea un VHD, te pide formatearlo con Format3DS y
  comprueba el resultado con Windows (tabla MBR, tipo 0x0C, FAT32, clúster de 32 KB, escritura de un archivo y `chkdsk`).

## Aviso

Proyecto personal y no oficial, sin relación con Nintendo, la SD Association ni el autor de GUIFormat. Los nombres y
marcas mencionados pertenecen a sus respectivos dueños.

## Estructura

```
src/Native.cs        P/Invoke Win32 (CreateFile, DeviceIoControl, volúmenes…)
src/DiskInfo.cs      Enumeración de discos, particiones y volúmenes
src/BlockDevice.cs   E/S por bloques: disco físico (sin caché, búfer alineado, reintentos) e imagen
src/Fat32.cs         Geometría FAT32, BPB, FSInfo, FAT, directorio raíz y MBR
src/Validator.cs     Verificación independiente releyendo el dispositivo
src/CapacityTest.cs  Detección de tarjetas falsas
src/FormatEngine.cs  Secuencia de formateo (independiente del dispositivo)
src/FormatJob.cs     Orquestación en Windows: bloqueo/desmontaje, IOCTL, remontaje
src/MainForm.cs      Interfaz gráfica
src/Program.cs       Punto de entrada, comprobación de administrador, progreso en la barra de tareas
tests/SelfTest.cs    Pruebas automáticas
tests/vhd-e2e.ps1    Prueba de extremo a extremo con VHD
tools/sign.ps1       Firma Authenticode (sólo certificados de entidades públicas)
tools/make-icon.ps1  Genera el icono
docs/LEEME.txt       Guía breve que acompaña al ejecutable en el ZIP
build.ps1            Compilación (+ pruebas con -Test)
release.ps1          Publicación: pruebas, firma, análisis con Defender, ZIP y SHA-256
```
