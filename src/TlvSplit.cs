// ==================== Framing (real): varint-TLV splitter ====================
//
// Warspear's real framing, confirmed in Fase 2:
//
//   [tag: LEB128 varint] [len: LEB128 varint] [body: len bytes]
//
// - tag is the opcode (no separate opcode byte; the tag IS the opcode)
// - len is the body size (does NOT include the tag/len header)
// - both tag and len are variable-length LEB128 ints (7 bits + continuation)
//
// Containers: some tags (492 = `ec 03` bytes, others TBD) carry a sub-TLV stream in
// their body. This flat splitter does NOT recurse — recursion is a Fase 5 concern
// once specific containers are named. Consumers can call TlvSplit.Parse on Body if
// they know a given tag is a container.
//
// Fase 2 acceptance: TlvSplit walks every .s2c.bin in the archive to EOF with zero
// orphan bytes. Ran by --tlv-scan.

using System;
using System.Collections.Generic;

namespace WSEngine
{
    class TlvMessage
    {
        public int Index;                // 0-based position in parse output (post-sort by time)
        public double Time;              // segment timestamp of the first byte of the tag
        public bool ClientToServer;      // direction
        public int Tag;                  // decoded LEB128 tag
        public int Length;               // decoded LEB128 length (body size in bytes)
        public byte[] Body;              // len bytes of body, exact copy
        public int TagLen;               // number of bytes consumed by the tag varint (1..5)
        public int LenLen;               // number of bytes consumed by the len varint (1..5)
        public int StreamPos;            // byte offset in the reassembled per-direction stream
        public long Key;                 // identity inside one capture (connection + TCP position);
                                         // unlike StreamPos it never changes as the capture grows
        public bool ChatLogged = false;  // already written to the raw chat log

        Container492 _inner;

        // Content of a tag=492 container, decompressed once and kept: a dozen decoders
        // read it on every live poll. null = body could not be decompressed.
        public Container492 Open492()
        {
            if (_inner == null) _inner = Container492.Read(this);
            return _inner.Messages == null ? null : _inner;
        }
    }

    // tag=492 body: [varint N][N bytes LZ4][u32 uncompressed size], holding nested TLV.
    class Container492
    {
        // Nested tags some decoder reads. Movement and the like are the bulk of a container
        // and would only cost memory. A NEW DECODER OF NESTED MESSAGES MUST ADD ITS TAG HERE.
        static readonly HashSet<int> UsedTags = new HashSet<int> { 9, 10, 13, 25, 26, 48, 49, 65, 92, 98, 99, 206, 207, 427, 429, 554 };

        public List<TlvMessage> Messages;   // only UsedTags; null when decompression failed
        public bool Exact;                  // no bytes left over after the size trailer
        public int UncompressedLength;
        public bool WalkClean;              // nested TLV walked to the last byte

        internal static Container492 Read(TlvMessage m)
        {
            var c = new Container492();
            byte[] body = m.Body;
            if (body == null || body.Length < 5) return c;
            try
            {
                int used;
                int n = TlvSplit.ReadVarint(body, 0, out used);
                if (used == 0 || n < 0 || (long)used + n + 4 > body.Length) return c;
                uint expected = BitConverter.ToUInt32(body, used + n);
                if (expected > 10 * 1024 * 1024) return c;
                byte[] dec = Lz4.DecompressBlock(body, used, n, (int)expected);
                c.Exact = used + n + 4 == body.Length;
                c.UncompressedLength = dec.Length;
                c.Messages = TlvSplit.ParseNested(dec, m.Time, UsedTags, out c.WalkClean);
            }
            catch { c.Messages = null; }
            return c;
        }
    }

    static class TlvSplit
    {
        // Result of a Parse call.
        public class Result
        {
            public List<TlvMessage> Messages = new List<TlvMessage>();
            public int S2cBytesTotal;
            public int S2cBytesWalked;
            public int S2cOrphanBytes;
            public int C2sBytesTotal;
            public int C2sBytesWalked;
            public int C2sOrphanBytes;
            public string StopReasonS2c = "eof clean";
            public string StopReasonC2s = "eof clean";
        }

