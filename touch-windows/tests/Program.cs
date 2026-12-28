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
        await Flow(); Console.WriteLine("OK"); return 0;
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

    private static void Is(bool ok, string what) { if (!ok) throw new Exception("не прошло: " + what); }
    private static async Task Until(Func<bool> f, double sec, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(sec);
        while (!f()) { Is(DateTime.UtcNow < end, what); await Task.Delay(20); }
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
        emu.Speed = .6; await Until(() => link.Late == 1, 4, "сброс очереди"); emu.Speed = 1; await Until(() => !link.Waiting, 4, "сигнал после сброса");
        await Task.Delay(500); s.Next(); Is(s.View().Text.StartsWith("Часть сигнала"), "потеря в проверке: " + s.View()); Is(lost == null, "связь: " + lost);
        var m = new MemoryStream(); s.Save(m); using var zip = new ZipArchive(m); var names = zip.Entries.Select(e => e.Name).ToArray();
        Is(names.Length == 3 && names[0].StartsWith("fon ") && names[1].StartsWith("kontrol ") && names[2] == "info.csv", string.Join(",", names));
        foreach (var e in zip.Entries.Take(2))
        {
            var b = new MemoryStream(); e.Open().CopyTo(b); var h = b.ToArray(); double sec = (h.Length - 34) / 8.0 / 24000;
            Is(h[0] == 102 && BitConverter.ToUInt16(h, 2) == 4 && BitConverter.ToInt32(h, 4) == 24000 && Math.Abs(BitConverter.ToSingle(h, 8) - .046) < 1e-4 && BitConverter.ToSingle(h, 12) == 100 && BitConverter.ToInt16(h, 32) == -100, "заголовок .anl");
            Is(e.Name.StartsWith("fon") ? Math.Abs(sec - 25) < 1.5 : sec > 15 && sec < 61, e.Name + " " + sec);
            var at = DateTime.UnixEpoch.AddSeconds(BitConverter.ToDouble(h, 18)); Is(e.Name.Contains(Session.Stamp(at)), "время " + at);
        }
        emu.Dispose(); await Until(() => lost != null, 5, "обрыв");
    }
}
