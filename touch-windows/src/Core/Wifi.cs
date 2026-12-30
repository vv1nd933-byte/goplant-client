using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>
    /// Wi-Fi компьютера на время работы с датчиком: подключиться к его сети, не отвлекаться на поиск других и потом вернуть прежнюю.
    /// Прав администратора не нужно. Если Windows в чём-то отказывает, работаем без этого, отказ виден в журнале.
    /// </summary>
    internal sealed class Wifi : IDisposable
    {
        public const string Prefix = "EIWISER", Password = "88888888";
        private const int AckFrequency = unchecked((int)0x98000017);        // SIO_TCP_SET_ACK_FREQUENCY = _WSAIOW(IOC_VENDOR, 23)
        private const int BackgroundScan = 2, MediaStreaming = 3, CurrentConnection = 7, Connected = 1, ScanComplete = 7;

        private readonly object _lock = new object();
        private readonly Action<string> _log;
        private readonly List<DateTime> _scans = new List<DateTime>();
        private Notify _notify;         // пока Windows держит указатель на неё, сборщик мусора не должен её убрать
        private IntPtr _handle; private Guid _adapter; private string _before;

        public Wifi(Action<string> log) { _log = log; }

        /// <summary>Сколько раз за последнюю минуту Windows искала сети. Каждый поиск на секунды останавливает приём.</summary>
        public int Scans { get { lock (_scans) { _scans.RemoveAll(t => (DateTime.UtcNow - t).TotalSeconds > 60); return _scans.Count; } } }

        public bool Open()
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                int code = WlanOpenHandle(2, IntPtr.Zero, out _, out _handle); if (code != 0) { _handle = IntPtr.Zero; _log("Wi-Fi: нет доступа, код " + code); return false; }
                code = WlanEnumInterfaces(_handle, IntPtr.Zero, out var list); if (code != 0) { _log("Wi-Fi: список адаптеров, код " + code); return false; }
                try
                {
                    // WLAN_INTERFACE_INFO: GUID, 256 символов имени, состояние = 532 байта. Если адаптеров два, нужен тот, что подключён.
                    int count = Marshal.ReadInt32(list); if (count == 0) { _log("Wi-Fi: нет адаптера"); return false; }
                    int at = Math.Max(0, Enumerable.Range(0, count).ToList().FindIndex(i => Marshal.ReadInt32(list + 8 + i * 532 + 528) == Connected));
                    _adapter = Marshal.PtrToStructure<Guid>(list + 8 + at * 532); _log("Wi-Fi: " + Marshal.PtrToStringUni(list + 8 + at * 532 + 16));
                }
                finally { WlanFreeMemory(list); }
                _notify = Heard; code = WlanRegisterNotification(_handle, 8, true, _notify, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); if (code != 0) _log("Wi-Fi: события, код " + code);
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { _log("Wi-Fi: " + ex.Message); _handle = IntPtr.Zero; return false; }
        }

        // WLAN_NOTIFICATION_DATA: источник, код, адаптер…
        private void Heard(IntPtr data, IntPtr context)
        {
            int code = Marshal.ReadInt32(data + 4);
            if (code == ScanComplete) lock (_scans) _scans.Add(DateTime.UtcNow);
            string what = code switch { 3 => "фоновый поиск включён", 4 => "фоновый поиск выключен", 7 => "Windows искала сети", 8 => "поиск сетей не удался", 9 => "подключается", 10 => "подключение закончено", 11 => "попытка не удалась", 20 => "отключается", 21 => "отключён", _ => null };
            if (what != null) _log("Wi-Fi: " + what);
        }

        /// <summary>Имя сети, имя её профиля и сигнал в процентах, или null, если Wi-Fi не подключён.</summary>
        public (string Ssid, string Profile, int Signal)? Now()
        {
            lock (_lock)
            {
                if (_handle == IntPtr.Zero || WlanQueryInterface(_handle, ref _adapter, CurrentConnection, IntPtr.Zero, out int size, out var p, IntPtr.Zero) != 0) return null;
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: состояние, режим, профиль 256 символов, SSID (длина и 32 байта), тип, BSSID, PHY (два числа), качество.
                    if (size < 580 || Marshal.ReadInt32(p) != Connected) return null;
                    return (Ssid(p + 520), Marshal.PtrToStringUni(p + 8), Marshal.ReadInt32(p + 576));
                }
                finally { WlanFreeMemory(p); }
            }
        }

        public static bool IsSensor(string ssid) => ssid != null && ssid.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

        private static string Ssid(IntPtr p) { var b = new byte[Math.Clamp(Marshal.ReadInt32(p), 0, 32)]; Marshal.Copy(p + 4, b, 0, b.Length); return Encoding.UTF8.GetString(b); }

        // Самая сильная сеть датчика из видимых.
        private (string Ssid, string Profile)? Find()
        {
            lock (_lock)
            {
                if (_handle == IntPtr.Zero) return null;
                int code = WlanGetAvailableNetworkList(_handle, ref _adapter, 0, IntPtr.Zero, out var list); if (code != 0) { _log("Wi-Fi: список сетей, код " + code); return null; }
                try
                {
                    // WLAN_AVAILABLE_NETWORK, 628 байт: профиль 256 символов, SSID с 512-го байта, качество с 604-го.
                    var all = Enumerable.Range(0, Marshal.ReadInt32(list)).Select(i => list + 8 + i * 628).Select(p => (Ssid: Ssid(p + 512), Profile: Marshal.PtrToStringUni(p), Signal: Marshal.ReadInt32(p + 604))).ToArray();
                    var best = all.Where(n => IsSensor(n.Ssid)).OrderByDescending(n => n.Signal).ThenByDescending(n => n.Profile.Length).FirstOrDefault();
                    return best.Ssid == null ? null : (best.Ssid, best.Profile);
                }
                finally { WlanFreeMemory(list); }
            }
        }

        /// <summary>Перейти в сеть датчика. Прежняя сеть запоминается.</summary>
        public async Task Join()
        {
            var now = Now(); if (_handle == IntPtr.Zero || now != null && IsSensor(now.Value.Ssid)) return;
            var net = Find();
            for (int i = 0; net == null && i < 3; i++)
            {
                lock (_lock) { if (_handle == IntPtr.Zero) return; WlanScan(_handle, ref _adapter, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); }
                await Task.Delay(4000).ConfigureAwait(false); net = Find();
            }
            if (net == null) { _log("Wi-Fi: сеть датчика не видна"); return; }
            lock (_lock)
            {
                if (_handle == IntPtr.Zero) return;
                string profile = net.Value.Profile;
                if (profile.Length == 0)
                {
                    int made = WlanSetProfile(_handle, ref _adapter, 2, ProfileXml(profile = net.Value.Ssid), null, true, IntPtr.Zero, out int reason);
                    if (made != 0) { _log($"Wi-Fi: не удалось запомнить сеть, код {made}, причина {reason}"); return; }
                }
                if (now != null) _before ??= now.Value.Profile;
                int code = Connect(profile); _log($"Wi-Fi: перехожу в {net.Value.Ssid}{(code == 0 ? "" : ", код " + code)}");
            }
            for (int i = 0; i < 20 && !IsSensor(Now()?.Ssid); i++) await Task.Delay(500).ConfigureAwait(false);
        }

        internal static string ProfileXml(string ssid)
        {
            string name = System.Security.SecurityElement.Escape(ssid), hex = Convert.ToHexString(Encoding.UTF8.GetBytes(ssid));
            return $"<?xml version=\"1.0\"?><WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>{name}</name><SSIDConfig><SSID><hex>{hex}</hex><name>{name}</name></SSID></SSIDConfig>" +
                "<connectionType>ESS</connectionType><connectionMode>manual</connectionMode><MSM><security><authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>" +
                $"<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{Password}</keyMaterial></sharedKey></security></MSM></WLANProfile>";
        }

        private int Connect(string profile)
        {
            var p = new ConnectionParameters { Profile = profile, BssType = 1 };
            return WlanConnect(_handle, ref _adapter, ref p, IntPtr.Zero);
        }

        /// <summary>Не искать другие сети, пока идёт приём. Действует до отключения от сети, поэтому нужно после каждого подключения.</summary>
        public void Steady()
        {
            lock (_lock)
            {
                if (_handle == IntPtr.Zero) return;
                string Set(int what, int on) { int code = WlanSetInterface(_handle, ref _adapter, what, 4, ref on, IntPtr.Zero); return code == 0 ? "да" : "нет, код " + code; }
                _log($"Wi-Fi: без фонового поиска сетей: {Set(BackgroundScan, 0)}, потоковый режим: {Set(MediaStreaming, 1)}");
            }
        }

        /// <summary>Подтверждать каждый пакет сразу. Иначе датчик с маленьким буфером ждёт подтверждения до 0,2 с и не успевает передать сигнал.</summary>
        public static string QuickAck(Socket s)
        {
            if (!OperatingSystem.IsWindows()) return "не Windows";
            // Не Socket.IOControl: после отказа .NET считает соединение закрытым, хотя оно цело.
            int on = 1; return WSAIoctl(s.SafeHandle, AckFrequency, ref on, 4, IntPtr.Zero, 0, out _, IntPtr.Zero, IntPtr.Zero) == 0 ? "да" : "нет, код " + Marshal.GetLastWin32Error();
        }

        /// <summary>Не возвращать прежнюю сеть: человек сам выбрал другую.</summary>
        public void Forget() { lock (_lock) _before = null; }

        /// <summary>Вернуть прежнюю сеть, если переходили сами, и прежние настройки поиска.</summary>
        public void Dispose()
        {
            IntPtr handle;
            lock (_lock)
            {
                if (_handle == IntPtr.Zero) return;
                if (!string.IsNullOrEmpty(_before)) { int code = Connect(_before); _log("Wi-Fi: возвращаю прежнюю сеть" + (code == 0 ? "" : ", код " + code)); }
                handle = _handle; _handle = IntPtr.Zero;
            }
            WlanCloseHandle(handle, IntPtr.Zero);       // вне замка: ждёт, пока закончится Heard
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ConnectionParameters { public int Mode; [MarshalAs(UnmanagedType.LPWStr)] public string Profile; public IntPtr Ssid, Bssids; public int BssType, Flags; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void Notify(IntPtr data, IntPtr context);

        [DllImport("ws2_32.dll", SetLastError = true)] private static extern int WSAIoctl(SafeSocketHandle socket, int code, ref int data, int size, IntPtr result, int resultSize, out int returned, IntPtr overlapped, IntPtr routine);
        [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
        [DllImport("wlanapi.dll")] private static extern int WlanSetInterface(IntPtr handle, ref Guid adapter, int code, int size, ref int data, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid adapter, int code, IntPtr reserved, out int size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll")] private static extern int WlanGetAvailableNetworkList(IntPtr handle, ref Guid adapter, int flags, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern int WlanScan(IntPtr handle, ref Guid adapter, IntPtr ssid, IntPtr ie, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanConnect(IntPtr handle, ref Guid adapter, ref ConnectionParameters parameters, IntPtr reserved);
        [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern int WlanSetProfile(IntPtr handle, ref Guid adapter, int flags, string xml, string security, bool overwrite, IntPtr reserved, out int reason);
        [DllImport("wlanapi.dll")] private static extern int WlanRegisterNotification(IntPtr handle, int source, bool ignoreSame, Notify callback, IntPtr context, IntPtr reserved, IntPtr previous);
    }
}
