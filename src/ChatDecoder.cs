// ==================== Chat decoder (tag=65) ====================
//
// Decodes Warspear chat messages from TLV streams.
// tag=65 body layout (confirmed via --chat-rawlog hex analysis 2026-11-11):
//   [b0][b1][b2]      3-byte header (b0=channel byte)
//   [sender_id:u32 LE]
//   [name_len:u8][name:ASCII]
//   ── overhead (overheadStart = 8+nlen) ──
//   [overhead+0] marker1
//   [overhead+1] marker2
//   [overhead+2..4] B2 B3 B4 (zero or low bytes)
//   [overhead+5] flags  (may equal 0x06 — do NOT use as string marker)
//   [overhead+6] TLV tag: 0x06=string | 0x17=emoji (then emoji_id, 0x04, 0x06, charCount)
//   [overhead+6 or +9] 0x06 string TLV tag
//   [next byte]  charCount
//   [text:UTF-16 LE]  charCount×2 bytes
//
// IMPORTANT: scan starts at overhead+6, skipping the fixed 6-byte prefix.
// The old heuristic started at overhead+2 and was fooled when flags==0x06
// (Drainer, channel 0x34), producing garbage CJK output.
//
// Channel values: run --chat-dump on captures to discover, then fill dict.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace WSEngine
{
    class ChatMessage
    {
        static long _seq;
        public long Id;
        public DateTime Ts;
        public uint SenderId;
        public string Sender;
        public byte[] Header;     // 3 raw bytes
        public int Channel;       // = Header[0]
        public string ChannelName; // from dict lookup, default "?"
        public string Text;        // decoded UTF-16
        public string Lang;        // "pt", "zh", "ru", "?"
        public string Translation; // null until translated
        public string Provider;    // "google", "mymemory", "cache", null
        public string Status;      // "raw", "pending", "translated", "error"
        public string DedupKey;    // SenderId_hexhash(Text) for dedup
        public bool Realigned;     // true if safety-net shifted textStart+1
        public bool ForceRetranslate; // set by retranslate_msg: bypasses DB cache
        // Debug fields — populated only during --chat-dump, not in live mode
        public byte[] RawBody;
        public int TextStart;

        public static long NextId()
        {
            return Interlocked.Increment(ref _seq);
        }
    }

    static class ChatDecoder
    {
        // Channel byte → display name.
        // Corrected 2026-11-09 based on in-game observation:
        // 0x3c = guild (main guild channel — previously mislabeled "global")
        // 0x01 = mercado (trade channel — previously mislabeled "guild")
        public static readonly Dictionary<int, string> ChannelNames = new Dictionary<int, string>
        {
            { 0x00, "group"   },   // provisório
            { 0x01, "mercado" },   // trade channel (Dosis, Heroina zh) — confirmed 2026-11-09
            { 0x03, "pm"      },   // Welliton susurro repetido
            { 0x34, "world"   },   // Oldbuh ru + Vespera/Metevara zh — mundo
            { 0x3c, "guild"   },   // main guild channel — confirmed 2026-11-09
        };

        public static bool IsKnown(int b)
        {
            return ChannelNames.ContainsKey(b);
        }

        public static string ChannelName(int b)
        {
            string name;
            if (ChannelNames.TryGetValue(b, out name)) return name;
            return string.Format("outro (0x{0:x2})", b);
        }

        public static List<ChatMessage> Extract(IList<TlvMessage> msgs, ChatRawLogger logger = null)
        {
            var result = new List<ChatMessage>();
            if (msgs == null) return result;
            foreach (var m in msgs)
            {
                if (m == null || m.Body == null || m.ClientToServer) continue;
                if (m.Tag == 65)
                {
                    if (logger != null && !m.ChatLogged) logger.Log("tag65", m.StreamPos, m.Body, m.Time);
                    m.ChatLogged = true;   // the live poll passes the same messages again
                    var cm = TryDecode(m.Body, m.Time);
                    if (cm != null) result.Add(cm);
                }
                else if (m.Tag == 492 && m.Body.Length >= 5)
                {
                    // Walk tag=492 LZ4 container for nested tag=65
                    var box = m.Open492();
                    if (box == null) continue;
                    foreach (var sub in box.Messages)
                    {
                        if (sub == null || sub.Body == null || sub.Tag != 65) continue;
                        if (logger != null && !m.ChatLogged) logger.Log("tag492>tag65", sub.StreamPos, sub.Body, m.Time);
                        var cm = TryDecode(sub.Body, m.Time);
                        if (cm != null) result.Add(cm);
                    }
                    m.ChatLogged = true;
                }
            }
            return result;
        }

        static ChatMessage TryDecode(byte[] body, double pcapTimeSec)
        {
            if (body == null || body.Length < 9) return null;

            // bytes 0..2 = header (channel is b0)
            byte[] header = new byte[] { body[0], body[1], body[2] };
            int channel = body[0];

            // bytes 3..6 = sender_id u32 LE
            uint senderId = BitConverter.ToUInt32(body, 3);
            // Only accept player-range IDs
            if ((senderId >> 24) != 0 || senderId < 0x00010000) return null;

            // byte 7 = name_len
            byte nlen = body[7];
            if (nlen < 1 || nlen > 15) return null;
            if (8 + nlen > body.Length) return null;

            // validate ASCII name
            int alpha = 0;
            bool nameOk = true;
            for (int k = 0; k < nlen; k++)
            {
                byte b = body[8 + k];
                if (b < 0x20 || b > 0x7E) { nameOk = false; break; }
                if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z')) alpha++;
            }
            if (!nameOk || alpha < 2) return null;
            // first char must be a letter
            byte firstCh = body[8];
            if (!((firstCh >= 'A' && firstCh <= 'Z') || (firstCh >= 'a' && firstCh <= 'z'))) return null;

            string sender = Encoding.ASCII.GetString(body, 8, nlen);

            // Overhead layout (fixed 6-byte prefix + TLV fields):
            //   [overhead+0] marker1
            //   [overhead+1] marker2
            //   [overhead+2..4] B2 B3 B4 (zeros or low bytes)
            //   [overhead+5] flags
            //   [overhead+6] TLV tag: 0x06 = string, 0x17 = emoji (then emoji_id, 0x04, 0x06, charCount)
            // Starting the scan at overhead+6 skips the fixed prefix entirely, eliminating the
            // false-positive where flags==0x06 caused the heuristic to stop too early.
            int overheadStart = 8 + nlen;
            if (overheadStart + 8 > body.Length) return null;
            int pos = overheadStart + 6;   // deterministic: skip the 6-byte fixed prefix
            int searchEnd = overheadStart + 15;

            // Optional emoji TLV before string TLV: 0x17 <emoji_id> <0x04>
            string emojiPrefix = "";
            string emojiSuffix = "";
            if (pos + 2 < body.Length && body[pos] == 0x17)
            {
                emojiPrefix = "[emoji] ";
                pos += 3;  // skip 0x17 + emoji_id + 0x04
            }

            // Find the string TLV tag 0x06
            bool found06 = false;
            while (pos + 1 < body.Length && pos < searchEnd)
            {
                byte cnt = body[pos + 1];
                if (body[pos] == 0x06 && cnt > 0 && pos + 2 + cnt * 2 <= body.Length)
                {
                    found06 = true;
                    break;
                }
                pos++;
            }
            if (!found06) return null;
            pos++;   // skip 0x06
            if (pos >= body.Length) return null;
            int textCharCount = body[pos] & 0xFF;
            if (textCharCount == 0) return null;
            int textStart = pos + 1;
            if (textStart + textCharCount * 2 > body.Length)
                textCharCount = (body.Length - textStart) / 2;
            if (textCharCount == 0) return null;

            string text;
            try
            {
                text = Encoding.Unicode.GetString(body, textStart, textCharCount * 2);
            }
            catch { return null; }

            // Optional emoji TLV after text: 0x17 <emoji_id>
            int afterText = textStart + textCharCount * 2;
            if (afterText + 1 < body.Length && body[afterText] == 0x17)
                emojiSuffix = " [emoji]";

            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(text.Trim())) return null;

            // Safety net: if decoded text looks like garbage CJK, test textStart±1.
            // A correct UTF-16 LE decode of Latin text has even bytes mostly 0x00,
            // so CJK in result means the byte boundary is off by 1.
            bool realigned = false;
            if (DetectLang(text) == "zh" && string.IsNullOrEmpty(emojiPrefix))
            {
                string candidate = TryRealign(body, textStart, textCharCount);
                if (candidate != null && DetectLang(candidate) != "zh")
                {
                    text = candidate;
                    textStart++;  // record adjusted offset
                    realigned = true;
                }
            }

            text = emojiPrefix + text.TrimEnd('\0') + emojiSuffix;
            if (string.IsNullOrEmpty(text.Trim())) return null;

            string chName = ChannelName(channel);
            string lang = DetectLang(text);
            string dedupKey = senderId.ToString("x") + "_" + ComputeKey(text);

            return new ChatMessage
            {
                Ts        = Epoch.Plus(pcapTimeSec),
                SenderId  = senderId,
                Sender    = sender,
                Header    = header,
                Channel   = channel,
                ChannelName = chName,
                Text      = text,
                Lang      = lang,
                Status    = "raw",
                DedupKey  = dedupKey,
                RawBody   = body,
                TextStart = textStart,
                Realigned = realigned,
            };
        }

        static string TryRealign(byte[] body, int textStart, int textCharCount)
        {
            // Try textStart+1; if that gives more printable Latin than the original, use it.
            int altStart = textStart + 1;
            int altCount = (body.Length - altStart) / 2;
            if (altCount <= 0) return null;
            if (altCount > textCharCount) altCount = textCharCount;
            try
            {
                string alt = Encoding.Unicode.GetString(body, altStart, altCount * 2);
                if (PrintableLatinScore(alt) > 0) return alt;
            }
            catch { }
            return null;
        }

        static int PrintableLatinScore(string s)
        {
            int score = 0;
            foreach (char c in s)
                if ((c >= 0x20 && c <= 0x7E) || (c >= 0xC0 && c <= 0x024F)) score++;
            return score;
        }

        public static string DetectLang(string s)
        {
            int cjk = 0, cyr = 0, letters = 0;
            foreach (char c in s)
            {
                if (c >= '一' && c <= '鿿') cjk++;
                else if (c >= 'Ѐ' && c <= 'ӿ') cyr++;
                if (char.IsLetter(c)) letters++;
            }
            if (cjk > 0) return "zh";
            if (letters > 0 && cyr * 2 >= letters) return "ru";
            return "pt";
        }

        static string ComputeKey(string text)
        {
            unchecked
            {
                int hash = 17;
                foreach (char c in text)
                    hash = hash * 31 + (int)c;
                return ((uint)hash).ToString("x8");
            }
        }

        static bool ReadVarint(byte[] b, ref int pos, out int val)
        {
            val = 0;
            int shift = 0;
            while (pos < b.Length)
            {
                byte by = b[pos++];
                val |= (by & 0x7F) << shift;
                shift += 7;
                if ((by & 0x80) == 0) return true;
                if (shift >= 35) return false;
            }
            return false;
        }

    }

    // Appends one JSONL line per tag=65 body (raw, before decode/dedup/filter).
    class ChatRawLogger : IDisposable
    {
        readonly StreamWriter _w;
        readonly object _lock = new object();
        public int Count;

        public ChatRawLogger(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            _w = new StreamWriter(path, true, Encoding.UTF8);
            _w.AutoFlush = true;
        }

        public void Log(string source, int streamPos, byte[] body, double pcapTimeSec)
        {
            string ts = Epoch.Plus(pcapTimeSec).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string bodyHex = BitConverter.ToString(body).Replace("-", "").ToLower();
            string parsed = BuildParsed(body);
            string line = string.Format(
                "{{\"ts\":\"{0}\",\"source\":\"{1}\",\"tcpSeq\":{2},\"len\":{3},\"bodyHex\":\"{4}\",\"parsed\":{5}}}",
                ts, source, streamPos, body.Length, bodyHex, parsed);
            lock (_lock) { _w.WriteLine(line); Count++; }
        }

        static string BuildParsed(byte[] body)
        {
            if (body == null || body.Length < 1) return "null";
            int channelByte = body[0];
            string senderIdStr = "null";
            string senderStr = "null";
            string textOffsetStr = "null";
            if (body.Length >= 7)
                senderIdStr = BitConverter.ToUInt32(body, 3).ToString();
            if (body.Length >= 8)
            {
                byte nlen = body[7];
                if (nlen >= 1 && nlen <= 15 && 8 + nlen <= body.Length)
                {
                    bool ok = true;
                    for (int k = 0; k < nlen; k++)
                    {
                        byte b = body[8 + k];
                        if (b < 0x20 || b > 0x7E) { ok = false; break; }
                    }
                    if (ok)
                    {
                        string nm = Encoding.ASCII.GetString(body, 8, nlen)
                            .Replace("\\", "\\\\").Replace("\"", "\\\"");
                        senderStr = "\"" + nm + "\"";
                        textOffsetStr = (8 + nlen).ToString();
                    }
                }
            }
            return string.Format(
                "{{\"channelByte\":{0},\"senderId\":{1},\"sender\":{2},\"textOffset\":{3},\"text\":null}}",
                channelByte, senderIdStr, senderStr, textOffsetStr);
        }

        public void Dispose()
        {
            try { _w.Close(); } catch { }
        }
    }

    // Epoch helper — shared by ChatDecoder and TranslationService.
    // Only defined here if not already defined elsewhere in the namespace.
    static class Epoch
    {
        static readonly DateTime Origin = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static DateTime Plus(double sec)
        {
            return Origin.AddSeconds(sec);
        }
    }
}
