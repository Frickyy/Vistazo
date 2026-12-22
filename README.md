# Vistazo

Reproductor de video y visor de fotos liviano para Windows 10 y 11 de 64 bits. Los videos van a x0.25, x0.5, x0.75, x1, x1.25, x1.5, x2 o x4, y tanto pausar como cambiar de velocidad es inmediato.

## Instalar

Bajá `Vistazo.zip` de la [última versión](https://github.com/Frickyy/Vistazo/releases/latest) y descomprimilo en una carpeta propia, por ejemplo `C:\Vistazo`. Como el programa no está firmado, la primera vez Windows puede mostrar un aviso: **Más información** → **Ejecutar de todas formas**.

## Usar

Con las flechas de la barra pasás al video o la foto de al lado en la misma carpeta. Si tenés la carpeta abierta en el Explorador, sigue ese orden; si no, va por nombre.

En las fotos y en los videos en pausa podés hacer zoom con la ruedita y mover la imagen arrastrándola. Al seguir reproduciendo, el video vuelve a verse entero.

El volumen va de 1 a 100. Al cerrar, el volumen y el silencio se guardan en `vistazo.ini`, junto al programa, y vuelven igual la próxima vez.

Usa los decodificadores de Windows y la placa de video, así que no hay que instalar nada. Con la ventana minimizada sigue solo el sonido y casi no gasta. Abrí `Vistazo.exe` y arrastrá un video o una foto a la ventana, o usá **Abrir con** desde el Explorador.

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
| Ctrl + O | Abrir un video o una foto |

Abre fotos JPG, PNG, GIF (también animados), BMP y TIFF. Para WebP, AVIF, HEIC y JPEG XL usa la extensión de Windows si está o, si no, [ffmpeg](https://ffmpeg.org). Los videos HEVC necesitan la extensión de Microsoft Store.

## Compilar

Usa el compilador que ya trae Windows. Con Vistazo cerrado:

```powershell
powershell -ExecutionPolicy Bypass -File .\compilar.ps1
```
