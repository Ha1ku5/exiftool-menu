# ExifTool Menu for Windows

Adds **View/Edit Metadata (ExifTool)** to the right-click menu for photos, RAW files, videos, audio, PDFs, Office documents and fonts, and keeps ExifTool updated.

## What it does

The window lists a file's metadata and follows your Windows light or dark mode and accent color. Double-click a value, or click its pencil, to edit it. The menus cover the rest, for one file, all selected files or a whole folder:

- **File:** rename and sort files by date, camera or any tag, with a preview first; export to CSV, JSON, XML, HTML or text; import edits; extract previews and cover art; create XMP sidecars
- **Edit:** common details, any tag, copy from another file, remove all metadata, restore backups
- **Dates:** shift or set dates, match Windows file dates to the date taken
- **Location:** set or remove a location, geotag from a GPS track, export a track
- **View:** show unknown tags, raw values, or timed data in videos
- **Tools:** compare, check and repair metadata, or run any ExifTool command

Edits keep the original as `name.jpg_original` unless you untick the backup box. ExifTool can read more types than it can edit: MP3 and Office files, for example, are read-only.

## Install

1. [Download ExifToolMenu-Setup.exe](https://github.com/Ha1ku5/exiftool-menu/releases/latest/download/ExifToolMenu-Setup.exe)
2. Open it and click **Install**.

The installer is not signed, so Windows may show a "Windows protected your PC" box. If you trust this download, click **More info**, then **Run anyway**.

It works on 64-bit and 32-bit Windows 10 and 11, needs no admin rights, and downloads ExifTool (about 11 MB) itself.

On Windows 11 the entry is under **Show more options** (or Shift+right-click).

### Uninstall

Open **ExifTool Menu** from the Start menu and click **Uninstall**, or use Settings > Apps > Installed apps > ExifTool Menu.

## Updates

When you open a file's metadata and the last check was over a week ago, it checks exiftool.org in the background. A new version must match the SHA-256 checksum published on exiftool.org, and run, before it replaces the old one. To check right away, open **ExifTool Menu** from the Start menu and click **Check for updates**.

ExifTool Menu itself is checked once a day against this GitHub page. When there is a new version, **Update available** appears in the bottom corner of the window. Click it to download and install that version, which must match the SHA-256 checksum GitHub publishes. Nothing is installed until you click.

Versions before 1.3.0 don't have this. To update those, close the windows, [download the latest setup file](https://github.com/Ha1ku5/exiftool-menu/releases/latest/download/ExifToolMenu-Setup.exe), open it and click **Update**.

## Command line

`ExifToolMenu-Setup.exe --install | --update | --uninstall`, plus `--quiet` for no messages (exit code 1 means it failed).

## Build

`powershell -ExecutionPolicy Bypass -File build.ps1 -Test` uses the C# compiler included in Windows. File types are listed in `Setup.Extensions` in `ExifToolMenu.cs`, the menu operations are in `Tools.cs`, and the look is in `Theme.xaml` and `Ui.cs`.

To publish a new version, update the two version numbers at the top of `ExifToolMenu.cs` and the text in `release-notes.md`, then push a tag such as `v1.2.0`. GitHub builds, tests and publishes the installer.

ExifTool is by Phil Harvey: https://exiftool.org
