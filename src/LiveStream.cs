// ==================== Live capture stream ====================
//
// Feeds the live meter. Reads only the bytes appended to the pcap since the last Update
// and keeps the messages already parsed, so the cost of a poll depends on the new
// traffic and not on how long the capture has been running.
//
// Anything out of the ordinary (new connection, retransmission, lost packet, misaligned
// stream) falls back to parsing every packet again. The result always equals
// PcapngReader.ReadTcp + TlvSplit.Parse over the whole file (tools/_test-live-stream.ps1).

using System.Collections.Generic;

namespace WSEngine
{
    class LiveStream
    {
        readonly string _path, _serverIp;
        PcapngReader.Cursor _cursor;
        List<TcpSegment> _raw = new List<TcpSegment>();       // as captured, never modified
        Dictionary<long, PcapngReader.Flow> _flows;
        Dictionary<long, TlvSplit.Run> _runs;

        public List<TcpSegment> Segs = new List<TcpSegment>();
        public List<TlvMessage> Messages = new List<TlvMessage>();
        public int Rebuilds;
        public string Diag = "";

        public LiveStream(string path, string serverIp) { _path = path; _serverIp = serverIp; }

        public bool IsFor(string path, string serverIp) { return _path == path && _serverIp == serverIp; }

        public double FirstTime { get { return Segs.Count > 0 ? Segs[0].Time : 0; } }
        public double LastTime { get { return Segs.Count > 0 ? Segs[Segs.Count - 1].Time : 0; } }

        public void Update()
        {
            string ip = _serverIp;
            if (string.IsNullOrEmpty(ip))
            {
                // Detection looks at the first MaxScan packets only: settled after that.
                ip = _cursor != null && _cursor.Packets >= PcapngReader.MaxScan
                    ? _cursor.ServerIp : PcapngReader.AutoDetectServerIp(_path);
                if (string.IsNullOrEmpty(ip))
                {
                    Diag = "auto-detect failed: no public remote endpoint found in pcap";
                    return;
                }
            }
            if (_cursor == null || _cursor.ServerIp != ip)
            {
                _cursor = new PcapngReader.Cursor(ip);
                _raw = new List<TcpSegment>();
                Segs = new List<TcpSegment>();
                Messages = new List<TlvMessage>();
                _flows = null;
            }

            var added = _cursor.ReadNew(_path);
            Diag = _cursor.Diag;
            if (added.Count == 0) return;
            _raw.AddRange(added);
            int before = Messages.Count;
            if (_flows == null || !TryAppend(added)) Rebuild();
            else if (Messages.Count != before) TlvSplit.SortByTime(Messages);
        }

        bool TryAppend(List<TcpSegment> added)
        {
            foreach (var raw in added)
            {
                PcapngReader.Flow f;
                TlvSplit.Run run;
                if ((raw.Flags & 0x02) != 0) return false;                                   // SYN: new connection
                if (!_flows.TryGetValue(PcapngReader.FlowKey(raw), out f)) return false;
                long rel = f.LastRel + unchecked((int)(raw.Seq - f.LastSeq));
                if (rel != f.Next) return false;                                             // retransmission or hole
                if (Segs.Count > 0 && raw.Time < Segs[Segs.Count - 1].Time) return false;
                if (!_runs.TryGetValue(TlvSplit.RunKey(f.Conn, raw.ClientToServer), out run) || !run.CanContinue)
                    return false;

                var s = raw.Copy();
                s.Conn = f.Conn;
                s.Rel = rel;
                f.LastRel = rel;
                f.LastSeq = raw.Seq;
                f.Next = rel + raw.Payload.Length;
                Segs.Add(s);
                if (!TlvSplit.Continue(run, s, Messages)) return false;
            }
            return true;
        }

        void Rebuild()
        {
            Rebuilds++;
            var copies = new List<TcpSegment>(_raw.Count);
            foreach (var s in _raw) copies.Add(s.Copy());
            _flows = new Dictionary<long, PcapngReader.Flow>();
            _runs = new Dictionary<long, TlvSplit.Run>();
            Segs = PcapngReader.Reassemble(copies, _flows);

            var old = new Dictionary<long, TlvMessage>();
            foreach (var m in Messages) old[m.Key] = m;
            Messages = TlvSplit.Parse(Segs, _runs).Messages;
            // Same message as before: keep the old object, it carries the opened container.
            for (int i = 0; i < Messages.Count; i++)
            {
                TlvMessage prev, m = Messages[i];
                if (!old.TryGetValue(m.Key, out prev)) continue;
                if (prev.Tag != m.Tag || prev.Time != m.Time || !SameBytes(prev.Body, m.Body)) continue;
                prev.Index = m.Index;
                prev.StreamPos = m.StreamPos;
                Messages[i] = prev;
            }
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
