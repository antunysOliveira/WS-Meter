// Teste ponta a ponta de pausar/continuar/zerar: abre o MainForm real (fora da tela)
// com um dumpcap falso que grava 10 hits de 1000 por captura.
// Rodar: tools\_test-pause-resume.ps1  (feche o WS-engine antes: parar a captura
// encerra todos os dumpcap.exe da maquina)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace WSEngine
{
    static class PauseResumeTest
    {
        const uint Me = 0x00692DA2, Pet = 0x0BEC0001, Mob = 0x0BEC802C;
        const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        static MainForm form;
        static int failures;

        // ---- dumpcap falso ----
        static int FakeDumpcap(string[] a)
        {
            if (a.Contains("-D")) { Console.WriteLine("1. \\Device\\NPF_{TEST} (Ethernet)"); return 0; }
            string path = a[Array.IndexOf(a, "-w") + 1];
            // O pet so "nasce" na primeira captura; nas seguintes so ataca.
            string flag = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pet-spawned");
            bool spawn = !File.Exists(flag);
            File.WriteAllText(flag, "");
            System.Threading.Thread.Sleep(900);   // passa da folga de 0,5s do reset
            using (var w = new BinaryWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)))
            {
                Block(w, 0x0A0D0D0A, new byte[] { 0x4D, 0x3C, 0x2B, 0x1A, 1, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255 });
                Block(w, 1, new byte[] { 1, 0, 0, 0, 0, 0, 4, 0 });
                uint seq = 1000;
                if (spawn) Packet(w, ref seq, Spawn());
                for (int i = 0; i < 9; i++) Packet(w, ref seq, Dmg(Me));
                Packet(w, ref seq, Dmg(Pet));
                w.Flush();
                System.Threading.Thread.Sleep(60000);
            }
            return 0;
        }

        static byte[] Dmg(uint att)
        {
            return new byte[] { 0xAB, 0x03, 0x0D }.Concat(BitConverter.GetBytes(1000u)).Concat(BitConverter.GetBytes(att))
                .Concat(BitConverter.GetBytes(Mob)).Concat(new byte[] { 0x11 }).ToArray();
        }

        static byte[] Spawn()
        {
            int tid = Enumerable.Range(1, 65535).First(t => SummonRegistry.Get(t) != null);
            var b = new byte[46];
            BitConverter.GetBytes((ushort)tid).CopyTo(b, 0);
            BitConverter.GetBytes(Pet).CopyTo(b, 2);
            BitConverter.GetBytes(500).CopyTo(b, 14);
            BitConverter.GetBytes(Me).CopyTo(b, 35);
            return new byte[] { 26, 46 }.Concat(b).ToArray();
        }

        static void Block(BinaryWriter w, uint type, byte[] body)
        {
            int pad = (4 - body.Length % 4) % 4;
            uint len = (uint)(12 + body.Length + pad);
            w.Write(type); w.Write(len); w.Write(body); w.Write(new byte[pad]); w.Write(len);
        }

        static void Packet(BinaryWriter w, ref uint seq, byte[] data)
        {
            var f = new byte[54 + data.Length];
            f[12] = 0x08; f[14] = 0x45; f[17] = (byte)(40 + data.Length); f[23] = 6;
            new byte[] { 79, 127, 137, 247, 192, 168, 1, 4 }.CopyTo(f, 26);
            f[34] = 15103 >> 8; f[35] = 15103 & 0xFF; f[36] = 0xC3; f[37] = 0x50;
            for (int i = 0; i < 4; i++) f[38 + i] = (byte)(seq >> (24 - 8 * i));
            f[46] = 0x50; f[47] = 0x18;
            data.CopyTo(f, 54);
            seq += (uint)data.Length;
            ulong us = (ulong)((DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds * 1000);
            var m = new MemoryStream(); var bw = new BinaryWriter(m);
            bw.Write(0u); bw.Write((uint)(us >> 32)); bw.Write((uint)us);
            bw.Write((uint)f.Length); bw.Write((uint)f.Length); bw.Write(f);
            Block(w, 6, m.ToArray());
        }

        // ---- acesso ao MainForm ----
        static object Get(string field) { return typeof(MainForm).GetField(field, F).GetValue(form); }
        static void Set(string field, object v) { typeof(MainForm).GetField(field, F).SetValue(form, v); }
        static object Call(string method, params object[] a) { return typeof(MainForm).GetMethod(method, F).Invoke(form, a); }
        static void Cmd(string c) { Call("HandleUiCommand", c, "{}"); }
        static void Pump(double sec)
        {
            var end = DateTime.UtcNow.AddSeconds(sec);
            while (DateTime.UtcNow < end) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
        }

        // Mesmo total que o ranking mostra: acumulado + captura em andamento.
        static long Total(uint id)
        {
            long t;
            ((Dictionary<uint, long>)Get("_accumAttackerSum")).TryGetValue(id, out t);
            if ((bool)Call("IsCapturing"))
            {
                double from = (double)Get("resetAtTime");
                var ev = (List<MainForm.CombatEvent>)Call("ExtractCombat", Get("curFrames"));
                t += ev.Where(e => e.Attacker == id && e.Time >= from).Sum(e => (long)e.Amount);
            }
            return t;
        }

        static void Check(string name, object got, object want)
        {
            bool ok = Equals(got, want);
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name + " - esperado " + want + ", obtido " + got);
        }

        static double BoutSeconds() { return (DateTime.UtcNow - (DateTime)Get("fightBoutStart")).TotalSeconds; }

        [STAThread]
        static int Main(string[] args)
        {
            if (Path.GetFileName(Assembly.GetExecutingAssembly().Location).Equals("dumpcap.exe", StringComparison.OrdinalIgnoreCase))
                return FakeDumpcap(args);
            try { return RunAll(); }
            catch (Exception ex) { Console.WriteLine("ERRO " + ex); return 2; }
            finally { if (form != null) { try { Cmd("stop-capture"); } catch { } } }
        }

        static int RunAll()
        {
            form = new MainForm { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-20000, -20000) };
            form.Show();
            // Jogo real aberto ou nao: o teste controla o ciclo sozinho.
            var pm = (ProcessMonitor)Get("_pm"); pm.Stop();
            Pump(0.3);
            Cmd("stop-capture"); Pump(0.6);
            File.Delete(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fake", "pet-spawned"));
            Cmd("reset");

            Cmd("start-capture"); Pump(3);
            Check("captura 1 (9 meus + 1 do pet)", Total(Me), 10000L);

            double before = BoutSeconds();
            Cmd("stop-capture"); Pump(2.5);
            Check("pausado mantem o dano", Total(Me), 10000L);

            Cmd("start-capture");
            double resumed = BoutSeconds();
            Check("cronometro nao conta a pausa", resumed - before < 1.0, true);
            Pump(3);
            Check("continuar soma, pet segue com o dono", Total(Me), 20000L);

            Call("RotateCapture", 31L * 1024 * 1024); Pump(4);
            Check("rotacao automatica nao zera", Total(Me), 30000L);

            Call("OnGameStopped", 1); Call("OnGameStarted", 2); Pump(3);
            Check("reinicio do jogo nao zera", Total(Me), 40000L);

            // Dano que chegou depois do ultimo poll tambem entra na pausa.
            Cmd("stop-capture"); Pump(0.6);
            Cmd("start-capture"); ((Timer)Get("liveTimer")).Stop(); Pump(2);
            Cmd("stop-capture"); Pump(0.6);
            Check("ultimos hits antes da pausa contam", Total(Me), 50000L);

            Cmd("reset"); Pump(0.3);
            Check("reset pausado zera", Total(Me), 0L);
            Cmd("start-capture"); Pump(3);
            Check("apos reset comeca do zero", Total(Me), 10000L);
            Cmd("reset"); Pump(1);
            Check("reset capturando zera", Total(Me), 0L);

            Console.WriteLine(failures == 0 ? "OK" : failures + " falha(s)");
            return failures == 0 ? 0 : 1;
        }
    }
}
