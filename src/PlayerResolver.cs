// PlayerResolver — on-demand memory lookup for player name + class.
//
// Given a world entity_id from a damage frame, search Warspear's memory for a
// PlayerEntry struct where offset 0 matches the id, then extract the UTF-16
// name + optional classId (from adjacent PlayerClassEntry struct sharing the
// same name).
//
// No cache and no JSON persistence: the caller batches ids and spaces the scans
// (ResolveWorkerLoop in WS-engine.cs).
//
// Requires WS-engine.exe running as Administrator (manifest already sets this).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WSEngine
{
    static class PlayerResolver
    {
        [Flags]
        enum ProcessAccess : uint { QueryInformation = 0x0400, VmRead = 0x0010 }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(ProcessAccess desiredAccess, bool inheritHandle, int processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out int lpNumberOfBytesRead);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern int VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, int dwLength);
        [DllImport("kernel32.dll")]
        static extern void GetSystemInfo(out SYSTEM_INFO Info);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress; public IntPtr AllocationBase;
            public uint AllocationProtect; public IntPtr RegionSize;
            public uint State; public uint Protect; public uint Type;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_INFO
        {
            public ushort ProcessorArchitecture; public ushort Reserved; public uint PageSize;
            public IntPtr MinimumApplicationAddress; public IntPtr MaximumApplicationAddress;
            public IntPtr ActiveProcessorMask; public uint NumberOfProcessors;
            public uint ProcessorType; public uint AllocationGranularity;
            public ushort ProcessorLevel; public ushort ProcessorRevision;
        }

        const uint MEM_COMMIT = 0x1000;
        const uint PAGE_GUARD = 0x100;
        const uint PAGE_NOACCESS = 0x01;
        static bool IsReadable(uint p) { return (p & PAGE_GUARD) == 0 && (p & PAGE_NOACCESS) == 0 && (p & 0xEE) != 0; }

        public struct Resolved { public string Name; public int ClassId; }

        // Looks every id up in a single walk over the game's memory. One walk reads ~500 MB
        // (about a second of CPU), so callers must batch ids and must not call this in a loop.
        // Ids that are not loaded in the client are simply absent from the result.
        public static Dictionary<uint, Resolved> LookupMany(ICollection<uint> ids)
        {
            var found = new Dictionary<uint, Resolved>();
            var wanted = new HashSet<uint>();
            var low16 = new bool[65536];   // cheap pre-filter: low half of every wanted id
            foreach (uint id in ids) if (id != 0 && wanted.Add(id)) low16[id & 0xFFFF] = true;
            if (wanted.Count == 0) return found;

            var procs = Process.GetProcessesByName("warspear");
            if (procs.Length == 0) return found;
            IntPtr handle = OpenProcess(ProcessAccess.QueryInformation | ProcessAccess.VmRead, false, procs[0].Id);
            foreach (var p in procs) p.Dispose();
            if (handle == IntPtr.Zero) return found;
            try
            {
                SYSTEM_INFO si; GetSystemInfo(out si);
                ulong minAddr = (ulong)si.MinimumApplicationAddress.ToInt64();
                ulong maxAddr = 0x7FFFFFFFUL;
                // Pass 1: find name struct where offset 0 == entityId
                // Look for `[id u32][selfPtr u32]<any 8 bytes>[nlen u32][utf16 name]`
                // in TWO layouts:
                //   A) nlen at offset 12 (type=0x13 style, name at +16)
                //   B) nlen at offset 16 (no-type style, name at +20)
                WalkRegions(handle, minAddr, maxAddr, (buf, read) => {
                    for (int i = 0; i + 32 <= read; i++)
                    {
                        if (!low16[buf[i] | (buf[i + 1] << 8)]) continue;
                        uint id = BitConverter.ToUInt32(buf, i);
                        if (!wanted.Contains(id)) continue;
                        string name = NameAt(buf, read, i);
                        if (name == null) continue;
                        found[id] = new Resolved { Name = name };
                        wanted.Remove(id);
                        if (wanted.Count == 0) return true;
                    }
                    return false;
                });
                if (found.Count == 0) return found;

                // Pass 2: find class struct with matching name — walk ALL regions (class
                // struct may live in a separate memory region from the name struct).
                var classByName = new Dictionary<string, int>();
                foreach (var r in found.Values) classByName[r.Name] = 0;
                int missing = classByName.Count;
                WalkRegions(handle, minAddr, maxAddr, (buf, read) => {
                    for (int i = 0; i + 16 <= read; i++)
                    {
                        if (buf[i + 1] != 0x21) continue;
                        string name = ClassNameAt(buf, read, i);
                        int known;
                        if (name == null || !classByName.TryGetValue(name, out known) || known != 0) continue;
                        classByName[name] = buf[i];
                        if (--missing == 0) return true;
                    }
                    return false;
                });
                foreach (uint id in new List<uint>(found.Keys))
                    found[id] = new Resolved { Name = found[id].Name, ClassId = classByName[found[id].Name] };
                return found;
            }
            finally { CloseHandle(handle); }
        }

        static string NameAt(byte[] buf, int read, int i)
        {
            for (int layoutOff = 12; layoutOff <= 16; layoutOff += 4)
            {
                if (i + layoutOff + 4 > read) break;
                if (buf[i + layoutOff + 1] != 0 || buf[i + layoutOff + 2] != 0 || buf[i + layoutOff + 3] != 0) continue;
                byte nlen = buf[i + layoutOff];
                if (nlen < 3 || nlen > 20) continue;
                int nameStart = i + layoutOff + 4;
                if (nameStart + nlen * 2 > read) continue;
                uint selfPtr = BitConverter.ToUInt32(buf, i + 4);
                if (selfPtr < 0x00400000) continue;
                bool ok = true;
                for (int k = 0; k < nlen; k++)
                {
                    byte lo = buf[nameStart + k * 2];
                    byte hi = buf[nameStart + k * 2 + 1];
                    if (hi != 0) { ok = false; break; }
                    bool letter = (lo >= 'A' && lo <= 'Z') || (lo >= 'a' && lo <= 'z');
                    bool digit = lo >= '0' && lo <= '9';
                    if (!letter && !digit) { ok = false; break; }
                }
                if (!ok) continue;
                byte first = buf[nameStart];
                if (!((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z'))) continue;
                return Encoding.Unicode.GetString(buf, nameStart, nlen * 2);
            }
            return null;
        }

        // `[classId u8][0x21][flags u16][ptr u32][0x13 u32][name_len u32][utf16 name]`
        static string ClassNameAt(byte[] buf, int len, int i)
        {
            if (buf[i] < 1 || buf[i] > 20) return null;
            if (buf[i+8] != 0x13 || buf[i+9] != 0 || buf[i+10] != 0 || buf[i+11] != 0) return null;
            int nlen = buf[i+12];
            if (nlen < 3 || nlen > 20 || buf[i+13] != 0 || buf[i+14] != 0 || buf[i+15] != 0) return null;
            if (i + 16 + nlen * 2 > len) return null;
            return Encoding.Unicode.GetString(buf, i + 16, nlen * 2);
        }

        // Walk committed readable regions, invoke callback(buf, read). Stops when
        // callback returns true. Reads in blocks through one small reused buffer; blocks
        // overlap so a struct crossing the edge is still seen whole.
        static void WalkRegions(IntPtr handle, ulong minAddr, ulong maxAddr, Func<byte[], int, bool> cb)
        {
            const int Block = 1024 * 1024, Overlap = 64;
            const long MaxPerRegion = 32L * 1024 * 1024;
            var buf = new byte[Block];
            long addr = (long)minAddr;
            MEMORY_BASIC_INFORMATION mbi;
            int mbiSize = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            while ((ulong)addr < maxAddr)
            {
                if (VirtualQueryEx(handle, new IntPtr(addr), out mbi, mbiSize) == 0) break;
                long start = mbi.BaseAddress.ToInt64(), regionSize = mbi.RegionSize.ToInt64();
                if (regionSize <= 0) break;
                if (mbi.State == MEM_COMMIT && IsReadable(mbi.Protect))
                {
                    long size = Math.Min(regionSize, MaxPerRegion);
                    for (long off = 0; off < size; off += Block - Overlap)
                    {
                        int want = (int)Math.Min(Block, size - off), read;
                        if (ReadProcessMemory(handle, new IntPtr(start + off), buf, want, out read) && read > 32
                            && cb(buf, read)) return;
                        if (off + want >= size) break;
                    }
                }
                addr = start + regionSize;
            }
        }
    }
}
