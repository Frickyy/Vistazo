# Vistazo

**Español** · [English](README.en.md)

Reproductor de video y audio y visor de fotos liviano para Windows 10 y 11 de 64 bits. Los videos y el audio van a x0.25, x0.5, x0.75, x1, x1.25, x1.5, x2 o x4, y tanto pausar como cambiar de velocidad es inmediato.

## Instalar

Bajá [Vistazo-Instalador.exe](https://github.com/Frickyy/Vistazo/releases/latest/download/Vistazo-Instalador.exe) y abrilo. No pide permisos de administrador. Si Windows muestra un aviso azul, es porque no está firmado: **Más información → Ejecutar de todas formas**. Ese mismo instalador también trae [Clipeo](https://github.com/Frickyy/Clipeo) y [Cortazo](https://github.com/Frickyy/Cortazo), por si los querés, y si ya tenés alguno en una versión anterior te ofrece actualizarlo. Después cada uno aparece en Inicio y se desinstala por separado desde **Configuración → Aplicaciones**. Al actualizar conserva tus ajustes.

Si preferís no instalarlo, bajá `Vistazo.zip` de la [última versión](https://github.com/Frickyy/Vistazo/releases/latest) y descomprimilo en una carpeta propia, por ejemplo `C:\Vistazo`. Como el programa no está firmado, la primera vez Windows puede mostrar un aviso: **Más información** → **Ejecutar de todas formas**.

**¿Te sirve Vistazo?** Es gratis y sin publicidad. Si querés, podés apoyarlo en [Cafecito](https://cafecito.app/Fricky) o en [Ko-fi](https://ko-fi.com/Frickyy).

## Usar

Si tu Windows está en español, arranca en español; si no, en inglés. Para cambiarlo, clic derecho en la ventana y elegí **Español** o **English**.

Con las flechas de la barra pasás al video, la foto o el audio de al lado en la misma carpeta. Si tenés la carpeta abierta en el Explorador, sigue ese orden; si no, va por nombre.

En las fotos y en los videos en pausa podés hacer zoom con la ruedita y mover la imagen arrastrándola. Al seguir reproduciendo, el video vuelve a verse entero.

El volumen va de 1 a 100. Al cerrar, el volumen y el silencio se guardan en `vistazo.ini`, junto al programa, y vuelven igual la próxima vez. También se guardan el tamaño y el lugar de la ventana, y si estaba maximizada o en pantalla completa.

Usa los decodificadores de Windows y la placa de video, así que no hay que instalar nada. Con la ventana minimizada sigue solo el sonido y casi no gasta. Abrí `Vistazo.exe` y arrastrá un video, una foto o un audio a la ventana, o usá **Abrir con** desde el Explorador.

| Tecla | Qué hace |
| --- | --- |
| Espacio o clic | Reproducir o pausar |
| `,` y `.` | Pausar y pasar al fotograma anterior o al siguiente |
| Ruedita | Zoom en fotos y videos en pausa |
| Arrastrar con zoom | Mover la imagen |
| `-` y `+` | Cambiar la velocidad |
| ← y → | En un video, saltar 5 segundos; en una foto, pasar a la de al lado |
| Re Pág y Av Pág, o Ctrl + ← y → | Archivo anterior o siguiente de la carpeta |
| ↑ y ↓ | Volumen |
| M | Silenciar |
| F o doble clic | Pantalla completa (Esc para salir) |
| Mouse arriba a la derecha, en pantalla completa | Botones para minimizar, salir de pantalla completa y cerrar |
| Supr | Mandar el archivo a la papelera y pasar al siguiente |
| Ctrl + O | Abrir un video, una foto o un audio |

Abre fotos JPG, PNG, GIF (también animados), BMP y TIFF. Para WebP, AVIF, HEIC y JPEG XL usa la extensión de Windows si está o, si no, [ffmpeg](https://ffmpeg.org). Los videos HEVC, AV1 y VP9 necesitan su extensión de Microsoft Store o ffmpeg 6.1 o más nuevo; si no está ninguno, Vistazo te lo dice. Con la extensión van como cualquier otro. Con ffmpeg se ven igual, pero gastan bastante más, tardan un poco en abrir y en saltar, y el archivo no se puede renombrar ni borrar desde otro programa mientras está abierto (Supr sí funciona).

De audio abre MP3, M4A, AAC, FLAC, WAV, WMA y AMR sin instalar nada. Para OGG, Opus, AIFF, AC3, DTS, APE, WavPack y otros usa Windows si puede o, si no, ffmpeg. Lo mismo con el sonido de un video: si está en AC3, DTS u otro formato que Windows no conoce y no tenés ffmpeg, el título de la ventana te avisa.

## Compilar

Usa el compilador que ya trae Windows. Con Vistazo cerrado:

```powershell
powershell -ExecutionPolicy Bypass -File .\compilar.ps1
```

El instalador se arma desde el [repositorio de Clipeo](https://github.com/Frickyy/Clipeo/tree/main/instalador).

## Licencia

El código de Vistazo es libre, con licencia [MIT](LICENSE).
