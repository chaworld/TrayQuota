# Builds a self-contained TrayQuota into .\dist\TrayQuota
#   dist\TrayQuota\TrayQuota.exe        tray app
#   dist\TrayQuota\cli\trayquota.exe    command-line tool
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$FrameworkDependent
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$out = Join-Path $root "dist\TrayQuota"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$sc = if ($FrameworkDependent) { "--self-contained=false" } else { "--self-contained=true" }
$common = @("-c", $Configuration, "-r", $Runtime, $sc, "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "--nologo")

dotnet publish (Join-Path $root "src\TrayQuota.App\TrayQuota.App.csproj") @common -o $out
if ($LASTEXITCODE -ne 0) { throw "app publish failed" }
dotnet publish (Join-Path $root "src\TrayQuota.Cli\TrayQuota.Cli.csproj") @common -o (Join-Path $out "cli")
if ($LASTEXITCODE -ne 0) { throw "cli publish failed" }

Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item -Force
Write-Output "Published to $out"
Get-ChildItem $out -Recurse -Filter *.exe | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName.Substring($out.Length + 1), ($_.Length / 1MB) }
