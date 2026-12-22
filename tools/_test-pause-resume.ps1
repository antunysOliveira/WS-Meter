# Compila os mesmos fontes do build.bat + o teste e roda numa pasta temporaria isolada.
$root = Split-Path -Parent $PSScriptRoot
if (Get-Process WS-engine, dumpcap -ErrorAction SilentlyContinue) {
    'Feche o WS-engine/Wireshark antes: o teste encerra qualquer dumpcap.exe.'; exit 1
}
$dir = Join-Path $env:TEMP ('ws-test-pause-' + [guid]::NewGuid().ToString('N'))
$fake = Join-Path $dir 'fake'
New-Item -ItemType Directory -Path $fake | Out-Null
$src = Select-String -Path "$root\build.bat" -Pattern '%~dp0(src\\[^"]+\.cs)"' | ForEach-Object { Join-Path $root $_.Matches[0].Groups[1].Value }
$refs = 'Microsoft.Web.WebView2.Core', 'Microsoft.Web.WebView2.WinForms', 'System.Data.SQLite' | ForEach-Object { "/reference:$root\libs\$_.dll" }
$extra = Select-String -Path "$root\build.bat" -Pattern '/reference:(System[\w.]*\.dll)' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Value }
& 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /nowarn:0649,0414,0219,0169 /platform:anycpu /main:WSEngine.PauseResumeTest "/out:$dir\test.exe" $refs $extra $src "$PSScriptRoot\_test-pause-resume.cs"
if ($LASTEXITCODE -ne 0) { exit 1 }
Copy-Item "$root\libs\*.dll" $dir
Copy-Item "$root\libs\*.dll" $fake
Copy-Item "$dir\test.exe" "$fake\dumpcap.exe"
Copy-Item "$root\assets" $dir -Recurse
if (Test-Path "$root\data") { Copy-Item "$root\data" $dir -Recurse }
$cfg = '{"wiresharkDir":"' + $fake.Replace('\', '\\') + '","interfaceName":"Ethernet","community":{"enabled":false,"url":"","anonKey":""}}'
$cfgDir = $dir
[IO.File]::WriteAllText("$cfgDir\ws-engine.config.json", $cfg)
if (Test-Path "$root\userdata") {
    New-Item -ItemType Directory "$dir\userdata" | Out-Null
    [IO.File]::WriteAllText("$dir\userdata\ws-engine.config.json", $cfg)
}
& "$dir\test.exe" | Out-String -Stream
$code = $LASTEXITCODE
if ($code -eq 0) { Start-Sleep 1; Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue } else { "Pasta do teste: $dir" }
exit $code
