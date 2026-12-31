# Tests, publishes and packs the app into dist\UsbSaverForBeyond-Setup-<version>.exe.
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is needed: https://jrsoftware.org/isdl.php' }

function Invoke-Checked([scriptblock]$command) {
    & $command
    if ($LASTEXITCODE) { throw "failed: $command" }
}

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$app = "build\$version-$(Get-Date -Format yyyyMMddHHmmss)"  # a new folder: no files of an earlier build
if (-not $SkipTests) { Invoke-Checked { dotnet test tests -c Release -v q -nologo } }
Invoke-Checked { dotnet publish src\UsbSaverForBeyond -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -p:DebugType=none -o $app -v q -nologo }
Invoke-Checked { dotnet publish src\UsbHelper -c Release -p:DebugType=none -o "$app-usb" -v q -nologo }
Copy-Item "$app-usb\UsbSaverForBeyondUsb.exe" $app
Invoke-Checked { dotnet build src\BeyondEye -c Release -v q -nologo }
Copy-Item src\BeyondEye\bin\Release\net48\BeyondEye.exe $app
Invoke-Checked { & $iscc /Qp "/DVersion=$version" "/DApp=$app" installer.iss }
Write-Output "built: $PSScriptRoot\dist\UsbSaverForBeyond-Setup-$version.exe"
