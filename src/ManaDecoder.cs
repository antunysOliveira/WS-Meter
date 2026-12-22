// ==================== Mana gasta e regenerada, por jogador ====================
//
// Duas mensagens, soltas ou dentro do tag=492, para todos que estão perto:
//   tag=92, 12 B: [mana i32][quem u32][mana MÁXIMA i32]   mudança por habilidade ou buff
//   tag=98, 12 B: [mana i32][quem u32][vida i32]          regeneração automática
//
// Buff que muda a mana máxima também mexe na atual (corta quando sai, enche quando entra).
// Isso não é gasto nem regeneração.

using System;
using System.Collections.Generic;

namespace WSEngine
{
    internal class ManaTotal
    {
        public long Spent, Regen;

        // Efeito de uma troca de mana máxima ainda por descontar.
        internal double MaxChangedAt = double.MinValue;
        internal long BuffFill;
    }

    internal static class ManaDecoder
    {
        const int ChangeTag = 92, RegenTag = 98, BodyLength = 12;
        const uint FirstNonPlayerId = 0x01000000;
        const double SameChangeSec = 0.3;   // o jogo manda a troca de máximo em mensagens separadas

        internal static Dictionary<uint, ManaTotal> Build(IList<TlvMessage> messages, double fromTime)
        {
            var totals = new Dictionary<uint, ManaTotal>();
            if (messages == null) return totals;
            foreach (var m in messages)
            {
                if (m == null || m.Body == null || m.ClientToServer || m.Time < fromTime) continue;
                if (m.Tag != 492) { Add(totals, m.Tag, m.Body, m.Time); continue; }
                var box = m.Open492();
                if (box == null) continue;
                foreach (var inner in box.Messages)
                    if (inner != null) Add(totals, inner.Tag, inner.Body, m.Time);
            }
            return totals;
        }

        static void Add(Dictionary<uint, ManaTotal> totals, int tag, byte[] body, double time)
        {
            if ((tag != ChangeTag && tag != RegenTag) || body == null || body.Length != BodyLength) return;
            int mana = BitConverter.ToInt32(body, 0);
            uint id = BitConverter.ToUInt32(body, 4);
            if (id == 0 || id >= FirstNonPlayerId) return;
            ManaTotal t;
            if (!totals.TryGetValue(id, out t)) totals[id] = t = new ManaTotal();

            if (tag == RegenTag) { if (mana > 0) t.Regen += mana; return; }

            int max = BitConverter.ToInt32(body, 8);
            bool sameChange = time - t.MaxChangedAt <= SameChangeSec;
            if (max != 0)
            {
                if (!sameChange) t.BuffFill = 0;
                t.MaxChangedAt = time;
                t.BuffFill += Math.Max(0, max) + Math.Max(0, -(long)mana);
            }
            else if (mana < 0) t.Spent -= mana;
            else if (sameChange && mana <= t.BuffFill) t.BuffFill -= mana;
            else t.Regen += mana;
        }
    }
}
