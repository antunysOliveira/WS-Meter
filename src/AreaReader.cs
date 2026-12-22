// ==================== AreaReader — quem está na área, direto da memória do jogo ====================
//
// O cliente do Warspear mantém uma tabela com tudo que está perto (é o que Social > Local
// mostra). Abrir aquela tela não pede nada ao servidor: a tabela já é atualizada sozinha.
// Aqui só lemos (ReadProcessMemory), nunca escrevemos. Custa uns 5 ms e ~130 KB.
//
// Os endereços valem para o warspear.exe atual (32 bits, base 0x400000) e PODEM MUDAR num
// patch. Se algo não bater, Read() devolve null e o app segue com o método antigo.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WSEngine
{
    class AreaBuff
    {
        public int ItemId;
        public double RemainSec;   // -1 = sem prazo
    }

    // Buff que não é consumível: habilidade, guilda, evento.
    class AreaEffect
    {
        public int EffectId, SkillId, Stacks = 1;
        public double RemainSec;   // -1 = sem prazo
    }

    class AreaPerson
    {
        public uint Id;
        public string Name;
        public int ClassId, Level, Hp, HpMax;
        public uint GuildId;
        public uint BodyId;   // número do corpo; só vale para quem está morto
        // A vida fica em zero ou abaixo (golpe maior que a vida) até a pessoa reviver.
        public bool Dead { get { return Hp <= 0 && HpMax > 0; } }
        public string Guild = "";
        public List<AreaBuff> Items = new List<AreaBuff>();   // poção, card, comida
        public List<AreaEffect> Effects = new List<AreaEffect>();   // os demais, iguais somados em Stacks
        public List<string> Pets = new List<string>();
    }

    class AreaSnapshot
    {
        public Dictionary<uint, AreaPerson> People = new Dictionary<uint, AreaPerson>();
        public int Others;   // NPCs, mobs e invocações
        public HashSet<uint> Ids = new HashSet<uint>();   // todos da tabela, NPCs inclusive
        public Dictionary<uint, string> Bodies = new Dictionary<uint, string>();   // corpos de jogadores: número -> nome
        public uint MeId;    // personagem do usuário; 0 se não achou
    }

    // Há quanto tempo cada pessoa está morta. O jogo não guarda a hora: contamos desde a
    // leitura em que a vida zerou. Quem já apareceu morto fica como "pelo menos".
    //
    // Cerca de 1 s depois da morte o jogo troca a pessoa por um corpo, que fica em outra lista
    // (AreaSnapshot.Bodies). Quem está só como corpo é devolvido à lista de pessoas.
    class DeathClock
    {
        const double MaxBody = 180;      // sem ver corpo nem pessoa por tanto tempo: reviveu longe
        const double BodyGrace = 2.5;    // corpo sumiu: espera mais uma leitura antes de tirar
        public const uint UnknownId = 0xC0000000;   // corpo de quem nunca vimos vivo: UnknownId | número do corpo
        class Entry { public double Since, BodyAt; public bool AtLeast, BodySeen; public AreaPerson Person; public uint Body; }
        readonly Dictionary<uint, Entry> _dead = new Dictionary<uint, Entry>();
        readonly Dictionary<string, AreaPerson> _known = new Dictionary<string, AreaPerson>();   // o corpo só traz o nome
        readonly HashSet<uint> _oldBodies = new HashSet<uint>();   // corpos de quem já reviveu
        HashSet<uint> _seen = new HashSet<uint>();
        uint _me;

        // now em segundos, de um relógio que só anda para a frente. Acrescenta os corpos em snap.
        public void Update(AreaSnapshot snap, double now)
        {
            if (snap.MeId != 0) _me = snap.MeId;
            // Nada em comum com a leitura anterior (NPCs inclusive): mudou de mapa.
            bool sameMap = false;
            foreach (var id in snap.Ids)
                if (id != _me && _seen.Contains(id)) { sameMap = true; break; }
            var alive = new HashSet<string>();
            foreach (var p in snap.People.Values)
            {
                _known[p.Name] = p;
                if (!p.Dead) alive.Add(p.Name);
            }
            _oldBodies.RemoveWhere(b => !snap.Bodies.ContainsKey(b));

            foreach (var id in new List<uint>(_dead.Keys))
            {
                var e = _dead[id];
                string bodyName;
                bool body = e.Body != 0 && snap.Bodies.TryGetValue(e.Body, out bodyName) && bodyName == e.Person.Name;
                if (body) { e.BodySeen = true; e.BodyAt = now; }
                if (alive.Contains(e.Person.Name))
                {
                    if (body) _oldBodies.Add(e.Body);
                    _dead.Remove(id);
                }
                else if (!snap.People.ContainsKey(id) && !body
                    && (now - Math.Max(e.Since, e.BodyAt) > MaxBody || (id != _me && (e.BodySeen ? now - e.BodyAt > BodyGrace : !sameMap))))
                    _dead.Remove(id);
            }
            foreach (var p in snap.People.Values)
            {
                if (!p.Dead) continue;
                Entry e;
                if (!_dead.TryGetValue(p.Id, out e))
                    _dead[p.Id] = e = new Entry { Since = now, AtLeast = !_seen.Contains(p.Id) };
                e.Person = p;
                if (p.BodyId != 0) e.Body = p.BodyId;
            }
            foreach (var b in snap.Bodies)
            {
                if (alive.Contains(b.Value) || _oldBodies.Contains(b.Key)) continue;
                AreaPerson p;
                if (!_known.TryGetValue(b.Value, out p)) p = new AreaPerson { Id = UnknownId | b.Key, Name = b.Value };
                Entry e;
                if (!_dead.TryGetValue(p.Id, out e))
                    _dead[p.Id] = e = new Entry { Since = now, AtLeast = !_seen.Contains(p.Id), Person = p };
                e.Body = b.Key; e.BodySeen = true; e.BodyAt = now;
            }

            _seen = new HashSet<uint>(snap.Ids);
            foreach (var kv in _dead)
            {
                _seen.Add(kv.Key);
                if (snap.People.ContainsKey(kv.Key)) continue;
                var gone = kv.Value.Person;
                gone.Hp = 0;
                gone.Items.Clear(); gone.Effects.Clear(); gone.Pets.Clear();   // não dá mais para saber
                snap.People[kv.Key] = gone;
                if (kv.Key == _me) snap.MeId = _me;
            }
        }

        // Segundos no chão, ou -1 se está vivo.
        public double Seconds(uint id, double now, out bool atLeast)
        {
            Entry e;
            atLeast = _dead.TryGetValue(id, out e) && e.AtLeast;
            return e == null ? -1 : now - e.Since;
        }
    }

    static class AreaReader
    {
        // Endereço fixo relativo à base do módulo -> gerente do mapa -> raízes das tabelas.
        const uint WorldRva = 0xE09408 - 0x400000;
        const uint OffEntityTable = 0x10, OffMe = 0x14, OffBodyTable = 0x1C, OffGuildHolder = 0xDC, OffGuildTable = 0x60;
        // Nó: [pai][esq][dir][cor][chave][valor]
        const int NodeLeft = 4, NodeRight = 8, NodeKey = 16, NodeValue = 20;
        // Ficha
        const int EntName = 0x58, EntNameLen = 0x60, EntId = 0x104, EntHp = 0x110, EntHpMax = 0x114,
                  EntEffects = 0x2B0, EntLevel = 0x2F0, EntOwner = 0x308, EntClass = 0x405, EntGuild = 0x40C, EntSize = 0x410;
        // Corpo: nome nos mesmos lugares da ficha; o modelo só vem preenchido em monstro. Na
        // ficha, o número do corpo ocupa 2 bytes (os outros 2 podem ter lixo).
        const int EntBody = 0xF8, BodyModel = 0x8C, BodySize = 0x94;
        // Efeito (o 4 é o mesmo atributo do tag=429: item consumível)
        const int EffItem = 0x0C, EffSkill = 0x10, EffType = 0x14, EffRemainMs = 0x28, EffSize = 0x2C;
        const uint ConsumableEffect = 4;
        // Nó da guilda: nome guardado no próprio nó
        const int GuildNamePtr = 0x1C, GuildNameLen = 0x24, GuildNodeSize = 0x28;
        const int MaxNodes = 5000;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll")]
        static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

        static IntPtr _handle = IntPtr.Zero;
        static uint _base;
        static readonly Dictionary<uint, string> _guildNames = new Dictionary<uint, string>();

        // Motivo da última falha, para o log e para a tela.
        public static string Error { get; private set; }

        // Foto da área agora, ou null (ver Error). Usar sempre da mesma thread.
        public static AreaSnapshot Read()
        {
            if (!Open()) return null;
            string why = null;
            // O jogo mexe na tabela enquanto lemos: uma foto torta é descartada e refeita.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var snap = TryRead(out why);
                if (snap != null) { Error = null; return snap; }
            }
            Error = why;
            return null;
        }

        static bool Open()
        {
            uint code;
            if (_handle != IntPtr.Zero && GetExitCodeProcess(_handle, out code) && code == 259) return true;
            Close();
            var procs = Process.GetProcessesByName("warspear");
            try
            {
                if (procs.Length == 0) { Error = "jogo fechado"; return false; }
                _handle = OpenProcess(0x0410, false, procs[0].Id);   // QUERY_INFORMATION | VM_READ
                if (_handle == IntPtr.Zero) { Error = "sem permissão para ler o jogo"; return false; }
                try { _base = (uint)procs[0].MainModule.BaseAddress.ToInt64(); }
                catch (Exception ex) { Error = "base do jogo: " + ex.Message; Close(); return false; }
                return true;
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }

        public static void Close()
        {
            if (_handle != IntPtr.Zero) CloseHandle(_handle);
            _handle = IntPtr.Zero;
            _guildNames.Clear();
        }

        static AreaSnapshot TryRead(out string why)
        {
            uint world = U32(U32(_base + WorldRva));
            uint table = world == 0 ? 0 : U32(world + OffEntityTable);
            if (table == 0) { why = "fora do mapa"; return null; }

            int expected;
            var nodes = ReadTable(table, 24, out expected);
            if (nodes == null || nodes.Count == 0) { why = "tabela da área não reconhecida (o jogo atualizou?)"; return null; }
            if (nodes.Count != expected) { why = "tabela mudou durante a leitura"; return null; }

            var snap = new AreaSnapshot { Ids = new HashSet<uint>(nodes.Keys) };
            var owned = new List<KeyValuePair<uint, string>>();
            int bad = 0;
            foreach (var kv in nodes)
            {
                uint id = kv.Key;
                byte[] e = Bytes(BitConverter.ToUInt32(kv.Value, NodeValue), EntSize);
                if (e == null || BitConverter.ToUInt32(e, EntId) != id) { bad++; continue; }
                string name = Text(BitConverter.ToUInt32(e, EntName), BitConverter.ToUInt32(e, EntNameLen));
                if (id >= 0x01000000)
                {
                    snap.Others++;
                    uint owner = BitConverter.ToUInt32(e, EntOwner);
                    if (owner != 0 && !string.IsNullOrEmpty(name)) owned.Add(new KeyValuePair<uint, string>(owner, name));
                    continue;
                }
                int cls = e[EntClass];
                if (string.IsNullOrEmpty(name) || cls < 1 || cls > 20) { bad++; continue; }
                var p = new AreaPerson
                {
                    Id = id, Name = name, ClassId = cls, Level = e[EntLevel],
                    Hp = BitConverter.ToInt32(e, EntHp), HpMax = BitConverter.ToInt32(e, EntHpMax),
                };
                if (p.Dead) p.BodyId = BitConverter.ToUInt16(e, EntBody);
                uint guild = BitConverter.ToUInt32(e, EntGuild);
                if (guild != 0) p.GuildId = U32(guild + 8);
                ReadEffects(BitConverter.ToUInt32(e, EntEffects), p);
                snap.People[id] = p;
            }
            // Um ou outro registro pode estar sendo criado agora; muitos = endereço errado.
            if (bad * 5 > nodes.Count) { why = "fichas não reconhecidas: " + bad + " de " + nodes.Count + " (o jogo atualizou?)"; return null; }

            foreach (var o in owned)
            {
                AreaPerson p;
                if (snap.People.TryGetValue(o.Key, out p)) p.Pets.Add(o.Value);
            }
            uint me = U32(world + OffMe);
            uint meId = me == 0 ? 0 : U32(me + EntId);
            if (snap.People.ContainsKey(meId)) snap.MeId = meId;
            FillGuildNames(world, snap);
            ReadBodies(world, snap);
            why = null;
            return snap;
        }

        static void ReadBodies(uint world, AreaSnapshot snap)
        {
            uint table = U32(world + OffBodyTable);
            int expected;
            var nodes = table == 0 ? null : ReadTable(table, 24, out expected);
            if (nodes == null) return;
            foreach (var kv in nodes)
            {
                byte[] b = Bytes(BitConverter.ToUInt32(kv.Value, NodeValue), BodySize);
                if (b == null || BitConverter.ToUInt32(b, BodyModel) != 0) continue;
                string name = Text(BitConverter.ToUInt32(b, EntName), BitConverter.ToUInt32(b, EntNameLen));
                if (!string.IsNullOrEmpty(name)) snap.Bodies[kv.Key & 0xFFFF] = name;
            }
        }

        static void ReadEffects(uint table, AreaPerson p)
        {
            int expected;
            var nodes = table == 0 ? null : ReadTable(table, 24, out expected);
            if (nodes == null) return;
            foreach (var n in nodes.Values)
            {
                byte[] f = Bytes(BitConverter.ToUInt32(n, NodeValue), EffSize);
                if (f == null) continue;
                int ms = BitConverter.ToInt32(f, EffRemainMs);
                uint type = BitConverter.ToUInt32(f, EffType);
                int potion = GameData.CastlePotion((int)type);
                if (potion != 0) { p.Items.Add(new AreaBuff { ItemId = potion, RemainSec = Remain(ms) }); continue; }
                if (type != ConsumableEffect) { AddEffect(p, (int)type, BitConverter.ToInt32(f, EffSkill), ms); continue; }
                int item = BitConverter.ToUInt16(f, EffItem);
                if (item == 0) continue;
                p.Items.Add(new AreaBuff { ItemId = item, RemainSec = Remain(ms) });
            }
            // A ordem da tabela muda sozinha; fixa para os ícones não trocarem de lugar.
            p.Effects.Sort((a, b) => a.EffectId != b.EffectId ? a.EffectId.CompareTo(b.EffectId) : a.SkillId.CompareTo(b.SkillId));
        }

        // Sem prazo começa em -1 e segue descendo; perto de zero é só um que está acabando.
        static double Remain(int ms) { return ms < -3000 ? -1 : Math.Max(0, ms) / 1000.0; }

        static void AddEffect(AreaPerson p, int effect, int skill, int ms)
        {
            double sec = Remain(ms);
            foreach (var e in p.Effects)
                if (e.EffectId == effect && e.SkillId == skill)
                {
                    e.Stacks++;
                    e.RemainSec = e.RemainSec < 0 || sec < 0 ? -1 : Math.Max(e.RemainSec, sec);
                    return;
                }
            p.Effects.Add(new AreaEffect { EffectId = effect, SkillId = skill, RemainSec = sec });
        }

        static void FillGuildNames(uint world, AreaSnapshot snap)
        {
            bool missing = false;
            foreach (var p in snap.People.Values)
                if (p.GuildId != 0 && !_guildNames.ContainsKey(p.GuildId)) { missing = true; break; }
            if (missing)
            {
                uint holder = U32(world + OffGuildHolder);
                int expected;
                var nodes = holder == 0 ? null : ReadTable(holder + OffGuildTable, GuildNodeSize, out expected);
                if (nodes != null)
                    foreach (var n in nodes)
                    {
                        string g = Text(BitConverter.ToUInt32(n.Value, GuildNamePtr), BitConverter.ToUInt32(n.Value, GuildNameLen));
                        if (string.IsNullOrEmpty(g)) continue;
                        _guildNames[n.Key] = g;
                        GuildNames.Learn(n.Key, g);
                    }
            }
            foreach (var p in snap.People.Values)
            {
                if (p.GuildId == 0) continue;
                string g = GuildNames.Get(p.GuildId);
                p.Guild = g != "" ? g : "#" + p.GuildId;   // tem guilda, mas o nome ainda não apareceu
            }
        }

        // Percorre a árvore [raiz][quantidade] e devolve chave -> bytes do nó.
        static Dictionary<uint, byte[]> ReadTable(uint table, int nodeSize, out int expected)
        {
            expected = 0;
            byte[] head = Bytes(table, 8);
            if (head == null) return null;
            expected = BitConverter.ToInt32(head, 4);
            if (expected < 0 || expected > MaxNodes) return null;
            var nodes = new Dictionary<uint, byte[]>();
            var pending = new Stack<uint>();
            pending.Push(BitConverter.ToUInt32(head, 0));
            while (pending.Count > 0 && nodes.Count <= expected)
            {
                uint at = pending.Pop();
                byte[] n = at == 0 ? null : Bytes(at, nodeSize);
                if (n == null) continue;
                uint key = BitConverter.ToUInt32(n, NodeKey);
                if (nodes.ContainsKey(key)) continue;
                nodes[key] = n;
                pending.Push(BitConverter.ToUInt32(n, NodeLeft));
                pending.Push(BitConverter.ToUInt32(n, NodeRight));
            }
            return nodes;
        }

        static byte[] Bytes(uint addr, int size)
        {
            if (addr < 0x10000) return null;
            var buf = new byte[size];
            IntPtr read;
            return ReadProcessMemory(_handle, new IntPtr((long)addr), buf, new IntPtr(size), out read) && read.ToInt64() == size ? buf : null;
        }

        static uint U32(uint addr)
        {
            byte[] b = Bytes(addr, 4);
            return b == null ? 0 : BitConverter.ToUInt32(b, 0);
        }

        static string Text(uint addr, uint chars)
        {
            if (chars == 0 || chars > 60) return null;
            byte[] b = Bytes(addr, (int)chars * 2);
            return b == null ? null : Encoding.Unicode.GetString(b);
        }

        // WS-engine.exe --area : imprime a lista no terminal. Serve para conferir depois de um patch.
        public static int RunCli()
        {
            var sw = Stopwatch.StartNew();
            var snap = Read();
            sw.Stop();
            if (snap == null) { Console.Error.WriteLine("area: " + Error); return 1; }
            Console.WriteLine("jogadores=" + snap.People.Count + " outros=" + snap.Others + " corpos=" + string.Join(",", new List<string>(snap.Bodies.Values).ToArray()) + " ms=" + sw.ElapsedMilliseconds
                + " eu=" + (snap.MeId == 0 ? "?" : snap.People[snap.MeId].Name));
            foreach (var p in snap.People.Values)
            {
                var items = new List<string>();
                foreach (var b in p.Items)
                    items.Add(GameData.BuffName(b.ItemId) + " " + (b.RemainSec < 0 ? "sem prazo" : (int)b.RemainSec + "s"));
                var effects = new List<string>();
                foreach (var e in p.Effects)
                {
                    int icon; string name;
                    GameData.EffectInfo(e.EffectId, e.SkillId, out icon, out name);
                    effects.Add(name + (e.Stacks > 1 ? " x" + e.Stacks : ""));
                }
                Console.WriteLine("0x" + p.Id.ToString("x8") + " | " + p.Name + " | " + GameData.ClassName(p.ClassId) + " nv" + p.Level
                    + " | " + (p.GuildId == 0 ? "-" : p.Guild) + " | " + p.Hp + "/" + p.HpMax + (p.Dead ? " MORTO" : "")
                    + " | efeitos: " + string.Join(", ", effects.ToArray()) + " | " + string.Join(", ", items.ToArray()) + " | pets: " + string.Join(", ", p.Pets.ToArray()));
            }
            return 0;
        }
    }
}
