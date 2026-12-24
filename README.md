# ExifTool Menu for Windows

Adds **View Metadata (ExifTool)** to the right-click menu for photos, RAW files, videos, audio, PDFs, Office documents and fonts, and keeps ExifTool updated.

## Install

Run `ExifToolMenu-Setup.exe` and click **Install**. It works on 64-bit and 32-bit Windows 10 and 11, needs no admin rights, and downloads ExifTool (about 11 MB) itself.

On Windows 11 the entry is under **Show more options** (or Shift+right-click).

To remove it, use Settings > Apps > Installed apps > ExifTool Menu, or run the setup file again.

## Updates

When you open a file's metadata and the last check was over a week ago, it checks exiftool.org in the background. A new version must match the SHA-256 checksum published on exiftool.org, and run, before it replaces the old one. To check right away, run the setup file and click **Check for updates**.

This updates ExifTool, not ExifTool Menu itself.

## Command line

`ExifToolMenu-Setup.exe --install | --update | --uninstall`, plus `--quiet` for no messages (exit code 1 means it failed).

## Build

`powershell -ExecutionPolicy Bypass -File build.ps1 -Test` uses the C# compiler included in Windows. File types are listed in `Setup.Extensions` in `ExifToolMenu.cs`.

ExifTool is by Phil Harvey: https://exiftool.org
