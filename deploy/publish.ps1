# Builds the program for another computer: one folder with the program and the .NET 9 runtime it needs, so nothing
# else has to be installed there except SQL Server (on the server computer only). Then, if Inno Setup 6 is installed,
# packs that folder into one setup file (artifacts\AlRaedSales-Setup.exe).
# A new installation connects to LocalDB (deploy\defaults.json), so the setup file installs SqlLocalDB.msi on a machine
# without it. The msi (not kept in Git, ~60 MB) is taken from -LocalDbMsi, deploy\prereq or the desktop.
#   powershell -ExecutionPolicy Bypass -File deploy\publish.ps1
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\AlRaedSales'),
    [string]$LocalDbMsi = ''
)
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\src\AlRaedSales\AlRaedSales.csproj'
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true -o $Output -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
Copy-Item (Join-Path $PSScriptRoot 'defaults.json') $Output   # a copied program folder also starts on LocalDB
Write-Host "Program folder: $((Resolve-Path $Output).Path)"

$prereq = Join-Path $PSScriptRoot '..\artifacts\prereq'
if (Test-Path $prereq) { Remove-Item $prereq -Recurse -Force }
$msi = @($LocalDbMsi, (Join-Path $PSScriptRoot 'prereq\SqlLocalDB.msi'),
         (Join-Path ([Environment]::GetFolderPath('Desktop')) 'SqlLocalDB.msi')) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
if ($msi) {
    New-Item -ItemType Directory -Force $prereq | Out-Null
    Copy-Item -LiteralPath $msi (Join-Path $prereq 'SqlLocalDB.msi')
    Write-Host "LocalDB installer included: $msi"
} else {
    throw 'SqlLocalDB.msi not found (give -LocalDbMsi, or put it in deploy\prereq): the setup file needs it.'
}

# The activation key generator, for the seller only: its own folder, never in the setup file. It reads the private key
# (private-key.txt) from beside itself or from %LOCALAPPDATA%\AlRaedSales.KeyGen; the key is never copied here.
$keygen = Join-Path $PSScriptRoot '..\artifacts\KeyGen'
if (Test-Path $keygen) { Remove-Item $keygen -Recurse -Force }
dotnet publish (Join-Path $PSScriptRoot '..\src\AlRaedSales.KeyGen\AlRaedSales.KeyGen.csproj') -c Release -r win-x64 --self-contained true `
    -o $keygen -p:DebugType=None -p:DebugSymbols=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (KeyGen) failed ($LASTEXITCODE)" }
Write-Host "Key generator: $((Resolve-Path $keygen).Path)"

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc (Join-Path $PSScriptRoot 'AlRaedSales.iss')
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
} else {
    Write-Host 'Inno Setup 6 is not installed: the program folder above can be copied as it is, or install Inno Setup and run again.'
}
