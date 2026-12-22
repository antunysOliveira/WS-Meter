# Compila e roda o teste de remontagem TCP (nao precisa do jogo nem de captura).
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $env:TEMP 'ws-test-reassembly.exe'
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $csc /nologo "/out:$exe" "$PSScriptRoot\_test-reassembly.cs" "$root\src\Reassembly.cs" "$root\src\TlvSplit.cs" "$root\src\Lz4.cs"
if ($LASTEXITCODE -ne 0) { exit 1 }
& $exe
exit $LASTEXITCODE
