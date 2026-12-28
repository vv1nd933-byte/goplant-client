using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Kasanie
{
    public enum Stage { Off, Quiet, Hand, Turn, Watch, Check, Done }
    public enum Tone { None, Good, Warn, Bad }

    /// <summary>Порядок работы: тишина, фон вращения, контроль, проверка после отвода. Все методы можно звать из любого потока.</summary>
    public sealed class Session
    {
        public const double QuietSec = 5, TurnSec = 20, CheckSec = 10, KeepSec = 60;
        public const int TraceLength = 600;

        private sealed class Record { public DateTime End; public readonly LinkedList<short[][]> Parts = new LinkedList<short[][]>(); public int Length; }

        private readonly object _lock = new object();
        private readonly int _rate; private readonly bool _demo;
        private readonly Levels _levels;
        private readonly List<double[]> _quiet = new List<double[]>(), _turning = new List<double[]>();
        private readonly List<double?> _trace = new List<double?>();
        private readonly List<(DateTime At, string Text)> _events = new List<(DateTime, string)>();
        private Background _bg; private Contact _contact; private Record _learned, _watched;
        private double _checkSec; private bool _checkTouch, _checkRepeat, _checkLost; private double _g;
        private (Tone, string, string) _result;

        public Stage Stage { get; private set; }

        public Session(int rate, double g, bool demo) { _rate = rate; _g = g; _demo = demo; _levels = new Levels(rate, g); }

        public Heard? State { get { lock (_lock) return Stage == Stage.Watch || Stage == Stage.Check ? _contact.Frames > 0 ? _contact.State : (Heard?)null : null; } }
        public double WatchSec { get { lock (_lock) return Stage == Stage.Watch ? _contact.Frames * Detector.Frame : -1; } }
        public Tone ResultTone { get { lock (_lock) return Stage == Stage.Done ? _result.Item1 : Tone.None; } }
        public bool HasRecord { get { lock (_lock) return _learned != null && _learned.Length > 0; } }
        public double?[] Trace { get { lock (_lock) return _trace.ToArray(); } }
        public string[] LastEvents(int n) { lock (_lock) return _events.AsEnumerable().Reverse().Take(n).Select(e => e.At.ToString("HH:mm:ss ") + e.Text).ToArray(); }

        public void Push(short[][] c, double g)
        {
            lock (_lock)
            {
                _g = _levels.G = g;
                var r = Stage == Stage.Quiet || Stage == Stage.Turn ? _learned : Stage == Stage.Watch || Stage == Stage.Check ? _watched : null;
                if (r != null)
                {
                    r.Parts.AddLast(c); r.Length += c[0].Length; r.End = DateTime.Now;
                    while (r.Length - r.Parts.First.Value[0].Length >= KeepSec * _rate) { r.Length -= r.Parts.First.Value[0].Length; r.Parts.RemoveFirst(); }
                }
                _levels.Push(c, Level);
            }
        }

        /// <summary>Часть сигнала пропала.</summary>
        public void Lose()
        {
            lock (_lock) { _levels.Reset(); _contact?.Gap(); if (Stage == Stage.Check) _checkLost = true; if (_contact != null) AddTrace(null); }
        }

        private void AddTrace(double? v) { _trace.Add(v); if (_trace.Count > TraceLength) _trace.RemoveAt(0); }
        private void Event(string s) { _events.Add((DateTime.Now, s)); if (_events.Count > 500) _events.RemoveAt(0); }

        private void Level(double[] l)
        {
            switch (Stage)
            {
                case Stage.Quiet:
                    _quiet.Add(l); if (_quiet.Count * Detector.Frame >= QuietSec) Stage = Stage.Hand; break;
                case Stage.Turn:
                    _turning.Add(l);
                    if (_turning.Count * Detector.Frame >= TurnSec) { _bg = new Background(_quiet, _turning); Listen(Stage.Watch); }
                    break;
                case Stage.Watch: case Stage.Check:
                    var was = _contact.Frames > 0 ? _contact.State : Heard.Clean;
                    var now = _contact.Push(l); AddTrace(_contact.Over);
                    if (now != was)
                    {
                        if (now == Heard.Touch) Event("касание");
                        else if (now == Heard.Repeat) Event("короткие звуки повторяются");
                        else if (now == Heard.Knock && was != Heard.Touch) Event("короткий звук");
                    }
                    if (Stage == Stage.Check) { _checkSec += Detector.Frame; _checkTouch |= now == Heard.Touch; _checkRepeat |= now == Heard.Repeat; }
                    break;
            }
        }

        public void Learn()
        {
            lock (_lock)
            {
                _quiet.Clear(); _turning.Clear(); _trace.Clear(); _bg = null; _contact = null; _watched = null;
                _learned = new Record(); _levels.Reset(); Stage = Stage.Quiet; Event("замер фона");
            }
        }

        private void Listen(Stage next)
        {
            _contact = new Contact(_bg); _watched ??= new Record(); Stage = next;
            _checkSec = 0; _checkTouch = _checkRepeat = _checkLost = false;
            Event(next == Stage.Check ? "проверка после отвода" : "контроль");
        }

        /// <summary>Главная кнопка.</summary>
        public void Next()
        {
            lock (_lock)
                switch (Stage)
                {
                    case Stage.Off: Learn(); break;
                    case Stage.Hand: _turning.Clear(); _levels.Reset(); Stage = Stage.Turn; break;
                    case Stage.Watch: Listen(Stage.Check); break;
                    case Stage.Check: Finish(); break;
                    case Stage.Done: Listen(Stage.Watch); break;
                }
        }

        private void Finish()
        {
            double turned = _checkSec > 0 ? _contact.Turned * Detector.Frame / _checkSec : 0;
            if (_checkTouch) _result = (Tone.Bad, "ЗАДЕВАЕТ", "Отведите колесо ещё и проверьте снова.");
            else if (_checkRepeat) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Повторялись короткие звуки. Если это не ключ, колесо слегка задевает.");
            else if (_checkLost) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Часть сигнала потеряна. Поднесите компьютер ближе к датчику и повторите.");
            else if (_checkSec < CheckSec) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", $"Слишком коротко. Нужен полный оборот вала, не меньше {CheckSec} с.");
            else if (turned < .7) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Вал почти всё время стоял. Проверните его на полный оборот.");
            else _result = (Tone.Good, "ЧИСТО", $"За {_checkSec:0} с касаний не слышно." + (_bg.HearsTurning ? "" : " Вращение датчик не слышит, поэтому верно только если вал крутили."));
            Stage = Stage.Done;
            Event(_result.Item1 == Tone.Good ? "проверка: чисто" : _result.Item1 == Tone.Bad ? "проверка: касание" : "проверка не засчитана");
        }

        public string ButtonText => Stage switch
        {
            Stage.Off => "Замерить фон", Stage.Hand => "Кручу, запомнить фон", Stage.Watch => "Отвёл колесо, проверить",
            Stage.Check => "Оборот сделан", Stage.Done => "Продолжить контроль", _ => "Идёт замер"
        };

        public (Tone Tone, string Title, string Text) View()
        {
            lock (_lock)
            {
                switch (Stage)
                {
                    case Stage.Off: return (Tone.None, "Готов", "Зазор заведомо есть, вал стоит, рядом никто не стучит. Нажмите кнопку.");
                    case Stage.Quiet: return (Tone.None, "Тишина", $"Не трогайте насос. Осталось {Math.Ceiling(QuietSec - _quiet.Count * Detector.Frame):0} с.");
                    case Stage.Hand: return (Tone.None, "Крутите вал", "Крутите рукой ровно, как при регулировке, и нажмите кнопку.");
                    case Stage.Turn: return (Tone.None, "Запоминаю фон", $"Крутите ровно, не останавливайтесь. Осталось {Math.Ceiling(TurnSec - _turning.Count * Detector.Frame):0} с.");
                    case Stage.Done: return _result;
                }
                if (_contact.Frames == 0) return (Tone.None, "Слушаю", "Секунду…");
                return _contact.State switch
                {
                    Heard.Touch => (Tone.Bad, "КАСАНИЕ", "Стоп. Колесо трётся о бронедиск."),
                    Heard.Repeat => (Tone.Warn, "ПОХОЖЕ", "Короткие звуки повторяются. Если это не ключ, колесо задевает раз в оборот."),
                    Heard.Knock => (Tone.Warn, "Стук", "Короткий звук, на трение не похоже."),
                    Heard.Still => (Tone.None, "Вал стоит", "Крутите вал: без вращения касания не слышно."),
                    _ => (Tone.Good, "Чисто", _bg.Uneven ? "Фон был неровный. Если при его замере колесо уже задевало, сделайте фон заново."
                        : _bg.HearsTurning ? "Трения не слышно." : "Трения не слышно. Вращение датчик не слышит, следите за валом сами.")
                };
            }
        }

        // ------------------------------------------------------------ запись для AnlViewer
        public void Save(Stream target)
        {
            // Блоки после приёма не меняются, поэтому под замком копируются только списки.
            List<(string Name, short[][][] Parts, int Length, DateTime End)> records; string[] rows;
            lock (_lock)
            {
                records = new[] { ("fon", _learned), ("kontrol", _watched) }.Where(r => r.Item2 != null && r.Item2.Length > 0)
                    .Select(r => (r.Item1, r.Item2.Parts.ToArray(), r.Item2.Length, r.Item2.End)).ToList();
                var list = new List<string> { Row("Время", "Событие") };
                list.AddRange(_events.Select(e => Row(Stamp(e.At), e.Text)));
                if (_bg != null)
                {
                    list.Add(""); list.Add(Row("Полоса, Гц", "Тишина, дБ", "Вращение, дБ", "95 %, дБ", "Порог, дБ"));
                    string N(double v) => v.ToString("0.0", CultureInfo.GetCultureInfo("ru-RU"));
                    for (int b = 0; b < Detector.Bands.Length; b++)
                        list.Add(Row($"{Detector.Bands[b][0]}-{Detector.Bands[b][1]}", N(_bg.Quiet[b]), N(_bg.Mid[b]), N(_bg.High[b]), N(_bg.Limit[b])));
                }
                rows = list.ToArray();
            }
            using var zip = new ZipArchive(target, ZipArchiveMode.Create, true);
            string pre = _demo ? "DEMO " : "";
            foreach (var r in records)
            {
                var at = r.End.AddSeconds(-r.Length / (double)_rate);
                using var s = zip.CreateEntry($"{pre}{r.Name} {Stamp(at)}.anl", CompressionLevel.Fastest).Open();
                Anl(s, r.Parts, at);
            }
            using var w = new StreamWriter(zip.CreateEntry("info.csv").Open(), new UTF8Encoding(true));
            w.Write(string.Join("\r\n", rows));
        }

        public static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        private static string Row(params string[] c) => string.Join(";", c.Select(v => "\"" + v.Replace("\"", "\"\"") + "\""));

        // Как WiSER Vibe 2.19.8: заголовок 34 байта, затем каналы X, Y, Z, R целиком один за другим.
        private void Anl(Stream s, short[][][] parts, DateTime at)
        {
            var m = new MemoryStream(); var w = new BinaryWriter(m);
            w.Write((byte)102); w.Write((byte)102); w.Write((ushort)4); w.Write((uint)_rate); w.Write((float)(_g * Protocol.Sensitivity)); w.Write((float)Protocol.Sensitivity);
            w.Write((ushort)1); w.Write((DateTime.SpecifyKind(at, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds); // местное время, записанное как UTC
            w.Write(-1); w.Write((short)-1); w.Write((short)-100);
            s.Write(m.ToArray());
            for (int c = 0; c < 4; c++)
                foreach (var p in parts) { var b = new byte[p[c].Length * 2]; Buffer.BlockCopy(p[c], 0, b, 0, b.Length); s.Write(b); }
        }
    }
}
