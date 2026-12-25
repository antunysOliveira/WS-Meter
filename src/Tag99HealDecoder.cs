// ==================== tag=99 Heal Decoder (LZ4-aware) ====================
//
// Individual heal event decoder.
//
// [LIDO] Reader FUN_0065db40 (vtable 0xc0e978) decompiled 2026-09-21:
//   +0   u8  bool  (crit flag — [INFERIDO], 14/231 records set on
//                    ws_20260920_212612 ≈ 6% consistent with crit rate)
//   +1   u32 amount (RAW heal amount, pre-overheal)
//   +5   u32 tgt (quem recebeu a cura)
//   +9   u32 src (quem curou)
// Wire body length: 13 bytes (server version >= 0x895ff8, current 13.4.3).
//
// Até 25/12/2026 os dois ids estavam trocados aqui, e a cura contava para quem recebia.
// Provas [MEDIDO]:
//   - sum(amount) por +9 bate com a aba "Restaurador" do placar (tag=554 u32[1]): exato em
//     4 de 10 pessoas e acima nas outras 6 (o placar desconta a cura que sobra).
//   - 7486 momentos com um só id em +9 e 3 ou mais em +5 (cura em grupo); o contrário, 16.
//   - entre jogadores de classe conhecida, +9 é quase só Xamã e Necromante.
//
// Nested inside tag=492 LZ4 container using same TLV walk as damage decoder.

using System;
using System.Collections.Generic;

namespace WSEngine
{
    internal struct HealEvent
    {
        public uint Amount;
        public uint SourceId;
        public uint TargetId;
        public bool IsCrit;
        public double Time;
    }

    internal class Tag99HealDecoder
    {
        const int HealTag = 99;
        const int HealBodyLength = 13;
        internal const int ScoreboardMinUncompressedBytes = 4800;

        internal event Action<HealEvent> OnHeal;

        public int Bodies492Total;
        public int Bodies492DecompOk;
        public int Bodies492DecompFail;

        internal void Feed(IList<TlvMessage> messages, DateTime frameTime)
        {
            if (messages == null) return;
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                if (m == null) continue;
                if (m.Tag == HealTag && m.Body != null && m.Body.Length == HealBodyLength)
                {
                    Emit(m.Time, m.Body, 0);
                    continue;
                }
                if (m.Tag == 492 && m.Body != null && m.Body.Length >= 5)
                {
                    ParseContainer(m);
                }
            }
        }

        void ParseContainer(TlvMessage m)
        {
            Bodies492Total++;
            var box = m.Open492();
            if (box == null) { Bodies492DecompFail++; return; }
            if (!box.Exact) return;
            Bodies492DecompOk++;

            if (box.UncompressedLength >= ScoreboardMinUncompressedBytes) return;

            foreach (var sub in box.Messages)
            {
                if (sub.Tag == HealTag && sub.Body != null && sub.Body.Length == HealBodyLength)
                {
                    Emit(m.Time, sub.Body, 0);
                }
            }
        }

        void Emit(double msgTime, byte[] buf, int off)
        {
            bool crit = buf[off + 0] != 0;
            uint amount = BitConverter.ToUInt32(buf, off + 1);
            uint tgt    = BitConverter.ToUInt32(buf, off + 5);
            uint src    = BitConverter.ToUInt32(buf, off + 9);   // 0 = cura sem autor
            if (tgt == 0 || amount == 0) return;
            var h = OnHeal;
            if (h != null) h(new HealEvent
            {
                Amount = amount,
                SourceId = src,
                TargetId = tgt,
                IsCrit = crit,
                Time = msgTime,
            });
        }

    }
}
