# Regressao: a cura conta para quem CUROU, nao para quem recebeu.
# Compara a soma do tag=99 por curador com a aba "Restaurador" do placar do jogo (tag=554).
# O placar desconta a cura que sobra, entao a soma nunca pode ficar abaixo dele.
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
$probe = @'
using System;
using System.Collections.Generic;
using System.Linq;
using WSEngine;

class TestHeal {
    static int fail = 0;
    static void Check(string name, bool ok) { Console.WriteLine("  [" + (ok ? "OK  " : "FAIL") + "] " + name); if (!ok) fail++; }
    static byte[] Heal(uint amount, uint target, uint healer) {
        var b = new byte[13];
        BitConverter.GetBytes(amount).CopyTo(b, 1); BitConverter.GetBytes(target).CopyTo(b, 5); BitConverter.GetBytes(healer).CopyTo(b, 9);
        return b;
    }
    static int Main() {
        var got = new List<HealEvent>();
        var d = new Tag99HealDecoder(); d.OnHeal += h => got.Add(h);
        d.Feed(new List<TlvMessage> { new TlvMessage { Tag = 99, Body = Heal(500, 0x00111111, 0x00222222) }, new TlvMessage { Tag = 99, Body = Heal(70, 0x00111111, 0) } }, DateTime.UtcNow);
        Check("curador em +9, alvo em +5", got.Count == 2 && got[0].SourceId == 0x00222222 && got[0].TargetId == 0x00111111 && got[0].Amount == 500);
        Check("cura sem autor nao ganha dono", got.Count == 2 && got[1].SourceId == 0 && got[1].TargetId == 0x00111111);

        string file = "captures/ws_20260920_212612.pcapng", diag;
        if (!System.IO.File.Exists(file)) { Console.WriteLine("  sem " + file + ": placar nao conferido"); return fail; }
        var r = TlvSplit.Parse(PcapngReader.ReadTcp(file, "", out diag));
        var sum = new Dictionary<uint, long>();
        d = new Tag99HealDecoder(); d.OnHeal += h => { long v; sum.TryGetValue(h.SourceId, out v); sum[h.SourceId] = v + h.Amount; };
        d.Feed(r.Messages, DateTime.UtcNow);
        var board = new List<Tag554Decoder.Entry>();
        Tag554Decoder.Extract(r.Messages, new Dictionary<uint, string>(), null, board);
        int exact = 0, below = 0;
        foreach (var e in board) {
            long v; sum.TryGetValue(e.EntityId, out v);
            Console.WriteLine("    " + e.Name + " programa " + v + " placar " + e.HealingDoneEffective);
            if (v == e.HealingDoneEffective) exact++; else if (v < e.HealingDoneEffective) below++;
        }
        Check("placar com 10 pessoas", board.Count == 10);
        Check("4 exatas, nenhuma abaixo do placar", exact == 4 && below == 0);
        Console.WriteLine(fail == 0 ? "ALL OK" : "FAILED: " + fail);
        return fail;
    }
}
'@
    $dir = Join-Path $env:TEMP ('ws-heal-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $dir | Out-Null
    try {
        Set-Content "$dir\Test.cs" $probe -Encoding UTF8
        & "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo "/out:$dir\Test.exe" "$dir\Test.cs" `
            src\Reassembly.cs src\TlvSplit.cs src\Lz4.cs src\Tag99HealDecoder.cs src\Tag554Decoder.cs /reference:System.Core.dll
        if ($LASTEXITCODE -ne 0) { throw "compile failed" }
        & "$dir\Test.exe"
        $code = $LASTEXITCODE
    } finally { Remove-Item -Recurse -Force $dir }
    exit $code
} finally { Pop-Location }
