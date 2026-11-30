# Builds a self-contained OpenUsage for Windows into .\dist\OpenUsage
#   dist\OpenUsage\OpenUsage.exe        tray app
#   dist\OpenUsage\cli\openusage.exe    command-line tool
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$FrameworkDependent
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$out = Join-Path $root "dist\OpenUsage"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$sc = if ($FrameworkDependent) { "--self-contained=false" } else { "--self-contained=true" }
$common = @("-c", $Configuration, "-r", $Runtime, $sc, "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "--nologo")

dotnet publish (Join-Path $root "src\OpenUsage.App\OpenUsage.App.csproj") @common -o $out
if ($LASTEXITCODE -ne 0) { throw "app publish failed" }
dotnet publish (Join-Path $root "src\OpenUsage.Cli\OpenUsage.Cli.csproj") @common -o (Join-Path $out "cli")
if ($LASTEXITCODE -ne 0) { throw "cli publish failed" }

Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item -Force
Write-Output "Published to $out"
Get-ChildItem $out -Recurse -Filter *.exe | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName.Substring($out.Length + 1), ($_.Length / 1MB) }
