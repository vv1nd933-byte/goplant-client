using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Kasanie;

internal static class Program
{
    private static async Task<int> Main(string[] a)
    {
        if (a.Length > 0) { Spectra(a[0], int.Parse(a[1])); return 0; }
        Addresses(); Speed(); Noises(); await Task.WhenAll(Flow(), SlowFlow(), ReturnFlow()); Console.WriteLine("OK"); return 0;
    }

    // Для compare.js: файл int16, три оси подряд. Строка на результат: уровень, оси, огибающая, сравнение с первым результатом, линии.
    private static void Spectra(string file, int rate)
    {
        var all = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(file)).ToArray(); int n = all.Length / 3; var an = new Analyzer(rate, .00046); Reference first = null;
        for (int i = 0; i < n; i += 256)
            an.Push(Enumerable.Range(0, 3).Select(k => all.AsSpan(k * n + i, Math.Min(256, n - i)).ToArray()).ToArray(), s =>
            {
                first ??= new Reference(s); var row = new[] { s.VelocityRms }.Concat(s.Axes).Append(s.EnvelopePeak).Concat(first.Compare(s).SelectMany(r => new[] { r.Ratio, r.Line })).Concat(s.Velocity).Concat(s.EnvelopeLines);
                Console.WriteLine(string.Join(" ", row.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
            });
    }

    private static void Addresses()
    {
        static List<Network.Adapter> Wifi(bool auto, params string[] a) => new List<Network.Adapter> { new Network.Adapter { Name = "Ethernet", Addresses = new[] { System.Net.IPAddress.Parse("10.0.0.5") } }, new Network.Adapter { Name = "Wi-Fi", Wireless = true, Automatic = auto, Addresses = a.Select(System.Net.IPAddress.Parse).ToArray() } };
        string Say(List<Network.Adapter> a) => Network.Explain(Protocol.DefaultHost, a);
        Is(Network.Local(Protocol.DefaultHost, Wifi(true, "192.168.4.2"))?.ToString() == "192.168.4.2" && Network.Local(Protocol.DefaultHost, Wifi(true, "192.168.1.7")) == null, "свой адрес");
        Is(Say(Wifi(true)).Contains("не выдал") && Say(Wifi(true, "169.254.7.7")).Contains("169.254.7.7"), "нет адреса");
        Is(Say(Wifi(false, "10.1.1.1")).StartsWith("На Wi-Fi вручную"), "адрес вручную"); Is(Say(Wifi(true, "192.168.1.7")).StartsWith("Компьютер в другой"), "другая сеть");
        Is(Say(Wifi(true, "192.168.4.2")).StartsWith("Адрес в сети датчика есть"), "адрес есть"); Is(Say(Wifi(true).Take(1).ToList()).StartsWith("Wi-Fi на компьютере не"), "без Wi-Fi");
        Network.Adapters();
    }

    // 50 Гц, 5 мм/с СКЗ по одной оси: спектр и общий уровень должны показать то же самое.
    private static void Speed()
    {
        foreach (int rate in new[] { 24000, 48000 })
        {
            const double g = .00046; double a = 5 * Math.Sqrt(2) * 2 * Math.PI * 50 / 9806.65 / g; Spectra last = null; var an = new Analyzer(rate, g);
            var x = Enumerable.Range(0, rate * 6).Select(i => (short)Math.Round(1000 + a * Math.Sin(2 * Math.PI * 50 * i / rate))).ToArray(); var no = new short[x.Length];
            an.Push(new[] { no, x, no }, s => last = s); int top = Array.IndexOf(last.Velocity, last.Velocity.Max());
            Is(Math.Abs(last.VelocityRms - 5) < .1 && Math.Abs(top * an.LineHz - 50) < an.LineHz && last.Velocity[top] > 4.2 && last.Velocity[top] < 5.1, $"мм/с на {rate}: {last.VelocityRms} {last.Velocity[top]}");
        }
    }

    private static void Is(bool ok, string what) { if (!ok) throw new Exception("не прошло: " + what); }
    private static async Task Until(Func<bool> f, double sec, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(sec);
        while (!f()) { Is(DateTime.UtcNow < end, what); await Task.Delay(20); }
    }

    // Придуманный шум насоса: «до» записано по одному спектру на 6-й секунде. Ровный шум не должен давать зон, выросший должен.
    private static (Zone Zone, double Worst, double Delay) Pump(int seed, double from = 1e9, double hum = 1, double noise = 1, bool knock = false)
    {
        const int rate = 24000, n = 240; const double rpm = 450; var rnd = new Random(seed); double R() => rnd.NextDouble() * 2 - 1;
        var live = new Live(rate, .00046, false); var worst = Zone.None; double ratio = 0, delay = double.NaN;
        for (int i = 0; i < 9000; i++)
        {
            var c = Enumerable.Range(0, 4).Select(_ => new short[n]).ToArray(); double now = i * .01;
            for (int j = 0; j < n; j++)
            {
                double t = now + j / (double)rate, grown = t > from ? hum : 1, turn = 2 * Math.PI * t * rpm * (1 + .003 * Math.Sin(t / 7)) / 60, a = 400 * (1 + .1 * Math.Sin(turn)) * (t > from ? noise : 1);
                double k = knock && t > 10 && t % 5 < .05 ? 8000 * Math.Exp(-(t % 5) / .01) * R() : 0;
                for (int x = 0; x < 3; x++) c[x][j] = (short)(R() * a + k + grown * 44 * (Math.Sin(turn) + 3 * Math.Sin(5 * turn)));
            }
            live.Push(c, .00046);
            if (i == 600) live.Before = new Before { At = DateTime.Now, Spectra = live.Spectra };
            if (live.Ratios is { } r) ratio = Math.Max(ratio, r.Max(x => x.Ratio));
            if (live.Zone > worst) { worst = live.Zone; if (double.IsNaN(delay)) delay = now - from; }
        }
        return (worst, ratio, delay);
    }

    private static void Noises()
    {
        void Calm(string what, (Zone Zone, double Worst, double) r) { Console.WriteLine($"{what}: до ×{r.Worst:0.00}"); Is(r.Zone == Zone.None, what + ": " + r.Zone); }
        void Grown(string what, (Zone Zone, double Worst, double Delay) r) { Console.WriteLine($"{what}: ×{r.Worst:0.0} через {r.Delay:0.0} с"); Is(r.Zone != Zone.None && r.Delay > 0 && r.Delay < 6, what); }
        Parallel.Invoke(() => Calm("ровный шум", Pump(1)), () => Calm("ровный шум 2", Pump(2)), () => Calm("стуки", Pump(3, knock: true)), () => Grown("вибрация ×2,5", Pump(4, 40, 2.5)), () => Grown("шум ×2,5", Pump(5, 40, 1, 2.5)));
    }

    private static async Task Flow()
    {
        using var emu = new Emulator(); using var link = new Link("127.0.0.1", emu.Port); string folder = Path.Combine(Path.GetTempPath(), "do-" + Guid.NewGuid());
        await link.Open(); Is(link.Rate == 24000 && link.Serial == 123456, "рукопожатие"); var s = new Live(link.Rate, .00046, false);
        link.Samples += s.Push; link.Gap += s.Lose; link.Start();
        await Until(() => emu.LastStart != null, 2, "старт"); Is(emu.LastStart.SequenceEqual(new byte[] { 5, 2, 1, 0 }), "команда старта");
        await Until(() => s.Spectra != null, 2.2, "первый спектр сразу"); await Task.Delay(4500);
        int turn = (int)Math.Round(7.5 / s.LineHz); Is(s.Spectra.Velocity.Skip(turn - 1).Take(3).Max() is > 2.3 and < 3.4, "оборотная 3 мм/с"); Is(Math.Abs(Math.Sqrt(s.Spectra.Axes.Sum(a => a * a)) - s.Spectra.VelocityRms) < 1e-9, "оси");
        var all = new Befores(folder); all.Add("Насос 1", s.Spectra); var again = new Befores(folder); Is(again.All.Count == 1 && again.All[0].Name == "Насос 1" && again.All[0].Spectra.Velocity.SequenceEqual(s.Spectra.Velocity) || again.All[0].Spectra.Velocity.SequenceEqual(all.All[0].Spectra.Velocity), "«до» с диска");
        File.WriteAllText(Path.Combine(folder, "x.json"), "{"); Is(new Befores(folder).All.Count == 1, "испорченный файл");
        s.Before = again.All[0]; Is(s.Ratios != null && s.Ratios.All(r => r.Ratio < 1.7), "сравнение сразу"); await Task.Delay(5000); Is(s.Zone == Zone.None, "без изменений: " + s.Exceeded);
        emu.Now = Emulator.Sound.Worse; await Until(() => s.Zone != Zone.None, 6, "рост виден"); Is(s.Exceeded.Contains("раза больше"), s.Exceeded); await Until(() => s.Ratios[3].Ratio > 1.3, 5, "общий уровень");
        var m = new MemoryStream(); s.Save(m); using var zip = new ZipArchive(m); Is(string.Join(",", zip.Entries.Select(e => e.Name.Split(' ')[0])) == "zapis,info.csv,spektr.csv", "архив");
        var b = new MemoryStream(); zip.Entries[0].Open().CopyTo(b); var h = b.ToArray(); double sec = (h.Length - 34) / 8.0 / 24000;
        Is(h[0] == 102 && BitConverter.ToUInt16(h, 2) == 4 && BitConverter.ToInt32(h, 4) == 24000 && Math.Abs(BitConverter.ToSingle(h, 8) - .046) < 1e-4 && BitConverter.ToSingle(h, 12) == 100 && BitConverter.ToInt16(h, 32) == -100 && sec > 11 && sec < 61, "заголовок .anl");
        Is(zip.Entries[0].Name.Contains(Live.Stamp(DateTime.UnixEpoch.AddSeconds(BitConverter.ToDouble(h, 18)))), "время записи");
        emu.Now = Emulator.Sound.Run; await Until(() => s.Zone == Zone.None, 12, "вернулось"); s.Before = null; Is(s.Ratios == null && s.Zone == Zone.None, "без сравнения");
        again.Remove(again.All[0]); Is(Directory.GetFiles(folder).Length == 1, "удалено"); Directory.Delete(folder, true);
    }

    // Плохая связь, как в журнале с настоящего датчика: замирает и догоняет, постоянно отстаёт, рвётся.
    private static async Task SlowFlow()
    {
        using var emu = new Emulator { Speed = 2 }; using var link = new Link("127.0.0.1", emu.Port);
        await link.Open(); var s = new Live(link.Rate, .00046, false); int gaps = 0; var log = new List<string>();
        link.Samples += s.Push; link.Gap += s.Lose; link.Gap += () => gaps++; link.Log += t => { lock (log) log.Add(t); }; link.Start();
        await Until(() => s.Spectra != null, 4, "спектр"); await Task.Delay(4000);
        emu.Stall(6); await Until(() => link.LagSec > 5, 7, "отставание видно"); await Until(() => link.LagSec < .3, 10, "догнал сам"); lock (log) Is(gaps == 0, "очередь не выброшена: " + string.Join("\n", log));
        emu.Speed = .5; await Until(() => gaps == 1, 25, "приём заново"); Is(!link.Waiting, "соединение цело"); emu.Speed = 2; await Until(() => link.LagSec < .5, 3, "отставание сброшено");
        lock (log) { Is(!log.Any(t => t.StartsWith("связь пропала")), "журнал"); Console.WriteLine(log.First(t => t.StartsWith("приём заново"))); }
        emu.Drop(); await Until(() => link.Waiting, 2, "обрыв замечен"); await Until(() => !link.Waiting && !link.Silent, 5, "связь восстановлена"); Is(gaps == 2, "обрыв");
    }

    // Датчик пропал надолго и вернулся: программа не сдаётся.
    private static async Task ReturnFlow()
    {
        var emu = new Emulator(); int port = emu.Port; using var link = new Link("127.0.0.1", port); await link.Open(); var s = new Live(link.Rate, .00046, false); string lost = null;
        link.Samples += s.Push; link.Gap += s.Lose; link.Lost += t => lost = t; link.Start(); await Until(() => s.Spectra != null, 4, "спектр");
        emu.Dispose(); await Until(() => link.Waiting, 12, "пропажа замечена"); await Task.Delay(20000); Is(lost == null && link.Waiting, "ждёт"); var old = s.Spectra; Is(old != null, "прежний спектр остаётся");
        using var next = new Emulator(port); await Until(() => !link.Waiting && s.Spectra != old, 16, "датчик вернулся");
    }
}