        // Contiguous bytes of one connection+direction. Keeps the unread tail so a live
        // capture can continue from where it stopped (see LiveStream).
        internal class Run
        {
            public int Conn;
            public bool C2s;
            public bool AfterGap;
            public byte[] Buf = new byte[0];
            public List<TcpSegment> Segs = new List<TcpSegment>();
            public List<int> Starts = new List<int>();   // offset of each Segs[i] in Buf
            public int StreamBase;                       // StreamPos of Buf[0]
            public int Pos;                              // next unread byte
            public int Good;                             // messages read since the last alignment
            public bool Lost;                            // no aligned position left
            // Alignment proven: more bytes can only add messages after Pos.
            public bool CanContinue { get { return !Lost && Good >= AlignedMessages; } }
        }

        public static Result Parse(List<TcpSegment> segs) { return Parse(segs, null); }

        // openRuns (optional) receives the last run of every connection.
        internal static Result Parse(List<TcpSegment> segs, Dictionary<long, Run> openRuns)
        {
            var r = new Result();
            ParseDirection(segs, false, r, openRuns);
            ParseDirection(segs, true,  r, openRuns);
            SortByTime(r.Messages);
            return r;
        }

        // Ties (several messages in one packet) keep wire order.
        internal static void SortByTime(List<TlvMessage> list)
        {
            list.Sort((a, b) =>
            {
                int c = a.Time.CompareTo(b.Time);
                if (c == 0) c = a.ClientToServer.CompareTo(b.ClientToServer);
                if (c == 0) c = a.Key.CompareTo(b.Key);
                return c != 0 ? c : a.StreamPos.CompareTo(b.StreamPos);
            });
            for (int i = 0; i < list.Count; i++) list[i].Index = i;
        }

        internal static long RunKey(int conn, bool c2s) { return ((long)conn << 1) | (c2s ? 1L : 0L); }

        // Nested TLV of a container: one buffer, read from byte 0 up to the first error.
        // A tag 428 (efeitos) é muito frequente; só guardamos as potes de castelo (GameData.CastlePotion).
        static bool IsCastlePotion(byte[] b, int at, int len)
        {
            if (len != 18) return false;
            int effect = BitConverter.ToUInt16(b, at + 2);
            return effect >= 314 && effect <= 316;
        }

        internal static List<TlvMessage> ParseNested(byte[] buf, double time, HashSet<int> tags, out bool clean)
        {
            var list = new List<TlvMessage>();
            int pos = 0;
            while (pos < buf.Length)
            {
                int tagLen, lenLen;
                int tag = ReadVarint(buf, pos, out tagLen);
                if (tagLen == 0) break;
                int len = ReadVarint(buf, pos + tagLen, out lenLen);
                if (lenLen == 0 || len < 0 || len > 65535) break;
                int bodyStart = pos + tagLen + lenLen;
                if (bodyStart + len > buf.Length) break;
                int start = pos;
                pos = bodyStart + len;
                if (tag == 428 ? !IsCastlePotion(buf, bodyStart, len) : !tags.Contains(tag)) continue;
                var body = new byte[len];
                Buffer.BlockCopy(buf, bodyStart, body, 0, len);
                list.Add(new TlvMessage
                {
                    Index = list.Count, Time = time, Tag = tag, Length = len, Body = body,
                    TagLen = tagLen, LenLen = lenLen, StreamPos = start
                });
            }
            clean = pos == buf.Length;
            return list;
        }

