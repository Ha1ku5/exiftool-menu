# Builds dist\ExifToolMenu-Setup.exe with the C# compiler that ships in Windows. -Test also runs the tests.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpf = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
$refs = '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Xaml.dll',
    "/r:$wpf\WindowsBase.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\PresentationFramework.dll", '/res:Theme.xaml,Theme.xaml'
New-Item -ItemType Directory -Force dist | Out-Null
& $csc /nologo /target:winexe /optimize+ /win32manifest:app.manifest /win32icon:icon.ico $refs /out:dist\ExifToolMenu-Setup.exe ExifToolMenu.cs Ui.cs Tools.cs
if ($LASTEXITCODE) { exit 1 }
if ($Test) {
    $work = Join-Path $env:TEMP 'exiftool-menu-build'
    New-Item -ItemType Directory -Force $work | Out-Null
    $version = (curl.exe -fsSL https://exiftool.org/ver.txt).Trim()
    $sums = (curl.exe -fsSL https://exiftool.org/checksums.txt) -join "`n"
    $sha = [regex]::Match($sums, "SHA2-256\(exiftool-$([regex]::Escape($version))_64\.zip\)= (\w+)").Groups[1].Value
    $zip = "$work\exiftool-$version.zip"
    if (-not (Test-Path $zip)) { curl.exe -fsSL -o $zip "https://sourceforge.net/projects/exiftool/files/exiftool-${version}_64.zip/download" }
    & $csc /nologo /main:Tests $refs /out:$work\Tests.exe ExifToolMenu.cs Ui.cs Tools.cs Tests.cs
    if ($LASTEXITCODE) { exit 1 }
    & $work\Tests.exe $zip $version $sha
    exit $LASTEXITCODE
}
