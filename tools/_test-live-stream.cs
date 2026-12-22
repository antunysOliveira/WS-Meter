// Replays real captures in growing pieces through LiveStream and checks after every piece
// that it equals parsing the whole file from scratch (what the meter did before).
using System;
using System.Collections.Generic;
using System.IO;

namespace WSEngine
{
    static class TestLiveStream
    {
        static int Main(string[] args)
        {
            int failed = 0, files = 0, steps = 0, rebuilds = 0;
            var rnd = new Random(7);
            string tmp = Path.GetTempFileName();
            for (int a = 1; a < args.Length; a++)
            {
                byte[] all = File.ReadAllBytes(args[a]);
                if (all.Length == 0) continue;
                string ip = args[0] == "-" ? PcapngReader.AutoDetectServerIp(args[a]) : args[0];
                if (ip == null) continue;
                File.WriteAllBytes(tmp, new byte[0]);
                var live = new LiveStream(tmp, ip);
                int pos = 0, n = 12;
                string error = null;
                var seen = new HashSet<long>();
                for (int i = 1; i <= n && error == null; i++)
                {
                    int end = i == n ? all.Length : Math.Min(all.Length, pos + rnd.Next(1, 2 * all.Length / n));
                    using (var fs = new FileStream(tmp, FileMode.Append)) fs.Write(all, pos, end - pos);
                    pos = end;
                    live.Update();
                    string diag;
                    error = Compare(TlvSplit.Parse(PcapngReader.ReadTcp(tmp, ip, out diag)).Messages, live.Messages);
                    var keys = new HashSet<long>();
                    foreach (var m in live.Messages) if (!keys.Add(m.Key)) error = error ?? "chave repetida";
                    steps++;
                }
                files++;
                rebuilds += live.Rebuilds;
                if (error != null) { failed++; Console.WriteLine("FALHA " + Path.GetFileName(args[a]) + ": " + error); }
            }
            File.Delete(tmp);
            Console.WriteLine("{0} capturas, {1} etapas, {2} releituras completas, {3} falhas", files, steps, rebuilds, failed);
            return failed == 0 && files > 0 ? 0 : 1;
        }

        static string Compare(List<TlvMessage> want, List<TlvMessage> got)
        {
            if (want.Count != got.Count) return "esperava " + want.Count + " mensagens, veio " + got.Count;
            for (int i = 0; i < want.Count; i++)
            {
                TlvMessage w = want[i], g = got[i];
                bool same = w.Time == g.Time && w.Tag == g.Tag && w.ClientToServer == g.ClientToServer
                    && w.Key == g.Key && w.Index == g.Index && w.Body.Length == g.Body.Length;
                for (int k = 0; same && k < w.Body.Length; k++) same = w.Body[k] == g.Body[k];
                if (!same) return "mensagem " + i + " diferente (tag " + w.Tag + " / " + g.Tag + ")";
            }
            return null;
        }
    }
}
