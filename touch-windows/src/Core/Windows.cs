using System;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Kasanie
{
    /// <summary>Настройки Windows на время приёма. Прав администратора не нужно; если что-то не поддерживается, работаем без этого.</summary>
    internal sealed class SteadyWifi : IDisposable
    {
        // SIO_TCP_SET_ACK_FREQUENCY = _WSAIOW(IOC_VENDOR, 23)
        private const int AckFrequency = unchecked((int)0x98000017);
        private const int MediaStreaming = 3;       // wlan_intf_opcode_media_streaming_mode
        private IntPtr _handle;

        /// <summary>Подтверждать каждый пакет сразу. Иначе датчик с маленьким буфером ждёт подтверждения до 0,2 с и не успевает передать сигнал.</summary>
        public static string QuickAck(Socket s)
        {
            if (!OperatingSystem.IsWindows()) return "не Windows";
            // Не Socket.IOControl: после отказа .NET считает соединение закрытым, хотя оно цело.
            int on = 1; return WSAIoctl(s.SafeHandle, AckFrequency, ref on, 4, IntPtr.Zero, 0, out _, IntPtr.Zero, IntPtr.Zero) == 0 ? "да" : "нет, код " + Marshal.GetLastWin32Error();
        }

        /// <summary>Потоковый режим Wi-Fi: Windows реже отвлекается на поиск других сетей.</summary>
        public string Begin()
        {
            if (!OperatingSystem.IsWindows()) return "не Windows";
            try
            {
                int code = WlanOpenHandle(2, IntPtr.Zero, out _, out _handle); if (code != 0) return "нет, код " + code;
                return Set(1);
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { return "нет, " + ex.Message; }
        }

        private string Set(int on)
        {
            int code = WlanEnumInterfaces(_handle, IntPtr.Zero, out var list); if (code != 0) return "нет, код " + code;
            string result = "нет адаптера";
            try
            {
                int count = Marshal.ReadInt32(list);
                for (int i = 0; i < count; i++)     // WLAN_INTERFACE_INFO: GUID, 256 символов имени, состояние = 532 байта
                {
                    var id = Marshal.PtrToStructure<Guid>(list + 8 + i * 532);
                    code = WlanSetInterface(_handle, ref id, MediaStreaming, 4, ref on, IntPtr.Zero); result = code == 0 ? "да" : "нет, код " + code;
                }
            }
            finally { WlanFreeMemory(list); }
            return result;
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            Set(0); WlanCloseHandle(_handle, IntPtr.Zero); _handle = IntPtr.Zero;
        }

        [DllImport("ws2_32.dll", SetLastError = true)] private static extern int WSAIoctl(SafeSocketHandle socket, int code, ref int data, int size, IntPtr result, int resultSize, out int returned, IntPtr overlapped, IntPtr routine);
        [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
        [DllImport("wlanapi.dll")] private static extern int WlanSetInterface(IntPtr handle, ref Guid adapter, int code, int size, ref int data, IntPtr reserved);
    }
}
