# Vistazo

[Español](README.md) · **English**

A light video and audio player and photo viewer for 64-bit Windows 10 and 11. Video and audio play at x0.25, x0.5, x0.75, x1, x1.25, x1.5, x2 or x4, and both pausing and changing speed are immediate.

## Install

Download [Vistazo-Instalador.exe](https://github.com/Frickyy/Vistazo/releases/latest/download/Vistazo-Instalador.exe) and open it. It does not ask for administrator rights. If Windows shows a blue warning, that is because it is not signed: **More info → Run anyway**. The same installer also carries [Clipeo](https://github.com/Frickyy/Clipeo/blob/main/README.en.md) and [Cortazo](https://github.com/Frickyy/Cortazo/blob/main/README.en.md), in case you want them, and if you already have an older version of any of them it offers to update it. Each one then shows up in Start and is uninstalled separately from **Settings → Apps**. Updating keeps your settings.

If you would rather not install it, download `Vistazo.zip` from the [latest release](https://github.com/Frickyy/Vistazo/releases/latest) and unzip it into its own folder, for example `C:\Vistazo`. Since the program is not signed, Windows may show a warning the first time: **More info** → **Run anyway**.

**Do you find Vistazo useful?** It is free and has no ads. If you like, you can support it on [Cafecito](https://cafecito.app/Fricky) or [Ko-fi](https://ko-fi.com/Frickyy).

## Use

It starts in Spanish if your Windows is in Spanish, and in English otherwise. To change it, right-click the window and pick **Español** or **English**.

The arrows on the bar take you to the next video, photo or audio file in the same folder. If you have the folder open in File Explorer it follows that order; if not, it goes by name.

On photos and paused videos you can zoom with the wheel and drag the picture around. When you resume, the video goes back to its full view.

Volume goes from 1 to 100. On closing, the volume and mute are saved in `vistazo.ini`, next to the program, and come back the same next time. So do the window's size and place, and whether it was maximised or full screen.

It uses Windows' decoders and the graphics card, so there is nothing to install. With the window minimised only the sound goes on and it uses almost nothing. Open `Vistazo.exe` and drop a video, a photo or an audio file on the window, or use **Open with** from File Explorer.

| Key | What it does |
| --- | --- |
| Space or click | Play or pause |
| `,` and `.` | Pause and go to the previous or next frame |
| Wheel | Zoom on photos and paused videos |
| Drag while zoomed | Move the picture |
| `-` and `+` | Change speed |
| ← and → | In a video, jump 5 seconds; in a photo, go to the next one |
| Page Up and Page Down, or Ctrl + ← and → | Previous or next file in the folder |
| ↑ and ↓ | Volume |
| M | Mute |
| F or double click | Full screen (Esc to leave) |
| Mouse to the top right, in full screen | Buttons to minimise, leave full screen and close |
| Delete | Send the file to the recycle bin and go to the next one |
| Ctrl + O | Open a video, a photo or an audio file |

It opens JPG, PNG, GIF (animated too), BMP and TIFF photos. For WebP, AVIF, HEIC and JPEG XL it uses the Windows extension if present or, if not, [ffmpeg](https://ffmpeg.org). HEVC, AV1 and VP9 videos need their Microsoft Store extension or ffmpeg 6.1 or newer; if neither is there, Vistazo tells you. With the extension they play like any other. With ffmpeg they look the same, but use quite a bit more, take a moment to open and to jump, and the file cannot be renamed or deleted from another program while it is open (Delete does work).

For audio it opens MP3, M4A, AAC, FLAC, WAV, WMA and AMR with nothing to install. For OGG, Opus, AIFF, AC3, DTS, APE, WavPack and others it uses Windows if it can or, if not, ffmpeg. The same goes for a video's sound: if it is in AC3, DTS or another format Windows does not know and you do not have ffmpeg, the window title tells you.

## Building

It uses the compiler that comes with Windows. With Vistazo closed:

```powershell
powershell -ExecutionPolicy Bypass -File .\compilar.ps1
```

The installer is built from the [Clipeo repository](https://github.com/Frickyy/Clipeo/tree/main/instalador).

## License

Vistazo's code is free, under the [MIT](LICENSE) license.
