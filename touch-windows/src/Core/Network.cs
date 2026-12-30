using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>Есть ли у компьютера адрес в сети датчика. Без него Windows не знает, куда слать данные, хотя Wi-Fi подключён.</summary>
    public static class Network
    {
        public sealed class Adapter { public string Name; public bool Wireless; public bool? Automatic; public IPAddress[] Addresses; }

        public static List<Adapter> Adapters()
        {
            var list = new List<Adapter>();
            NetworkInterface[] all;
            try { all = NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { return list; }
            foreach (var n in all)
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var p = n.GetIPProperties(); bool? auto = null;
                    if (OperatingSystem.IsWindows()) auto = p.GetIPv4Properties()?.IsDhcpEnabled;
                    list.Add(new Adapter
                    {
                        Name = n.Name, Wireless = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, Automatic = auto,
                        Addresses = p.UnicastAddresses.Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray()
                    });
                }
                catch (NetworkInformationException) { }   // адаптер без IPv4 или только что отключён
            return list;
        }

        private static bool Same(IPAddress a, IPAddress b) => a.GetAddressBytes().Take(3).SequenceEqual(b.GetAddressBytes().Take(3));

        /// <summary>Свой адрес в сети датчика или null.</summary>
        public static IPAddress Local(string host, IEnumerable<Adapter> adapters = null) =>
            IPAddress.TryParse(host, out var to) ? (adapters ?? Adapters()).OrderByDescending(a => a.Wireless).SelectMany(a => a.Addresses).FirstOrDefault(a => Same(a, to)) : null;

        /// <summary>Сразу после подключения к Wi-Fi адреса ещё нет: ждём.</summary>
        public static async Task Wait(string host, double sec)
        {
            for (var end = DateTime.UtcNow.AddSeconds(sec); Local(host) == null && DateTime.UtcNow < end;) await Task.Delay(500).ConfigureAwait(false);
        }

        /// <summary>Что не так с сетью и что сделать.</summary>
        public static string Explain(string host, List<Adapter> adapters)
        {
            const string net = "EIWISER или EIWISER-<номер>, пароль 88888888";
            if (Local(host, adapters) is IPAddress own)
                return $"Адрес в сети датчика есть ({own}), но датчик не отвечает.\n\n• Закройте на телефоне WiSER Vibe и «Касание», лучше выключите на нём Wi-Fi.\n• Выключите и включите датчик, затем снова подключитесь к его Wi-Fi.\n• Отключите VPN. Рабочая защита компьютера тоже может не пускать в эту сеть.";
            var wifi = adapters.FirstOrDefault(a => a.Wireless);
            if (wifi == null) return $"Wi-Fi на компьютере не подключён.\n\n• Включите датчик.\n• Подключите компьютер к сети {net}.";
            string address = string.Join(", ", wifi.Addresses.Select(a => a.ToString()));
            if (wifi.Automatic == false)
                return $"На Wi-Fi вручную задан адрес {(address == "" ? "не из сети датчика" : address)}, а нужен 192.168.4.x.\n\n• Откройте свойства сети EIWISER, «Параметры IP», «Изменить» и выберите «Автоматически (DHCP)».";
            if (address == "" || wifi.Addresses.All(a => a.ToString().StartsWith("169.254.")))
                return $"Wi-Fi подключён, но датчик не выдал компьютеру адрес{(address == "" ? "" : $" (сейчас {address})")}.\n\n• Отключитесь от EIWISER, выключите и включите датчик, подключитесь снова и подождите 20 секунд.\n• Не помогло: свойства сети EIWISER, «Параметры IP», «Изменить», «Вручную», IPv4: адрес 192.168.4.100, маска 255.255.255.0 (или длина префикса 24), шлюз 192.168.4.1. После работы верните «Автоматически».";
            return $"Компьютер в другой сети Wi-Fi: его адрес {address}, а нужен 192.168.4.x.\n\n• Подключитесь к сети {net}. Windows могла сама вернуться на обычную сеть.";
        }
    }
}