        static void ParseDirection(List<TcpSegment> segs, bool c2s, Result r, Dictionary<long, Run> openRuns)
        {
            // PcapngReader already delivers each connection in TCP sequence order. Parse
            // every contiguous run (one connection, no missing bytes) on its own, so bytes
            // of two connections are never glued together.
            var runs = new List<Run>();
            var open = new Dictionary<int, Run>();
            foreach (var s in segs)
            {
                if (s.ClientToServer != c2s || s.Payload == null) continue;
                Run run;
                if (!open.TryGetValue(s.Conn, out run) || s.Gap)
                {
                    run = new Run { Conn = s.Conn, C2s = c2s, AfterGap = s.Gap };
                    open[s.Conn] = run;
                    runs.Add(run);
                }
                run.Segs.Add(s);
            }

            int streamBase = 0, walked = 0;
            string stopReason = "eof clean";
            foreach (var run in runs)
            {
                run.StreamBase = streamBase;
                ParseRun(run, r, ref walked, ref stopReason);
                streamBase += run.Buf.Length;
            }
            if (openRuns != null) foreach (var kv in open) openRuns[RunKey(kv.Key, c2s)] = kv.Value;

            if (c2s)
            {
                r.C2sBytesTotal = streamBase;
                r.C2sBytesWalked = walked;
                r.C2sOrphanBytes = streamBase - walked;
                r.StopReasonC2s = stopReason;
            }
            else
            {
                r.S2cBytesTotal = streamBase;
                r.S2cBytesWalked = walked;
                r.S2cOrphanBytes = streamBase - walked;
                r.StopReasonS2c = stopReason;
            }
        }

        static void ParseRun(Run run, Result r, ref int walked, ref string stopReason)
        {
            run.Segs.RemoveAll(s => s.Payload.Length == 0);
            int total = 0;
            foreach (var s in run.Segs) total += s.Payload.Length;
            run.Buf = new byte[total];
            int off = 0;
            foreach (var s in run.Segs)
            {
                run.Starts.Add(off);
                Buffer.BlockCopy(s.Payload, 0, run.Buf, off, s.Payload.Length);
                off += s.Payload.Length;
            }

            // The first byte may be in the middle of a message (capture started mid-stream
            // or bytes were lost). If nothing looks aligned, a fresh stream is still read
            // from byte 0; after a hole the run is dropped instead of producing garbage.
            int pos = FindAligned(run.Buf, run.Starts, 0);
            if (pos < 0 && run.AfterGap) { run.Pos = total; run.Lost = true; return; }
            run.Pos = Math.Max(pos, 0);

            while (true)
            {
                int first = r.Messages.Count;
                string error = Walk(run, r.Messages);
                for (int i = first; i < r.Messages.Count; i++)
                    walked += r.Messages[i].TagLen + r.Messages[i].LenLen + r.Messages[i].Length;
                if (error == null) return;
                stopReason = error;
                if (error.StartsWith("eof")) return;
                run.Good = 0;
                pos = FindAligned(run.Buf, run.Starts, run.Pos + 1);
                if (pos < 0) { run.Lost = true; return; }
                run.Pos = pos;
            }
        }

        // Reads messages from run.Pos on. null = all bytes read; "eof..." = the last
        // message is still incomplete; anything else = no valid message at run.Pos.
        static string Walk(Run run, List<TlvMessage> output)
        {
            byte[] buf = run.Buf;
            int seg = 0;
            while (run.Pos < buf.Length)
            {
                int pos = run.Pos, tagLen, lenLen;
                int tag = ReadVarint(buf, pos, out tagLen);
                if (tagLen == 0) return "bad tag @0x" + pos.ToString("x");
                int msgLen = ReadVarint(buf, pos + tagLen, out lenLen);
                if (lenLen == 0) return "bad len @0x" + (pos + tagLen).ToString("x");
                if (msgLen < 0 || msgLen > 65535) return "len out of range (" + msgLen + ")";
                int bodyStart = pos + tagLen + lenLen;
                if (bodyStart + msgLen > buf.Length) return "eof (partial " + (buf.Length - pos) + " B)";

                while (seg + 1 < run.Starts.Count && run.Starts[seg + 1] <= pos) seg++;
                var body = new byte[msgLen];
                if (msgLen > 0) Buffer.BlockCopy(buf, bodyStart, body, 0, msgLen);
                long rel = run.Segs[seg].Rel + (pos - run.Starts[seg]);
                output.Add(new TlvMessage
                {
                    Time = run.Segs[seg].Time,
                    ClientToServer = run.C2s,
                    Tag = tag,
                    Length = msgLen,
                    Body = body,
                    TagLen = tagLen,
                    LenLen = lenLen,
                    StreamPos = run.StreamBase + pos,
                    Key = ((long)run.Conn << 40) ^ rel
                });
                run.Pos = bodyStart + msgLen;
                run.Good++;
            }
            return null;
        }

