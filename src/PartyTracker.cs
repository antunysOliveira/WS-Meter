// ==================== Quem está em grupo (PT) com o usuário ====================
//
// O servidor só informa o grupo do próprio usuário; o grupo dos outros não vem em mensagem
// nenhuma. Soltas ou dentro do tag=492:
//   tag=207: [quem u32][nome...]                 entrou no grupo (ou já estava, quando o usuário entra)
//   tag=48,  4 B: [quem u32]                     saiu; com o id do usuário, acabou o grupo para ele
//   tag=49, 15 B: [vida% u8][mana% u8][quem u32][mapa e posição]   só vem de membros, quando algo muda

using System;
using System.Collections.Generic;

namespace WSEngine
{
    internal class PartyTracker
    {
        const int JoinTag = 207, LeaveTag = 48, StatusTag = 49, StatusLength = 15;
        // O jogo fala o tempo todo: silêncio assim é captura parada, e o grupo pode ter mudado.
        const double MaxSilenceSec = 60;

        readonly HashSet<uint> _members = new HashSet<uint>();   // sem o usuário
        double _lastTime;
        uint _me;

        public int Count { get { return _members.Count; } }

        public bool Contains(uint id) { return _members.Count > 0 && (id == _me || _members.Contains(id)); }

        // Pode receber a captura inteira a cada chamada: só o que é novo conta.
        public void Update(IList<TlvMessage> messages, uint me)
        {
            if (me != 0 && me != _me)
            {
                if (_me != 0) _members.Clear();   // trocou de personagem
                _me = me;
                _members.Remove(me);
            }
            if (messages == null) return;
            double newest = _lastTime;
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                if (m == null || m.Body == null || m.ClientToServer || m.Time <= _lastTime) continue;
                if (m.Time - newest > MaxSilenceSec) _members.Clear();
                newest = Math.Max(newest, m.Time);
                if (m.Tag != 492) { Apply(m.Tag, m.Body); continue; }
                var box = m.Open492();
                if (box == null || box.Messages == null) continue;
                foreach (var inner in box.Messages)
                    if (inner != null && inner.Body != null) Apply(inner.Tag, inner.Body);
            }
            _lastTime = newest;
        }

        void Apply(int tag, byte[] b)
        {
            if (tag == JoinTag && b.Length > 5) Add(BitConverter.ToUInt32(b, 0));
            else if (tag == StatusTag && b.Length == StatusLength) Add(BitConverter.ToUInt32(b, 2));
            else if (tag == LeaveTag && b.Length == 4)
            {
                uint id = BitConverter.ToUInt32(b, 0);
                if (id == _me) _members.Clear(); else _members.Remove(id);
            }
        }

        void Add(uint id) { if (id != 0 && id < 0x01000000 && id != _me) _members.Add(id); }
    }
}
