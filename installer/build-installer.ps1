param(
    [string]$IsccPath = 'D:\tools\InnoSetup6\ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csproj = Join-Path $root 'src\LiuliIsle\LiuliIsle.csproj'
[xml]$xml = Get-Content -LiteralPath $csproj -Encoding UTF8
$version = $xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

$islSrc = Join-Path $PSScriptRoot 'ChineseSimplified.isl'
$islDst = Join-Path (Split-Path $IsccPath -Parent) 'Languages\ChineseSimplified.isl'
if (-not (Test-Path -LiteralPath $islDst) -and (Test-Path -LiteralPath $islSrc)) {
    Copy-Item -LiteralPath $islSrc -Destination $islDst -Force
}

& $IsccPath "/DAppVersion=$version" (Join-Path $PSScriptRoot 'LiuliIsle.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$out = Join-Path $root "dist\installer\LiuliIsle-Setup-$version.exe"
Write-Host "Installer built: $out ($((Get-Item -LiteralPath $out).Length) bytes)"
