using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Kasanie;

internal static class Program
{
    private static async Task<int> Main(string[] a)
    {
        if (a.Length > 0) { States(a[0], int.Parse(a[1])); return 0; }
        Addresses(); Speed(); Noises(); await Task.WhenAll(Flow(), RunFlow(), SlowFlow()); Console.WriteLine("OK"); return 0;
    }

    // Для compare.js: файл int16, три оси подряд; первые 5 с тишина, следующие 20 с вращение, дальше контроль.
    private static void States(string file, int rate)
    {
        var all = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(file)).ToArray(); int n = all.Length / 3;
        List<double[]> Run(int from, int to)
        {
            var res = new List<double[]>(); var l = new Levels(rate, .00046);
            for (int i = from; i < to; i += 256) { int m = Math.Min(256, to - i), s = i; l.Push(Enumerable.Range(0, 3).Select(k => all.AsSpan(k * n + s, m).ToArray()).ToArray(), res.Add); }
            return res;
        }
        var c = new Contact(new Background(Run(0, 5 * rate), Run(5 * rate, 25 * rate)));
        foreach (var l in Run(25 * rate, n)) Console.WriteLine(c.Push(l).ToString().ToLowerInvariant() + " " + c.Over.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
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

    // Придуманный шум работающего насоса. from: когда началось касание, duty: часть оборота, db: насколько громче,
    // err: ошибка введённых оборотов, own: своё биение насоса, drift: дБ, stop: насос остановлен.
    private static (Heard[] States, double Delay, Zone Zone) Pump(double rpm, double sec, double from = 1e9, double duty = 0, double db = 0, double err = 0, double own = .1, double drift = 0, bool knock = false, double stop = 1e9)
    {
        const int rate = 24000, n = 240; var rnd = new Random(1); double R() => rnd.NextDouble() * 2 - 1;
        var levels = new Levels(rate, .00046, Detector.Fine); var track = new Track(rpm * (1 + err)); var first = new List<Track.Result>(); Running run = null;
        var analyzer = new Analyzer(rate, .00046); var usual = new List<Spectra>(); Reference reference = null; var trigger = new Trigger(); var zone = Zone.None; double[] yellow = { 2, 2, 2 }, red = { 3, 3, 3 };
        var states = new List<Heard>(); double hit = double.NaN, now = 0;
        for (int i = 0; i < sec * 100; i++)
        {
            var c = new[] { new short[n], new short[n], new short[n] }; now = i * .01;
            for (int j = 0; j < n; j++)
            {
                double t = now + j / (double)rate, turn = t * rpm / 60 % 1, swell = Math.Pow(10, drift * Math.Sin(t / 9) / 20);
                double a = 400 * (t > stop ? .03 : 1) * (1 + own * Math.Sin(2 * Math.PI * turn)) * swell, more = t > from && turn < duty ? a * Math.Sqrt(Math.Pow(10, db / 10) - 1) : 0;
                double k = knock && t > 44 && t % .8 < .05 ? 8000 * Math.Exp(-(t % .8) / .01) * R() : 0;
                foreach (var x in c) x[j] = (short)(R() * a + R() * more + k);
            }
            analyzer.Push(c, s =>
            {
                if (now < 40) usual.Add(s); else { reference ??= new Reference(usual); trigger.Push(reference.Compare(s), yellow, red); if (trigger.Zone > zone) zone = trigger.Zone; }
            });
            levels.Push(c, l =>
            {
                if (run == null) { var r = track.Push(l); if (r != null) first.Add(r); if (now >= 40) run = new Running(new Usual(first), track); }
                else if (run.Push(l)) { states.Add(run.State.Value); if (run.State == Heard.Touch && double.IsNaN(hit)) hit = now - from; }
            });
        }
        return (states.Distinct().OrderBy(x => x).ToArray(), hit, zone);
    }

    private static void Noises()
    {
        void Only(string what, (Heard[] States, double, Zone Zone) r, params Heard[] want) => Is(r.States.SequenceEqual(want) && (r.Zone == Zone.None || what == "стуки"), what + ": " + r.Zone + " " + string.Join(",", r.States));
        void Touch(string what, (Heard[], double Delay, Zone Zone) r) { Is(r.Delay > 0 && r.Delay < 6 && r.Zone != Zone.None, $"касание {what}: {r.Delay}"); Console.WriteLine($"касание на ходу, {what}: через {r.Delay:0.0} с"); }
        Parallel.Invoke(
            () => Only("ровный шум, 250", Pump(250, 90), Heard.Clean), () => Only("ровный шум, 1000", Pump(1000, 90), Heard.Clean),
            () => Only("шум плывёт", Pump(450, 120, drift: 1), Heard.Clean), () => Only("стуки", Pump(450, 90, knock: true), Heard.Clean),
            () => Only("своё биение", Pump(450, 90, own: .3), Heard.Clean), () => Only("расход", Pump(450, 62, 50, 1, 3), Heard.Clean, Heard.Louder),
            () => Only("остановка", Pump(450, 62, stop: 50), Heard.Clean, Heard.Quieter),
            () => Touch("250 об/мин, 0,2 оборота, 3 дБ", Pump(250, 60, 50, .2, 3)), () => Touch("250 об/мин, 0,1 оборота, 4 дБ", Pump(250, 60, 50, .1, 4)),
            () => Touch("450 об/мин, 0,2 оборота, 2 дБ, обороты введены с ошибкой 2 %", Pump(450, 60, 50, .2, 2, .02)), () => Touch("450 об/мин, 0,4 оборота, 1,5 дБ", Pump(450, 60, 50, .4, 1.5)),
            () => Touch("450 об/мин, 0,2 оборота, 3 дБ, со стуками", Pump(450, 60, 50, .2, 3, knock: true)), () => Touch("450 об/мин, 0,2 оборота, 3 дБ, со своим биением", Pump(450, 60, 50, .2, 3, own: .3)),
            () => Touch("1000 об/мин, 0,2 оборота, 3 дБ", Pump(1000, 60, 50, .2, 3, -.02)), () => Touch("весь круг, 9 дБ", Pump(450, 60, 50, 1, 9)));
    }

    private static async Task RunFlow()
    {
        using var emu = new Emulator { Now = Emulator.Sound.Run }; using var link = new Link("127.0.0.1", emu.Port);
        await link.Open(); var s = new Session(link.Rate, .00046, false);
        link.Samples += s.Push; link.Gap += s.Lose; link.Start();
        s.Setup(true, 0); s.Next(); Is(s.Stage == Stage.Off && s.View().Title == "Обороты?", "без оборотов");
        s.Setup(true, 450); Is(s.Ready, "кнопка сразу доступна"); s.Next(); Is(s.Stage == Stage.Off && !s.Ready && s.ButtonText.StartsWith("Зафиксируется через"), "нажата заранее");
        await Until(() => s.Spectra != null, 6, "живой спектр"); int turn = (int)Math.Round(7.5 / s.LineHz); Is(s.Spectra.Velocity.Skip(turn - 1).Take(3).Max() is > 2.3 and < 3.4, "оборотная 3 мм/с");
        // Новые обороты не должны начинать набор сначала, а нажатие при прежних уже не в счёт.
        await Task.Delay(15000); s.Setup(true, 45); Is(s.Ready, "новые обороты отменяют нажатие"); var w = System.Diagnostics.Stopwatch.StartNew(); s.Setup(true, 450); Console.WriteLine($"пересчёт под обороты {w.ElapsedMilliseconds} мс"); s.Next();
        await Until(() => s.Stage == Stage.Watch, 24, "уровень зафиксирован сам"); Is(s.Reference != null, "исходный спектр");
        await Until(() => s.State == Heard.Clean, 6, "контроль на ходу"); emu.Knock(); await Task.Delay(4500); Is(s.State == Heard.Clean && s.Zone == Zone.None, "стук на ходу: " + s.State + " " + s.Zone);
        emu.Now = Emulator.Sound.RunRub; var t0 = DateTime.UtcNow; await Until(() => s.State == Heard.Touch, 6, "касание на ходу");
        Console.WriteLine($"касание на ходу через {(DateTime.UtcNow - t0).TotalSeconds:0.0} с");
        s.Next(); await Task.Delay(6500); s.Next(); Is(s.View().Title == "ЗАДЕВАЕТ", "проверка с касанием на ходу");
        emu.Now = Emulator.Sound.Run; await Task.Delay(300); s.Next(); s.Next(); await Task.Delay(8000); s.Next(); Is(s.View().Text.StartsWith("Слишком коротко"), "короткая проверка на ходу");
        s.Next(); s.Next(); await Task.Delay(19800); s.Next(); Is(s.View().Title == "ЧИСТО", "чистая проверка на ходу: " + s.View());
        emu.Now = Emulator.Sound.RunLoud; s.Next(); s.Next(); await Task.Delay(19800); s.Next(); Is(s.View().Text.StartsWith("Шум не такой"), "проверка при другом шуме: " + s.View());
        s.SetLimits(new[] { 1.2, 1.2, 1.2 }, new[] { 9d, 9, 9 }); s.Next(); await Until(() => s.Zone == Zone.Yellow && s.State != Heard.Touch, 6, "жёлтая зона"); Is(s.View().Title == "ЖЁЛТАЯ ЗОНА" && s.View().Text.Contains("×1,"), "жёлтая зона: " + s.View());
        s.SetLimits(new[] { 1.2, 1.2, 1.2 }, new[] { 1.3, 1.3, 1.3 }); await Until(() => s.Zone == Zone.Red, 3, "красная зона"); Is(s.View().Title == "КРАСНАЯ ЗОНА", "красная зона: " + s.View());
        s.SetLimits(new[] { 2d, 2, 2 }, new[] { 3d, 3, 3 });
        emu.Now = Emulator.Sound.Quiet; await Until(() => s.State == Heard.Quieter && s.Zone == Zone.None, 7, "насос остановлен");
        var m = new MemoryStream(); s.Save(m); using var zip = new ZipArchive(m); using var info = new StreamReader(zip.GetEntry("info.csv").Open());
        Is(info.ReadToEnd().Contains("Порог биения"), "info.csv на ходу"); Is(zip.GetEntry("spektr.csv") != null, "spektr.csv");
        s.Setup(false, 450); Is(s.Stage == Stage.Off && s.State == null, "смена режима"); s.Next(); Is(s.Stage == Stage.Quiet, "после смены режима");
    }

    // Плохая связь, как в журнале с настоящего датчика: замирает и догоняет, постоянно отстаёт, рвётся.
    private static async Task SlowFlow()
    {
        using var emu = new Emulator { Now = Emulator.Sound.Run, Speed = 2 }; using var link = new Link("127.0.0.1", emu.Port);
        await link.Open(); var s = new Session(link.Rate, .00046, false); string lost = null; int gaps = 0; var log = new List<string>();
        link.Samples += s.Push; link.Gap += s.Lose; link.Gap += () => gaps++; link.Lost += t => lost = t; link.Log += t => { lock (log) log.Add(t); };
        s.Setup(true, 450); link.Urgent = true; link.Start();
        await Until(() => s.Spectra != null, 6, "спектр"); await Task.Delay(4000);
        emu.Stall(4); await Until(() => link.LagSec > 3, 5, "отставание видно"); await Until(() => link.LagSec < .3, 8, "догнал сам"); Is(gaps == 0, "очередь не выброшена: " + string.Join("\n", log));
        emu.Speed = .7; await Until(() => gaps == 1, 15, "приём заново"); Is(!link.Waiting && lost == null, "соединение цело"); emu.Speed = 2; await Until(() => link.LagSec < .5, 2, "отставание сброшено");
        lock (log) { Is(log.Any(t => t.StartsWith("приём заново")) && !log.Any(t => t.StartsWith("связь пропала")), "журнал"); Console.WriteLine(log.First(t => t.StartsWith("приём заново"))); }
        emu.Drop(); await Until(() => link.Waiting, 2, "обрыв замечен"); await Until(() => !link.Waiting && !link.Silent, 5, "связь восстановлена"); Is(lost == null && gaps == 2, "обрыв: " + lost);
    }

    private static async Task Flow()
    {
        using var emu = new Emulator(); using var link = new Link("127.0.0.1", emu.Port);
        await link.Open(); Is(link.Rate == 24000 && link.Serial == 123456, "рукопожатие");
        var s = new Session(link.Rate, .00046, false); string lost = null;
        link.Samples += s.Push; link.Gap += s.Lose; link.Lost += t => lost = t; link.Start();
        await Until(() => emu.LastStart != null, 2, "старт"); Is(emu.LastStart.SequenceEqual(new byte[] { 5, 2, 1, 0 }), "команда старта");
        s.Next(); await Until(() => s.Stage == Stage.Hand, 7, "тишина");
        emu.Now = Emulator.Sound.Turn; s.Next(); await Until(() => s.State == Heard.Clean, 23, "фон");
        emu.Knock(); await Until(() => s.State == Heard.Knock, 1, "стук"); await Until(() => s.State == Heard.Clean, 4, "после стука");
        emu.Now = Emulator.Sound.Rub; var t0 = DateTime.UtcNow; await Until(() => s.State == Heard.Touch, 2, "касание");
        Console.WriteLine($"касание через {(DateTime.UtcNow - t0).TotalMilliseconds:0} мс");
        s.Next(); await Task.Delay(1500); s.Next(); Is(s.View().Title == "ЗАДЕВАЕТ", "проверка с касанием");
        emu.Now = Emulator.Sound.Turn; await Task.Delay(200); s.Next(); s.Next(); await Task.Delay(3000); s.Next(); Is(s.View().Text.StartsWith("Слишком коротко"), "короткая проверка");
        s.Next(); s.Next(); await Task.Delay(10800); s.Next(); Is(s.View().Title == "ЧИСТО", "чистая проверка: " + s.View());
        emu.Now = Emulator.Sound.Quiet; s.Next(); await Until(() => s.State == Heard.Still, 4, "вал стоит");
        emu.Now = Emulator.Sound.Turn; await Until(() => s.State == Heard.Clean, 4, "снова крутят");
        s.Next(); emu.Stall(1.2); await Until(() => link.Silent, 1.1, "молчание видно"); await Until(() => !link.Silent, 2, "сигнал вернулся");
        s.Lose();
        await Task.Delay(500); s.Next(); Is(s.View().Text.StartsWith("Часть сигнала"), "потеря в проверке: " + s.View()); Is(lost == null, "связь: " + lost);
        var m = new MemoryStream(); s.Save(m); using var zip = new ZipArchive(m); var names = zip.Entries.Select(e => e.Name).ToArray();
        Is(names.Length == 4 && names[3] == "spektr.csv" && names[0].StartsWith("fon ") && names[1].StartsWith("kontrol ") && names[2] == "info.csv", string.Join(",", names));
        foreach (var e in zip.Entries.Take(2))
        {
            var b = new MemoryStream(); e.Open().CopyTo(b); var h = b.ToArray(); double sec = (h.Length - 34) / 8.0 / 24000;
            Is(h[0] == 102 && BitConverter.ToUInt16(h, 2) == 4 && BitConverter.ToInt32(h, 4) == 24000 && Math.Abs(BitConverter.ToSingle(h, 8) - .046) < 1e-4 && BitConverter.ToSingle(h, 12) == 100 && BitConverter.ToInt16(h, 32) == -100, "заголовок .anl");
            Is(e.Name.StartsWith("fon") ? Math.Abs(sec - 25) < 1.5 : sec > 15 && sec < 61, e.Name + " " + sec);
            var at = DateTime.UnixEpoch.AddSeconds(BitConverter.ToDouble(h, 18)); Is(e.Name.Contains(Session.Stamp(at)), "время " + at);
        }
        emu.Dispose(); await Until(() => lost != null, 30, "обрыв");
    }
}
