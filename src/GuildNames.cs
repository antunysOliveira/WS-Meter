// ==================== Nome das guildas, por número ====================
//
// A ficha de cada pessoa só tem o número da guilda. O jogo guarda o nome apenas das que o
// servidor já contou, e perde tudo ao fechar. Aqui os nomes ficam salvos entre uma vez e outra:
//   data/guild-names.json                  lista inicial, vai com o programa
//   ws-engine.guild-names.json             o que este computador aprendeu
// Aprende da tabela do jogo (AreaReader) e da captura:
//   tag=206: [guilda u32][tamanho u8][nome utf16][3 bytes]
// Guilda pode trocar de nome: vale o último visto.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WSEngine
{
    internal static class GuildNames
    {
        const int NameTag = 206, TailLength = 3;

        static readonly Dictionary<uint, string> _names = new Dictionary<uint, string>();
        static readonly Dictionary<uint, string> _learned = new Dictionary<uint, string>();
        static string _savePath;
        static bool _dirty;
        static double _lastTime;

        public static void Load(string seedPath, string savePath)
        {
            _savePath = savePath;
            ReadFile(seedPath, _names);
            ReadFile(savePath, _learned);
            foreach (var kv in _learned) _names[kv.Key] = kv.Value;
        }

        public static string Get(uint id) { string n; return _names.TryGetValue(id, out n) ? n : ""; }

        public static void Learn(uint id, string name)
        {
            if (id == 0 || string.IsNullOrEmpty(name) || Get(id) == name) return;
            _names[id] = _learned[id] = name;
            _dirty = true;
        }

        // Pode receber a captura inteira a cada chamada: só o que é novo conta.
        public static void Update(IList<TlvMessage> messages)
        {
            double newest = _lastTime;
            foreach (var m in messages)
            {
                if (m == null || m.Body == null || m.ClientToServer || m.Time <= _lastTime) continue;
                newest = Math.Max(newest, m.Time);
                if (m.Tag == NameTag) { Learn(m.Body); continue; }
                var box = m.Tag == 492 ? m.Open492() : null;
                if (box == null || box.Messages == null) continue;
                foreach (var inner in box.Messages)
                    if (inner != null && inner.Tag == NameTag && inner.Body != null) Learn(inner.Body);
            }
            _lastTime = newest;
        }

        static void Learn(byte[] b)
        {
            if (b.Length < 5 || b[4] == 0 || b[4] % 2 != 0 || b.Length != 5 + b[4] + TailLength) return;
            Learn(BitConverter.ToUInt32(b, 0), Encoding.Unicode.GetString(b, 5, b[4]));
        }

        public static void Save()
        {
            if (!_dirty || _savePath == null) return;
            _dirty = false;
            var sb = new StringBuilder("{");
            foreach (var kv in _learned)
                sb.Append(sb.Length > 1 ? "," : "").Append("\n  \"").Append(kv.Key).Append("\": \"")
                  .Append(kv.Value.Replace("\\", "").Replace("\"", "")).Append('"');
            string tmp = _savePath + ".tmp";
            File.WriteAllText(tmp, sb.Append("\n}\n").ToString(), new UTF8Encoding(false));
            if (File.Exists(_savePath)) File.Replace(tmp, _savePath, null); else File.Move(tmp, _savePath);
        }

        static void ReadFile(string path, Dictionary<uint, string> into)
        {
            if (!File.Exists(path)) return;
            foreach (Match m in Regex.Matches(File.ReadAllText(path, Encoding.UTF8), "\"(\\d+)\"\\s*:\\s*\"([^\"]+)\""))
            {
                uint id;
                if (uint.TryParse(m.Groups[1].Value, out id)) into[id] = m.Groups[2].Value;
            }
        }
    }
}
