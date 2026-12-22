# Compara a leitura incremental (LiveStream) com a leitura completa, em capturas reais.
# Uso: .\tools\_test-live-stream.ps1 [-Dir captures] [-Max 20]
param([string]$Dir, [int]$Max = 20)
$root = Split-Path -Parent $PSScriptRoot
if (-not $Dir) { $Dir = Join-Path $root 'captures' }
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$exe = Join-Path $env:TEMP 'ws-test-live-stream.exe'
$src = 'Reassembly', 'TlvSplit', 'LiveStream', 'Lz4' | ForEach-Object { "$root\src\$_.cs" }
& $csc /nologo "/out:$exe" "$PSScriptRoot\_test-live-stream.cs" $src
if ($LASTEXITCODE) { exit 1 }
$files = Get-ChildItem $Dir -Filter *.pcapng | Sort-Object Length -Descending | Select-Object -First $Max | ForEach-Object FullName
& $exe - $files
exit $LASTEXITCODE
