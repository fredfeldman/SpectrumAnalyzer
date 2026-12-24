# Makes a zip in artifacts that runs on a PC without .NET: powershell -File tools\release.ps1
# It publishes nothing.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version
$name = "SpectrumAnalyzer-$version-win-x64"
$folder = "$root\artifacts\$name"
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }

dotnet publish "$root\src\SpectrumAnalyzer.App" -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=en -v q -o $folder
if ($LASTEXITCODE) { throw 'The build failed.' }
Remove-Item "$folder\*.pdb", "$folder\*.xml"

# The licenses go along: GPL for the program, MIT for .NET. Those of the HackRF libraries are in native\hackrf.
Copy-Item "$root\LICENSE" "$folder\LICENSE.txt"
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item "$dotnet\LICENSE.txt" "$folder\DOTNET-LICENSE.txt"
Copy-Item "$dotnet\ThirdPartyNotices.txt" "$folder\DOTNET-NOTICES.txt"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = [IO.Compression.ZipFile]::OpenRead((Get-Item "$root\packages\UILibrary.Wpf.*.nupkg").FullName)
try { [IO.Compression.ZipFileExtensions]::ExtractToFile($package.GetEntry('THIRD-PARTY-NOTICES.txt'), "$folder\UILIBRARY-NOTICES.txt") }
finally { $package.Dispose() }
@"
Spectrum Analyzer $version

Unpack all of the folder and start SpectrumAnalyzer.exe. It needs Windows x64, and nothing to install.
Without a radio, choose the simulated one.

HackRF works as it is. bladeRF, SDRplay, RTL-SDR and Airspy need the software of their makers, or SDRangel.
It only receives. License: GPL-3.0-or-later, see LICENSE.txt.
Source code: https://github.com/fredfeldman/SpectrumAnalyzer, with RadioLibrary and UILibrary from the same account.
"@ | Set-Content "$folder\README.txt" -Encoding utf8

$zip = "$root\artifacts\$name.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive $folder $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
# With a plain line feed: sha256sum -c takes a carriage return for a part of the name
"$hash  $name.zip`n" | Set-Content "$root\artifacts\SHA256SUMS.txt" -Encoding ascii -NoNewline
"{0}: {1:0.0} MB, SHA-256 {2}" -f $zip, ((Get-Item $zip).Length / 1MB), $hash
