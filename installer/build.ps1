# Makes artifacts\installer\Fettle-<version>-setup.exe and the test folder for other laptops. Needs the .NET 10 SDK, the C++ part of Visual Studio Build Tools and Inno Setup 6.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed. Get it with: winget install JRSoftware.InnoSetup' }

$app = "$root\artifacts\app"
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
& "$root\src\Fettle.Host\build.cmd" "$root\artifacts\host"
if ($LASTEXITCODE) { throw 'The starter did not build. Get the C++ build tools with: winget install Microsoft.VisualStudio.2022.BuildTools' }
dotnet publish "$root\src\Fettle.App" -c Release -r win-x64 --self-contained -o $app "-p:AppHostSourcePath=$root\artifacts\host\host.exe"
if ($LASTEXITCODE) { throw 'The app did not build.' }

& $iscc /Qp "/DVersion=$version" "$PSScriptRoot\fettle.iss"
if ($LASTEXITCODE) { throw 'The installer did not build.' }

$kit = "$root\artifacts\Fettle-test-kit"
New-Item -ItemType Directory -Force "$kit\app", "$kit\results" | Out-Null
Copy-Item "$app\*" "$kit\app" -Recurse -Force -Exclude *.pdb, *.xml
Copy-Item "$root\testing\*" $kit -Force
Copy-Item "$root\artifacts\installer\Fettle-$version-setup.exe" $kit -Force
Get-Item "$root\artifacts\installer\Fettle-$version-setup.exe" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }, @{ n = 'SHA256'; e = { (Get-FileHash $_).Hash } } | Format-List
