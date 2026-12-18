# Compila o Conversor DAV para MP4 e gera o instalador em dist\
# Uso: powershell -ExecutionPolicy Bypass -File build.ps1 [-Ffmpeg C:\caminho\ffmpeg.exe]
# Sem -Ffmpeg, procura ffmpeg.exe na pasta do projeto e na pasta de cima.
param([string]$Ffmpeg)
$ErrorActionPreference = 'Stop'

if (-not $Ffmpeg) {
    $Ffmpeg = @((Join-Path $PSScriptRoot 'ffmpeg.exe'), (Join-Path $PSScriptRoot '..\ffmpeg.exe')) |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Ffmpeg) { throw "Coloque o ffmpeg.exe na pasta do projeto (veja o README) ou use -Ffmpeg C:\caminho\ffmpeg.exe" }
}

$root = $PSScriptRoot
$src = Join-Path $root 'src'
$build = Join-Path $root 'build'
$dist = Join-Path $root 'dist'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force $build, $dist | Out-Null

if (-not (Test-Path $Ffmpeg)) { throw "ffmpeg.exe não encontrado em $Ffmpeg" }

Write-Host "Gerando ícone..."
& (Join-Path $root 'make-icon.ps1') -OutDir $build

$gz = Join-Path $build 'ffmpeg.exe.gz'
if (-not (Test-Path $gz) -or (Get-Item $gz).LastWriteTime -lt (Get-Item $Ffmpeg).LastWriteTime) {
    Write-Host "Compactando ffmpeg..."
    $in = [IO.File]::OpenRead((Resolve-Path $Ffmpeg))
    $out = [IO.File]::Create($gz)
    $z = New-Object IO.Compression.GZipStream $out, ([IO.Compression.CompressionLevel]::Optimal)
    $in.CopyTo($z); $z.Dispose(); $out.Dispose(); $in.Dispose()
}

$common = @('/nologo', '/optimize+', '/target:winexe', '/platform:anycpu', '/codepage:65001',
    "/win32icon:$build\icon.ico", "/win32manifest:$src\app.manifest",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll')

Write-Host "Compilando DavToMp4.exe..."
& $csc @common "/out:$build\DavToMp4.exe" "$src\Shared.cs" "$src\App.cs"
if ($LASTEXITCODE) { throw "Falha ao compilar DavToMp4.exe" }

$setup = Join-Path $dist 'Instalar Conversor DAV para MP4.exe'
Write-Host "Compilando instalador..."
& $csc @common "/out:$setup" "/resource:$build\DavToMp4.exe,DavToMp4.exe" "/resource:$gz,ffmpeg.exe.gz" `
    "/resource:$build\icon.png,icon.png" "$src\Shared.cs" "$src\Setup.cs"
if ($LASTEXITCODE) { throw "Falha ao compilar o instalador" }

$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Pronto: $setup ($mb MB)" -ForegroundColor Green
