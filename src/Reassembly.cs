// ==================== Reassembly layer ====================
//
// Reads pcapng files and produces per-direction TCP payload streams. Also owns
// RawDump — writing the reassembled streams to disk for the offline replay harness.
// Fase 3 will replace the file-poll driven flow with live SharpPcap capture, but the
// interface (TcpSegment list) stays the same.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WSEngine
{
    class TcpSegment
    {
        public double Time;
        public bool ClientToServer;
        public byte[] Payload;
        public uint Seq;
        public byte Flags;       // TCP header byte 13: FIN=0x01, SYN=0x02, RST=0x04, PSH=0x08, ACK=0x10
        public int Conn;         // connection id (new one per remote/local port pair and per SYN)
        public bool Gap;         // true: bytes missing (never captured) right before this segment
        public long Rel;         // position of the first payload byte inside its connection+direction

        public TcpSegment Copy() { return (TcpSegment)MemberwiseClone(); }
    }

    static class PcapngReader
    {
        public const int MaxScan = 8000;   // packets: enough to identify dominant peer, cheap on big pcaps

        // Scan pcap headers to identify dominant remote TCP endpoint (non-RFC1918,
        // non-loopback). Used when caller passes empty/null serverIp — Warspear's
        // game server IP changes across patches, so hardcoding is brittle. Picks
        // endpoint with most TCP bytes (server always dominates traffic in a game
        // capture). Returns null if pcap is empty or contains only local traffic.
        public static string AutoDetectServerIp(string path)
        {
            byte[] all;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    all = ms.ToArray();
                }
            }
            catch { return null; }

            var v4Bytes = new Dictionary<string, long>();
            var v6Bytes = new Dictionary<string, long>();
            int pos = 0;
            int scanned = 0;
            while (pos + 12 <= all.Length && scanned < MaxScan)
            {
                if (pos + 8 > all.Length) break;
                uint blockType = BitConverter.ToUInt32(all, pos);
                uint blockLen  = BitConverter.ToUInt32(all, pos + 4);
                if (blockLen < 12 || pos + (int)blockLen > all.Length) break;
                if (blockType == 0x00000006u)
                {
                    scanned++;
                    uint capLn = BitConverter.ToUInt32(all, pos + 20);
                    int dataStart = pos + 28;
                    if (capLn >= 14 && dataStart + capLn <= pos + blockLen)
                    {
                        ushort etherType = (ushort)((all[dataStart + 12] << 8) | all[dataStart + 13]);
                        if (etherType == 0x0800 && capLn >= 34)
                        {
                            int ipStart = dataStart + 14;
                            byte proto = all[ipStart + 9];
                            if (proto == 6)
                            {
                                int ipTotalLen = (all[ipStart + 2] << 8) | all[ipStart + 3];
                                string srcIp = string.Format("{0}.{1}.{2}.{3}", all[ipStart + 12], all[ipStart + 13], all[ipStart + 14], all[ipStart + 15]);
                                string dstIp = string.Format("{0}.{1}.{2}.{3}", all[ipStart + 16], all[ipStart + 17], all[ipStart + 18], all[ipStart + 19]);
                                if (!IsLocalV4(srcIp)) AddBytes(v4Bytes, srcIp, ipTotalLen);
                                if (!IsLocalV4(dstIp)) AddBytes(v4Bytes, dstIp, ipTotalLen);
                            }
                        }
                        else if (etherType == 0x86dd && capLn >= 54)
                        {
                            int ipStart = dataStart + 14;
                            byte nextHdr = all[ipStart + 6];
                            if (nextHdr == 6)
                            {
                                int ipPayloadLen = (all[ipStart + 4] << 8) | all[ipStart + 5];
                                string srcIp = FormatIpv6(all, ipStart + 8);
                                string dstIp = FormatIpv6(all, ipStart + 24);
                                if (!IsLocalV6(srcIp)) AddBytes(v6Bytes, srcIp, ipPayloadLen);
                                if (!IsLocalV6(dstIp)) AddBytes(v6Bytes, dstIp, ipPayloadLen);
                            }
                        }
                    }
                }
                pos += (int)blockLen;
            }
            // Prefer whichever family has more traffic; return top-1 by bytes.
            string bestV4 = null; long bestV4B = 0;
            foreach (var kv in v4Bytes) if (kv.Value > bestV4B) { bestV4B = kv.Value; bestV4 = kv.Key; }
            string bestV6 = null; long bestV6B = 0;
            foreach (var kv in v6Bytes) if (kv.Value > bestV6B) { bestV6B = kv.Value; bestV6 = kv.Key; }
            if (bestV4B == 0 && bestV6B == 0) return null;
            return bestV4B >= bestV6B ? bestV4 : bestV6;
        }

        static void AddBytes(Dictionary<string, long> map, string ip, int n)
        {
            long v; map.TryGetValue(ip, out v); map[ip] = v + n;
        }

        static bool IsLocalV4(string ip)
        {
            // RFC1918 + loopback + link-local. Cheap prefix check avoids parsing.
            if (ip.StartsWith("10.")) return true;
            if (ip.StartsWith("192.168.")) return true;
            if (ip.StartsWith("127.")) return true;
            if (ip.StartsWith("169.254.")) return true;
            if (ip.StartsWith("172."))
            {
                int dot = ip.IndexOf('.', 4);
                if (dot > 4)
                {
                    int oct; if (int.TryParse(ip.Substring(4, dot - 4), out oct))
                        if (oct >= 16 && oct <= 31) return true;
                }
            }
            return false;
        }

        static bool IsLocalV6(string ip)
        {
            // loopback + link-local (fe80::) + unique-local (fc00::/fd00::)
            if (ip == "::1") return true;
            if (ip.StartsWith("fe80:") || ip.StartsWith("fe80::")) return true;
            if (ip.StartsWith("fc") || ip.StartsWith("fd")) return true;
            return false;
        }

        // Parse pcapng file. Returns TCP segments filtered by serverIp (either src or dst must equal it).
        // If serverIp is null/empty, auto-detects dominant remote endpoint via AutoDetectServerIp.
        public static List<TcpSegment> ReadTcp(string path, string serverIp, out string diag)
        {
            if (string.IsNullOrEmpty(serverIp))
            {
                string detected = AutoDetectServerIp(path);
                if (string.IsNullOrEmpty(detected))
                {
                    diag = "auto-detect failed: no public remote endpoint found in pcap";
                    return new List<TcpSegment>();
                }
                serverIp = detected;
            }
            var cursor = new Cursor(serverIp);
            var segs = cursor.ReadNew(path);
            diag = cursor.Diag;
            return Reassemble(segs);
        }

        // Reads a pcapng that may still be growing: each ReadNew returns the packets
        // written since the previous call, exactly as captured (not reassembled).
        internal class Cursor
        {
            public readonly string ServerIp;
            public string Diag = "";
            public int Packets { get { return nEpb; } }

            long offset;
            double tsResol = 1e-9; // pcapng default is often 1e-6 (usec) or 1e-9 (nsec); we detect from IDB
            byte lastIfTsResol = 6; // default 10^-6
            int nEpb, nTcp, nIpv4, nIpv6;

            public Cursor(string serverIp) { ServerIp = serverIp; }

            public List<TcpSegment> ReadNew(string path)
            {
            var segs = new List<TcpSegment>();
            byte[] all;
            try
            {
                // Use FileShare.ReadWrite so we can read while dumpcap is still writing.
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long size = fs.Length - offset;
                    if (size <= 0) return segs;
                    all = new byte[size];
                    fs.Seek(offset, SeekOrigin.Begin);
                    int got = 0, n;
                    while (got < all.Length && (n = fs.Read(all, got, all.Length - got)) > 0) got += n;
                    if (got < all.Length) Array.Resize(ref all, got);
                }
            }
            catch (Exception ex) { Diag = "read error: " + ex.Message; return segs; }

            int pos = 0;
            // Server IP normalization: IPv6 comparisons must be case- and format-insensitive
            // (e.g. "2a02:6EA0:D01C::3" vs "2a02:6ea0:d01c::3"). Normalize once up-front and
            // compare on the canonical form.
            string serverIpNorm = NormalizeIp(ServerIp);
            bool serverIsV6 = serverIpNorm != null && serverIpNorm.IndexOf(':') >= 0;

            while (pos + 12 <= all.Length)
            {
                if (pos + 8 > all.Length) break;
                uint blockType = BitConverter.ToUInt32(all, pos);
                uint blockLen  = BitConverter.ToUInt32(all, pos + 4);
                if (blockLen < 12 || pos + (int)blockLen > all.Length) break;

                if (blockType == 0x00000001u) // Interface Description Block
                {
                    // scan options for if_tsresol (code 9)
                    // body: linktype(2) + reserved(2) + snaplen(4) + options
                    int bodyStart = pos + 8;
                    int optsStart = bodyStart + 8;
                    int optsEnd = pos + (int)blockLen - 4;
                    int op = optsStart;
                    while (op + 4 <= optsEnd)
                    {
                        ushort code = BitConverter.ToUInt16(all, op);
                        ushort optLen = BitConverter.ToUInt16(all, op + 2);
                        int valStart = op + 4;
                        if (code == 0) break;
                        if (code == 9 && optLen >= 1)
                        {
                            lastIfTsResol = all[valStart];
                        }
                        int pad = (4 - (optLen % 4)) % 4;
                        op = valStart + optLen + pad;
                    }
                    if ((lastIfTsResol & 0x80) == 0)
                    {
                        // power of 10
                        double exp = lastIfTsResol == 0 ? 0 : lastIfTsResol;
                        tsResol = Math.Pow(10, -exp);
                    }
                    else
                    {
                        int e = lastIfTsResol & 0x7F;
                        tsResol = Math.Pow(2, -e);
                    }
                }
                else if (blockType == 0x00000006u) // Enhanced Packet Block
                {
                    nEpb++;
                    // interface_id(4) + ts_hi(4) + ts_lo(4) + capLen(4) + origLen(4) then packet_data
                    uint tsHi  = BitConverter.ToUInt32(all, pos + 12);
                    uint tsLo  = BitConverter.ToUInt32(all, pos + 16);
                    uint capLn = BitConverter.ToUInt32(all, pos + 20);
                    int dataStart = pos + 28;
                    if (capLn >= 14 && dataStart + capLn <= pos + blockLen)
                    {
                        // Ethernet: dst(6) + src(6) + etherType(2)
                        ushort etherType = (ushort)((all[dataStart + 12] << 8) | all[dataStart + 13]);
                        if (!serverIsV6 && etherType == 0x0800 && capLn >= 34) // IPv4
                        {
                            nIpv4++;
                            int ipStart = dataStart + 14;
                            byte ihl = (byte)(all[ipStart] & 0x0F);
                            int ipHdrLen = ihl * 4;
                            int ipTotalLen = (all[ipStart + 2] << 8) | all[ipStart + 3];
                            byte proto = all[ipStart + 9];
                            string srcIp = string.Format("{0}.{1}.{2}.{3}", all[ipStart + 12], all[ipStart + 13], all[ipStart + 14], all[ipStart + 15]);
                            string dstIp = string.Format("{0}.{1}.{2}.{3}", all[ipStart + 16], all[ipStart + 17], all[ipStart + 18], all[ipStart + 19]);

                            if (proto == 6 && ihl >= 5)
                            {
                                int tcpStart = ipStart + ipHdrLen;
                                if (tcpStart + 20 <= dataStart + capLn)
                                {
                                    byte tcpOff = (byte)((all[tcpStart + 12] >> 4) & 0x0F);
                                    int tcpHdrLen = tcpOff * 4;
                                    int payloadLen = ipTotalLen - ipHdrLen - tcpHdrLen;
                                    uint seq = (uint)((all[tcpStart + 4] << 24) | (all[tcpStart + 5] << 16) | (all[tcpStart + 6] << 8) | all[tcpStart + 7]);
                                    byte flags = all[tcpStart + 13];
                                    bool srcIsServer = srcIp == serverIpNorm;
                                    bool dstIsServer = dstIp == serverIpNorm;
                                    if (srcIsServer || dstIsServer)
                                    {
                                        // Emit if the segment carries payload OR it is a SYN — SYN packets have no
                                        // payload but Fase 0.5 needs them to answer "does this pcap contain the
                                        // handshake?" (Plano armadilha 1: streams that start mid-message.)
                                        bool hasSyn = (flags & 0x02) != 0;
                                        if (payloadLen > 0)
                                        {
                                            int payloadStart = tcpStart + tcpHdrLen;
                                            if (payloadStart + payloadLen <= dataStart + capLn)
                                            {
                                                nTcp++;
                                                byte[] payload = new byte[payloadLen];
                                                Array.Copy(all, payloadStart, payload, 0, payloadLen);
                                                ulong ts = ((ulong)tsHi << 32) | tsLo;
                                                double timeSec = ts * tsResol;
                                                segs.Add(new TcpSegment
                                                {
                                                    Time = timeSec,
                                                    ClientToServer = !srcIsServer,
                                                    Payload = payload,
                                                    Seq = seq,
                                                    Flags = flags,
                                                    Conn = ConnKey(all, tcpStart, srcIsServer)
                                                });
                                            }
                                        }
                                        else if (hasSyn)
                                        {
                                            ulong ts = ((ulong)tsHi << 32) | tsLo;
                                            double timeSec = ts * tsResol;
                                            segs.Add(new TcpSegment
                                            {
                                                Time = timeSec,
                                                ClientToServer = !srcIsServer,
                                                Payload = new byte[0],
                                                Seq = seq,
                                                Flags = flags,
                                                Conn = ConnKey(all, tcpStart, srcIsServer)
                                            });
                                        }
                                    }
                                }
                            }
                        }
                        else if (serverIsV6 && etherType == 0x86dd && capLn >= 54) // IPv6
                        {
                            nIpv6++;
                            int ipStart = dataStart + 14;
                            // IPv6 fixed header: 40 bytes. next-header @+6, payload-len @+4 (u16 BE),
                            // src @+8 (16B), dst @+24 (16B). Extension headers not handled — game
                            // TCP stream has none in practice.
                            byte nextHdr = all[ipStart + 6];
                            int ipPayloadLen = (all[ipStart + 4] << 8) | all[ipStart + 5];
                            string srcIp = FormatIpv6(all, ipStart + 8);
                            string dstIp = FormatIpv6(all, ipStart + 24);
                            if (nextHdr == 6 && ipStart + 40 + 20 <= dataStart + capLn)
                            {
                                int tcpStart = ipStart + 40;
                                byte tcpOff = (byte)((all[tcpStart + 12] >> 4) & 0x0F);
                                int tcpHdrLen = tcpOff * 4;
                                int payloadLen = ipPayloadLen - tcpHdrLen;
                                uint seq = (uint)((all[tcpStart + 4] << 24) | (all[tcpStart + 5] << 16) | (all[tcpStart + 6] << 8) | all[tcpStart + 7]);
                                byte flags = all[tcpStart + 13];
                                bool srcIsServer = srcIp == serverIpNorm;
                                bool dstIsServer = dstIp == serverIpNorm;
                                if (srcIsServer || dstIsServer)
                                {
                                    bool hasSyn = (flags & 0x02) != 0;
                                    if (payloadLen > 0)
                                    {
                                        int payloadStart = tcpStart + tcpHdrLen;
                                        if (payloadStart + payloadLen <= dataStart + capLn)
                                        {
                                            nTcp++;
                                            byte[] payload = new byte[payloadLen];
                                            Array.Copy(all, payloadStart, payload, 0, payloadLen);
                                            ulong ts = ((ulong)tsHi << 32) | tsLo;
                                            double timeSec = ts * tsResol;
                                            segs.Add(new TcpSegment
                                            {
                                                Time = timeSec,
                                                ClientToServer = !srcIsServer,
                                                Payload = payload,
                                                Seq = seq,
                                                Flags = flags,
                                                Conn = ConnKey(all, tcpStart, srcIsServer)
                                            });
                                        }
                                    }
                                    else if (hasSyn)
                                    {
                                        ulong ts = ((ulong)tsHi << 32) | tsLo;
                                        double timeSec = ts * tsResol;
                                        segs.Add(new TcpSegment
                                        {
                                            Time = timeSec,
                                            ClientToServer = !srcIsServer,
                                            Payload = new byte[0],
                                            Seq = seq,
                                            Flags = flags,
                                            Conn = ConnKey(all, tcpStart, srcIsServer)
                                        });
                                    }
                                }
                            }
                        }
                    }
                }
                pos += (int)blockLen;
            }
            offset += pos;   // an incomplete last block is read again next time
            Diag = string.Format("serverIp={0}, EPB={1}, IPv4={2}, IPv6={3}, TCP-with-payload-matching-server={4}, tsResol=1e-{5}", ServerIp, nEpb, nIpv4, nIpv6, nTcp, Math.Log10(1.0 / tsResol));
            return segs;
            }
        }

        // (server port << 16 | client port): same value for both directions of a connection.
        static int ConnKey(byte[] all, int tcpStart, bool srcIsServer)
        {
            int src = (all[tcpStart] << 8) | all[tcpStart + 1];
            int dst = (all[tcpStart + 2] << 8) | all[tcpStart + 3];
            return srcIsServer ? (src << 16) | dst : (dst << 16) | src;
        }

        internal class Flow
        {
            public int Conn;
            public long LastRel;
            public uint LastSeq;
            public long Next;      // position right after the last byte received
            public List<KeyValuePair<long, TcpSegment>> Segs = new List<KeyValuePair<long, TcpSegment>>();
        }

        internal static long FlowKey(TcpSegment s)
        {
            return ((long)(uint)s.Conn << 1) | (s.ClientToServer ? 1L : 0L);
        }

        // Puts each connection+direction in TCP sequence order, dropping retransmitted
        // bytes and flagging holes. The game stream is length-prefixed: one swapped or
        // duplicated packet left in arrival order misaligns TlvSplit for the rest of
        // the capture (damage stops counting while the meter still looks alive).
        // openFlows (optional) receives the current state of every connection+direction.
        internal static List<TcpSegment> Reassemble(List<TcpSegment> segs, Dictionary<long, Flow> openFlows = null)
        {
            var current = openFlows ?? new Dictionary<long, Flow>();
            var flows = new List<Flow>();
            foreach (var s in segs)
            {
                long key = FlowKey(s);
                bool syn = (s.Flags & 0x02) != 0;
                Flow f;
                if (!current.TryGetValue(key, out f) || (syn && s.Seq != f.Segs[0].Value.Seq))
                {
                    f = new Flow { Conn = flows.Count + 1, LastSeq = s.Seq };
                    current[key] = f;
                    flows.Add(f);
                }
                // Signed difference handles the u32 sequence wrap.
                f.LastRel += unchecked((int)(s.Seq - f.LastSeq));
                f.LastSeq = s.Seq;
                // SYN occupies one sequence number, so its data starts at seq+1.
                f.Segs.Add(new KeyValuePair<long, TcpSegment>(f.LastRel + (syn ? 1 : 0), s));
            }

            var result = new List<TcpSegment>(segs.Count);
            foreach (var f in flows)
            {
                bool first = true;
                long next = 0;
                double time = 0;
                foreach (var kv in f.Segs.OrderBy(x => x.Key))   // OrderBy is stable
                {
                    var s = kv.Value;
                    long rel = kv.Key;
                    if (first) { next = rel; time = s.Time; first = false; }
                    int skip = 0;
                    if (rel < next)
                    {
                        if (s.Payload.Length > 0 && rel + s.Payload.Length <= next) continue;   // pure duplicate
                        skip = s.Payload.Length > 0 ? (int)(next - rel) : 0;
                    }
                    if (skip > 0)
                    {
                        var rest = new byte[s.Payload.Length - skip];
                        Array.Copy(s.Payload, skip, rest, 0, rest.Length);
                        s.Payload = rest;
                    }
                    s.Gap = rel > next;
                    s.Conn = f.Conn;
                    s.Rel = rel + skip;
                    // Bytes are only usable once everything before them arrived.
                    if (s.Time < time) s.Time = time;
                    time = s.Time;
                    if (s.Payload.Length > 0) next = rel + skip + s.Payload.Length;
                    result.Add(s);
                }
                f.Next = next;
                f.Segs = null;
            }
            return result.OrderBy(s => s.Time).ToList();   // stable: keeps per-flow order on ties
        }

        // Format 16-byte IPv6 address in canonical compressed form (RFC 5952):
        // lowercase hex, longest zero-run collapsed to "::", leading zeros stripped.
        // Matches System.Net.IPAddress.ToString() output so ServerDiscovery values
        // (produced via IPAddress) round-trip through packet-header parsing.
        internal static string FormatIpv6(byte[] buf, int off)
        {
            ushort[] g = new ushort[8];
            for (int i = 0; i < 8; i++) g[i] = (ushort)((buf[off + i * 2] << 8) | buf[off + i * 2 + 1]);
            // Find longest run of zeros (min length 2 for :: shorthand).
            int bestStart = -1, bestLen = 0, curStart = -1, curLen = 0;
            for (int i = 0; i < 8; i++)
            {
                if (g[i] == 0) { if (curStart < 0) curStart = i; curLen++; }
                else
                {
                    if (curLen > bestLen && curLen >= 2) { bestStart = curStart; bestLen = curLen; }
                    curStart = -1; curLen = 0;
                }
            }
            if (curLen > bestLen && curLen >= 2) { bestStart = curStart; bestLen = curLen; }

            var sb = new StringBuilder(40);
            for (int i = 0; i < 8; )
            {
                if (i == bestStart) { sb.Append(i == 0 ? "::" : ":"); i += bestLen; if (i >= 8) break; continue; }
                if (i > 0) sb.Append(':');
                sb.Append(g[i].ToString("x"));
                i++;
            }
            return sb.ToString();
        }

        // Normalize a user-supplied IP string (dotted-quad or IPv6) into the same
        // canonical form the packet-header parser emits. Returns the input verbatim
        // when it can't be parsed (defensive — a bad server IP just filters nothing).
        internal static string NormalizeIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return ip;
            System.Net.IPAddress addr;
            if (System.Net.IPAddress.TryParse(ip, out addr)) return addr.ToString();
            return ip;
        }
    }

    // Writes the reassembled s2c/c2s byte streams to disk so the parser can be exercised
    // offline via --replay, with the game closed. Concatenates per-direction payloads in
    // the same observed order that GameFramer.ParseDirection consumes them — same input,
    // deterministic output. Fase 3 will replace this with a proper reassembly stage.
    static class RawDump
    {
        public static string Dump(string dumpsDir, string pcapPath, IEnumerable<TcpSegment> segs)
        {
            Directory.CreateDirectory(dumpsDir);
            string baseName = Path.GetFileNameWithoutExtension(pcapPath);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmm");
            string label = stamp + "_" + baseName;
            string s2cPath  = Path.Combine(dumpsDir, label + ".s2c.bin");
            string c2sPath  = Path.Combine(dumpsDir, label + ".c2s.bin");
            string notesPath = Path.Combine(dumpsDir, label + ".notes.txt");

            using (var fs = File.Create(s2cPath))
                foreach (var seg in segs)
                    if (!seg.ClientToServer) fs.Write(seg.Payload, 0, seg.Payload.Length);
            using (var fc = File.Create(c2sPath))
                foreach (var seg in segs)
                    if (seg.ClientToServer) fc.Write(seg.Payload, 0, seg.Payload.Length);
            if (!File.Exists(notesPath)) File.WriteAllText(notesPath, "");
            return label;
        }
    }
}
