# Zostaví samostatný (self-contained) Via.Commander.exe pre Windows x64.
# Spustenie:  powershell -ExecutionPolicy Bypass -File .\publish.ps1
# Vyžaduje .NET 8 SDK. Výsledok: .\dist\win-x64\ViaCommander.exe (netreba inštalovať .NET)
$ErrorActionPreference = "Stop"
dotnet test tests/ViaCommander.Core.Tests -c Release
dotnet publish src/ViaCommander.App -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -o dist/win-x64
Write-Host "Hotovo: dist\win-x64\ViaCommander.exe"
