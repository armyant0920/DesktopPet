using System.Net;
using System.Runtime.InteropServices;
using DesktopPet.Core.Features.Memory;

namespace DesktopPet.App.Platform;

/// <summary>
/// 哪個行程在聽哪個連接埠（和 <c>netstat -ano</c> 的 LISTENING、UDP 同一份資料）：
/// TCP 等待連線的、UDP 綁定的，IPv4 與 IPv6。只讀，不需要系統管理員權限。
/// </summary>
internal static class PortTable
{
    private const int AF_INET = 2, AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_LISTENER = 3, UDP_TABLE_OWNER_PID = 1;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    /// <summary>pid → 在聽的連接埠（依連接埠排序、不重複）。</summary>
    public static Dictionary<int, IReadOnlyList<PortUse>> Listening()
    {
        var map = new Dictionary<int, List<PortUse>>();
        void Add(int pid, PortUse u)
        {
            if (!map.TryGetValue(pid, out var list)) map[pid] = list = new List<PortUse>();
            if (!list.Contains(u)) list.Add(u);
        }
        try
        {
            // MIB_TCPROW_OWNER_PID：state, localAddr, localPort, remoteAddr, remotePort, pid（各 4 位元組）
            Read(true, AF_INET, 24, (row) => Add(Marshal.ReadInt32(row, 20), new PortUse("TCP", Port(row, 8), V4(row, 4))));
            // MIB_TCP6ROW_OWNER_PID：localAddr[16], scope, localPort, remoteAddr[16], scope, remotePort, state, pid
            Read(true, AF_INET6, 56, (row) => Add(Marshal.ReadInt32(row, 52), new PortUse("TCP", Port(row, 20), V6(row, 0))));
            // MIB_UDPROW_OWNER_PID：localAddr, localPort, pid
            Read(false, AF_INET, 12, (row) => Add(Marshal.ReadInt32(row, 8), new PortUse("UDP", Port(row, 4), V4(row, 0))));
            // MIB_UDP6ROW_OWNER_PID：localAddr[16], scope, localPort, pid
            Read(false, AF_INET6, 28, (row) => Add(Marshal.ReadInt32(row, 24), new PortUse("UDP", Port(row, 20), V6(row, 0))));
        }
        catch (Exception ex) { Log.Warn("讀取連接埠失敗：" + ex.Message); }
        return map.ToDictionary(kv => kv.Key,
            kv => (IReadOnlyList<PortUse>)kv.Value.OrderBy(u => u.Port).ThenBy(u => u.Protocol).ToList());
    }

    private static void Read(bool tcp, int af, int rowSize, Action<IntPtr> row)
    {
        int size = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var buf = size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
            try
            {
                uint r = tcp
                    ? GetExtendedTcpTable(buf, ref size, false, af, TCP_TABLE_OWNER_PID_LISTENER, 0)
                    : GetExtendedUdpTable(buf, ref size, false, af, UDP_TABLE_OWNER_PID, 0);
                if (r == 122) continue; // ERROR_INSUFFICIENT_BUFFER：size 已經更新，再試一次
                if (r != 0 || buf == IntPtr.Zero) return;
                int count = Marshal.ReadInt32(buf);
                // 表頭是 dwNumEntries（4 位元組）；IPv6 的列裡有 16 位元組的位址，但對齊還是 4
                for (int i = 0; i < count && 4 + (i + 1) * rowSize <= size; i++)
                    row(buf + 4 + i * rowSize);
                return;
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }
    }

    /// <summary>連接埠是網路位元組順序，放在 DWORD 的低 16 位元。</summary>
    private static int Port(IntPtr row, int offset)
    {
        int v = Marshal.ReadInt32(row, offset);
        return ((v & 0xFF) << 8) | ((v >> 8) & 0xFF);
    }

    private static string V4(IntPtr row, int offset)
        => new IPAddress((uint)Marshal.ReadInt32(row, offset)).ToString();

    private static string V6(IntPtr row, int offset)
    {
        var bytes = new byte[16];
        Marshal.Copy(row + offset, bytes, 0, 16);
        return new IPAddress(bytes).ToString();
    }
}
