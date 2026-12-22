// Teste de regressao da remontagem TCP: gera pcapng sintetico e confere que
// ReadTcp + TlvSplit recuperam os registros de dano (tag=427) mesmo com rede ruim.
// Rodar: tools\_test-reassembly.ps1
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WSEngine
{
    static class ReassemblyTest
    {
        const uint Isn = 0xFFFFFF00;   // perto do limite: cobre wrap de seq u32
        static int failures = 0;

        class Pkt { public int Port = 50000; public uint Seq; public byte[] Data; public byte Flags = 0x18; }

        // Mensagem tag=427: ab 03 0d + dmg(=n) + att + tgt + flag
        static byte[] Dmg(int n)
        {
            var b = new List<byte> { 0xAB, 0x03, 0x0D };
            b.AddRange(BitConverter.GetBytes((uint)n));
            b.AddRange(BitConverter.GetBytes(0x00692DA2u));
            b.AddRange(BitConverter.GetBytes(0x0BEC802Cu));
            b.Add(0x11);
            return b.ToArray();
        }

        static byte[] Stream(int from, int count)
        {
            return Enumerable.Range(from, count).SelectMany(Dmg).ToArray();
        }

        // Corta em segmentos de `size` bytes; 16 = alinhado com a mensagem, outro = no meio.
        static List<Pkt> Cut(byte[] s, int size, int port)
        {
            var l = new List<Pkt>();
            for (int i = 0; i < s.Length; i += size)
                l.Add(new Pkt { Port = port, Seq = unchecked(Isn + (uint)i), Data = s.Skip(i).Take(size).ToArray() });
            return l;
        }

        static void Block(BinaryWriter w, uint type, byte[] body)
        {
            int pad = (4 - body.Length % 4) % 4;
            uint len = (uint)(12 + body.Length + pad);
            w.Write(type); w.Write(len); w.Write(body); w.Write(new byte[pad]); w.Write(len);
        }

        static string WritePcap(List<Pkt> pkts)
        {
            string path = Path.GetTempFileName();
            using (var w = new BinaryWriter(File.Create(path)))
            {
                Block(w, 0x0A0D0D0A, new byte[] { 0x4D, 0x3C, 0x2B, 0x1A, 1, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255 });
                Block(w, 1, new byte[] { 1, 0, 0, 0, 0, 0, 4, 0 });
                ulong ts = 1000000000;
                foreach (var p in pkts)
                {
                    var f = new byte[54 + p.Data.Length];
                    f[12] = 0x08; f[14] = 0x45;
                    int ipLen = 40 + p.Data.Length;
                    f[16] = (byte)(ipLen >> 8); f[17] = (byte)ipLen; f[23] = 6;
                    new byte[] { 79, 127, 137, 247, 192, 168, 1, 4 }.CopyTo(f, 26);
                    f[34] = 15103 >> 8; f[35] = 15103 & 0xFF;
                    f[36] = (byte)(p.Port >> 8); f[37] = (byte)p.Port;
                    for (int i = 0; i < 4; i++) f[38 + i] = (byte)(p.Seq >> (24 - 8 * i));
                    f[46] = 0x50; f[47] = p.Flags;
                    p.Data.CopyTo(f, 54);
                    ts += 1000;
                    var b = new MemoryStream(); var bw = new BinaryWriter(b);
                    bw.Write(0u); bw.Write((uint)(ts >> 32)); bw.Write((uint)ts);
                    bw.Write((uint)f.Length); bw.Write((uint)f.Length); bw.Write(f);
                    Block(w, 6, b.ToArray());
                }
            }
            return path;
        }

        static void Check(string name, List<Pkt> pkts, IEnumerable<int> expected, IEnumerable<int> mayAlsoHave = null)
        {
            string path = WritePcap(pkts), diag;
            var msgs = TlvSplit.Parse(PcapngReader.ReadTcp(path, "79.127.137.247", out diag)).Messages;
            File.Delete(path);
            var got = msgs.Where(m => m.Tag == 427 && m.Length == 13).Select(m => (int)BitConverter.ToUInt32(m.Body, 0)).OrderBy(x => x).ToList();
            var exp = expected.OrderBy(x => x).ToList();
            bool ok = mayAlsoHave == null
                ? got.SequenceEqual(exp)
                : !exp.Except(got).Any() && !got.Except(mayAlsoHave).Any() && got.Distinct().Count() == got.Count;
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name + " — esperado " + exp.Count + ", obtido " + got.Count);
        }

        static int Main()
        {
            var all = Enumerable.Range(1, 100);
            Check("em ordem", Cut(Stream(1, 100), 23, 50000), all);

            var p = Cut(Stream(1, 100), 23, 50000);
            var t = p[20]; p[20] = p[21]; p[21] = t;
            Check("fora de ordem", p, all);

            p = Cut(Stream(1, 100), 23, 50000);
            p.Insert(25, p[20]);
            Check("retransmissao duplicada", p, all);

            p = Cut(Stream(1, 100), 23, 50000);
            p.Insert(21, new Pkt { Seq = unchecked(p[21].Seq - 1), Data = new byte[1] });
            Check("keep-alive de 1 byte", p, all);

            // Bytes 230..252 perdidos de vez: morrem as mensagens 15 e 16. A proxima
            // fronteira segmento/mensagem e o byte 368 (23*16), logo volta na 24.
            p = Cut(Stream(1, 100), 23, 50000);
            p.RemoveAt(10);
            Check("pacote perdido, ressincroniza", p, all.Where(n => n <= 14 || n >= 24));

            p = Cut(Stream(1, 100), 23, 50000);
            p.RemoveAt(0);
            // O minimo e a msg 24 (1a fronteira alinhada); realinhar antes e bonus, inventar dano nao.
            Check("captura comeca no meio da mensagem", p, all.Where(n => n >= 24), all);

            var a = Cut(Stream(1, 50), 23, 50000); var c = Cut(Stream(51, 50), 23, 50001);
            Check("duas conexoes intercaladas", a.Zip(c, (x, y) => new[] { x, y }).SelectMany(x => x).ToList(), all);

            // Reconexao reutilizando a porta com seq totalmente diferente.
            p = Cut(Stream(1, 50), 23, 50000);
            p.Add(new Pkt { Seq = 4999, Flags = 0x12, Data = new byte[0] });
            var n2 = Cut(Stream(51, 50), 23, 50000);
            foreach (var q in n2) q.Seq = unchecked(q.Seq - Isn + 5000);
            p.AddRange(n2);
            Check("reconexao na mesma porta", p, all);

            Console.WriteLine(failures == 0 ? "OK" : failures + " falha(s)");
            return failures == 0 ? 0 : 1;
        }
    }
}