        // Appends the next in-order segment and reads what became complete. false = the
        // bytes stopped making sense here; the caller must parse everything again.
        internal static bool Continue(Run run, TcpSegment s, List<TlvMessage> output)
        {
            // Keep only the unread tail (and the segment it starts in, for its timestamp).
            int done = 0;
            while (done < run.Starts.Count && run.Starts[done] + run.Segs[done].Payload.Length <= run.Pos) done++;
            run.Segs.RemoveRange(0, done);
            run.Starts.RemoveRange(0, done);
            int cut = run.Starts.Count > 0 ? run.Starts[0] : run.Buf.Length;
            int tail = run.Buf.Length - cut;
            var buf = new byte[tail + s.Payload.Length];
            Buffer.BlockCopy(run.Buf, cut, buf, 0, tail);
            Buffer.BlockCopy(s.Payload, 0, buf, tail, s.Payload.Length);
            for (int i = 0; i < run.Starts.Count; i++) run.Starts[i] -= cut;
            run.Segs.Add(s);
            run.Starts.Add(tail);
            run.Buf = buf;
            run.StreamBase += cut;
            run.Pos -= cut;
            string error = Walk(run, output);
            if (error == null || error.StartsWith("eof")) return true;
            // An incomplete varint at the very end looks like a bad header.
            return buf.Length - run.Pos < 10 && error.StartsWith("bad");
        }

        const int MaxPlausibleTag = 1023;   // highest tag seen on the wire is ~600
        const int AlignedMessages = 8;

        // First TCP segment boundary >= from where a message plausibly starts: the walk
        // from there yields AlignedMessages valid headers, or ends exactly at the end.
        // Returns -1 when there is none.
        static int FindAligned(byte[] buf, List<int> starts, int from)
        {
            foreach (int start in starts)
            {
                if (start < from) continue;
                int pos = start, n = 0;
                while (n < AlignedMessages && pos < buf.Length)
                {
                    int tagLen, lenLen;
                    int tag = ReadVarint(buf, pos, out tagLen);
                    if (tagLen == 0 || tag < 1 || tag > MaxPlausibleTag) break;
                    int len = ReadVarint(buf, pos + tagLen, out lenLen);
                    if (lenLen == 0 || len < 0 || len > 65535) break;
                    if (pos + tagLen + lenLen + len > buf.Length) break;
                    pos += tagLen + lenLen + len;
                    n++;
                }
                if (n == AlignedMessages || (n > 0 && pos == buf.Length)) return start;
            }
            return -1;
        }

        // LEB128 varint decoder. Returns the decoded int and sets `consumed` to the number
        // of bytes read (0 if malformed / would overflow 32-bit).
        public static int ReadVarint(byte[] data, int pos, out int consumed)
        {
            int result = 0, shift = 0;
            for (int i = 0; i < 5; i++)
            {
                if (pos + i >= data.Length) { consumed = 0; return -1; }
                byte b = data[pos + i];
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) { consumed = i + 1; return result; }
                shift += 7;
                if (shift > 28) break;
            }
            consumed = 0; return -1;
        }
    }
}
