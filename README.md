# Subtitle Pusher

A tiny Windows tool that pushes subtitle files to an Android TV over ADB by drag-and-drop — plus a small file manager for the TV folder.

![Main window](screenshots/main.png)

## Features

- Drag and drop one or more files onto the window, or **click the drop area** to pick files
- Sends files to a configurable folder on your Android TV (default `/storage/emulated/0/subtitles`)
- Drop a `.zip` → only the `.srt` files inside are extracted and sent (everything else in the zip is ignored). Regular file drops accept any file type
- Shows per-file success/failure and a final summary
- **Settings**: TV IP (add `:port` if it is not 5555), destination folder, and ADB path (leave blank to use `adb` from PATH)
- **SRT Manager**: browse the files in the TV folder, pull them back to the PC, rename, or delete
- One small `.exe` built on the .NET Framework that ships with Windows — nothing to install
- Settings are saved to `%APPDATA%\SubtitlePusher\settings.ini`

## Screenshots

![Settings](screenshots/settings.png)

![SRT Manager](screenshots/manager.png)

## Requirements

- Windows 10 or 11
- [Android Platform Tools](https://developer.android.com/tools/releases/platform-tools) (`adb`) installed and available in PATH, or set its path manually in Settings
- An Android TV with ADB over Wi-Fi enabled and paired (e.g. `adb connect 192.168.0.3`)

## Usage

1. Run `SubtitlePusher.exe`
2. (Optional) Open **Settings** to change the TV IP, destination folder, or adb path
3. Drag files onto the window or click the drop area to pick them
4. Use **SRT Manager** to list, pull, rename, or delete files in the TV folder
5. Close with the **Close** button, the window X, or Esc

## Build from source

No Visual Studio needed — it compiles with the C# compiler that comes with Windows:

```bat
build.bat
```

## Credits

Built with coding assistance from Command Code (DeepSeek v4.1 Flash).

## License

MIT — see [LICENSE](LICENSE).
