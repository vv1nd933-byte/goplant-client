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

    /// <summary>Порядок работы: фон, контроль, проверка после отвода. Насос работает (шум запоминается на ходу) или вал крутят рукой. Все методы можно звать из любого потока.</summary>
    public sealed class Session
    {
        public const double QuietSec = 5, TurnSec = 20, HandCheckSec = 10, RunSec = 40, RunCheckSec = 15, KeepSec = 60;
        public const double MinRpm = 100, MaxRpm = 1800;
        public const int TraceLength = 600;

        private sealed class Record { public DateTime End; public readonly LinkedList<short[][]> Parts = new LinkedList<short[][]>(); public int Length; }

        private readonly object _lock = new object();
        private readonly int _rate; private readonly bool _demo;
        private Levels _levels;
        private readonly Analyzer _analyzer; private readonly List<Spectra> _spectra = new List<Spectra>();
        private double[] _yellow = { 2, 2, 2 }, _red = { 3, 3, 3 }; private Trigger _trigger; private Zone _checkZone;
        private const int Enough = 144, Most = 160;     // результатов по 0,25 с: вместе с первым окном это 40 с
        private readonly List<double[]> _quiet = new List<double[]>(), _turning = new List<double[]>();
        private readonly List<double?> _trace = new List<double?>();
        private readonly List<(DateTime At, string Text)> _events = new List<(DateTime, string)>();
        private Background _bg; private Contact _contact;                     // вал крутят рукой
        private Track _track; private Usual _usual; private Running _run;     // насос работает
        private readonly List<Track.Result> _noises = new List<Track.Result>(); private double _hot, _all;
        private readonly List<double[]> _raw = new List<double[]>();          // кадры до фиксации, null: разрыв. По ним шум пересчитывается под новые обороты
        private bool _works; private double _rpm; private bool _noRpm, _armed; private Heard? _now;
        private Record _learned, _watched;
        private double _checkSec; private bool _checkTouch, _checkRepeat, _checkLost; private double _g;
        private (Tone, string, string) _result;

        public Stage Stage { get; private set; }

        public Session(int rate, double g, bool demo) { _rate = rate; _g = g; _demo = demo; _levels = new Levels(rate, g); _analyzer = new Analyzer(rate, g); }

        private bool Listening => Stage == Stage.Watch || Stage == Stage.Check;
        private double CheckSec => _works ? RunCheckSec : HandCheckSec;

        /// <summary>works: насос работает, rpm: его обороты. Прежний фон больше не годится.</summary>
        public void Setup(bool works, double rpm)
        {
            lock (_lock)
            {
                _noRpm = false; if (works == _works && rpm == _rpm) return;
                if (works && _works && Stage == Stage.Off)      // набранное остаётся, меняется только счёт по оборотам
                {
                    _rpm = rpm; _armed = false; _noises.Clear(); _track = NewTrack();
                    if (_track != null) foreach (var l in _raw) Noise(l);
                    return;
                }
                if (Stage != Stage.Off) Event("режим изменён");
                _works = works; _rpm = rpm; Prepare();
            }
        }

        /// <summary>Прежний уровень забыт. На работающем насосе шум сразу копится дальше, всегда помнятся последние 40 с.</summary>
        private void Prepare()
        {
            Stage = Stage.Off; _armed = false; _raw.Clear(); _bg = null; _usual = null; _contact = null; _run = null; _now = null; _trigger = null; _watched = null; Reference = null;
            _quiet.Clear(); _turning.Clear(); _noises.Clear(); _spectra.Clear(); _trace.Clear(); _hot = _all = 0; _analyzer.Reset();
            _track = NewTrack();
            _levels = new Levels(_rate, _g, _works ? Detector.Fine : Detector.Frame); _learned = _works ? new Record() : null;
        }

        private Track NewTrack() => _works && _rpm >= MinRpm && _rpm <= MaxRpm ? new Track(_rpm) : null;
        private void Noise(double[] l)
        {
            if (l == null) { _track.Reset(); return; }
            var noise = _track.Push(l); if (noise != null) { _noises.Add(noise); if (_noises.Count > Most) _noises.RemoveAt(0); }
        }
        private void Raw(double[] l)
        {
            _raw.Add(l); if (_raw.Count > Detector.Span + Most * Detector.Step) _raw.RemoveAt(0);
            if (_track != null) Noise(l);
        }

        /// <summary>Пороги зон: во сколько раз сигнал больше исходного, по порядку Reference.Names.</summary>
        public void SetLimits(double[] yellow, double[] red) { lock (_lock) { _yellow = (double[])yellow.Clone(); _red = (double[])red.Clone(); } }

        public double LineHz => _analyzer.LineHz;
        public Spectra Spectra { get; private set; }
        public Reference Reference { get; private set; }
        public (double Ratio, int Line)[] Ratios { get { lock (_lock) return Listening ? _trigger?.Now : null; } }
        public Zone Zone { get { lock (_lock) return Listening && _trigger != null ? _trigger.Zone : Zone.None; } }
        /// <summary>Главную кнопку можно нажать. Раньше времени тоже: уровень зафиксируется сам, как только наберётся.</summary>
        public bool Ready { get { lock (_lock) return Stage != Stage.Quiet && Stage != Stage.Turn && !_armed; } }
        private double MissingSec => Math.Ceiling(Missing * Analyzer.StepSec);
        private int Missing => Enough - Math.Min(_noises.Count, _spectra.Count);

        public Heard? State { get { lock (_lock) return Listening ? _now : null; } }
        public double WatchSec { get { lock (_lock) return Stage != Stage.Watch ? -1 : _works ? _run.Frames * Detector.Fine : _contact.Frames * Detector.Frame; } }
        public Tone ResultTone { get { lock (_lock) return Stage == Stage.Done ? _result.Item1 : Tone.None; } }
        public bool HasRecord { get { lock (_lock) return _learned != null && _learned.Length > 0; } }
        public double?[] Trace { get { lock (_lock) return _trace.ToArray(); } }
        public string[] LastEvents(int n) { lock (_lock) return _events.AsEnumerable().Reverse().Take(n).Select(e => e.At.ToString("HH:mm:ss ") + e.Text).ToArray(); }

        public void Push(short[][] c, double g)
        {
            lock (_lock)
            {
                _g = _levels.G = _analyzer.G = g;
                var r = Stage == Stage.Off || Stage == Stage.Quiet || Stage == Stage.Turn ? _learned : Listening ? _watched : null;
                if (r != null)
                {
                    r.Parts.AddLast(c); r.Length += c[0].Length; r.End = DateTime.Now;
                    while (r.Length - r.Parts.First.Value[0].Length >= KeepSec * _rate) { r.Length -= r.Parts.First.Value[0].Length; r.Parts.RemoveFirst(); }
                }
                if (Stage == Stage.Off && _works)
                {
                    double keep = Math.Exp(-c[0].Length / (RunSec * _rate)); _hot *= keep; _all = _all * keep + 3 * c[0].Length;   // старое понемногу забывается
                    for (int k = 0; k < 3; k++) foreach (short v in c[k]) if (v > 32000 || v < -32000) _hot++;
                }
                _levels.Push(c, Level); _analyzer.Push(c, Seen);
                if (_armed && Missing <= 0) Fix();
            }
        }

        /// <summary>Часть сигнала пропала.</summary>
        public void Lose()
        {
            lock (_lock) { _levels.Reset(); _analyzer.Reset(); _contact?.Gap(); if (_works && Stage == Stage.Off) Raw(null); else _track?.Reset(); _run?.Gap(); if (Stage == Stage.Check && !_works) _checkLost = true;    // на ходу секунды без сигнала просто не засчитываются
                if (_works && _now != Heard.Touch) _now = null;   // прежний ответ уже не про то, что сейчас
                if (_contact != null || _run != null) AddTrace(null); }
        }

        private void AddTrace(double? v) { _trace.Add(v); if (_trace.Count > TraceLength) _trace.RemoveAt(0); }
        /// <summary>Каждое событие, для журнала.</summary>
        public event Action<string> Log;
        private void Event(string s) { Log?.Invoke(s); _events.Add((DateTime.Now, s)); if (_events.Count > 500) _events.RemoveAt(0); }

        private void Seen(Spectra s)
        {
            Spectra = s;
            if (Stage == Stage.Off && _works || Stage == Stage.Turn) { _spectra.Add(s); if (_spectra.Count > Most) _spectra.RemoveAt(0); }
            if (!Listening || !_works) return;      // вал рукой крутится неровно, кратность там ничего не значит
            var was = _trigger.Zone; _trigger.Push(Reference.Compare(s), _yellow, _red);
            if (_trigger.Zone > was) Event((_trigger.Zone == Zone.Red ? "красная зона: " : "жёлтая зона: ") + Exceeded());
            if (Stage == Stage.Check && _trigger.Zone > _checkZone) _checkZone = _trigger.Zone;
        }

        private static string N(double v, string f = "0.0") => v.ToString(f, CultureInfo.GetCultureInfo("ru-RU"));

        private string Exceeded()
        {
            int i = _trigger.Which; var (ratio, line) = _trigger.Now[i];
            return Reference.Names[i] + (line < 0 ? "" : $", {N(line * (i == 0 ? _analyzer.LineHz : Analyzer.EnvelopeLineHz))} Гц") + $", ×{N(ratio)} от исходного";
        }

        private void Level(double[] l)
        {
            switch (Stage)
            {
                case Stage.Quiet:
                    _quiet.Add(l); if (_quiet.Count * Detector.Frame >= QuietSec) Stage = Stage.Hand; break;
                case Stage.Off when _works: Raw(l); break;
                case Stage.Turn:
                    _turning.Add(l);
                    if (_turning.Count * Detector.Frame >= TurnSec) { _bg = new Background(_quiet, _turning); if (_spectra.Count > 0) Reference = new Reference(_spectra); Listen(Stage.Watch); }
                    break;
                case Stage.Watch: case Stage.Check:
                    var was = _now ?? Heard.Clean; Heard now; double step = Detector.Frame;
                    if (_works)
                    {
                        if (!_run.Push(l)) break;
                        now = _run.State.Value; step = Detector.Step * Detector.Fine;
                        for (int i = 0; i < (int)Math.Round(step / Detector.Frame); i++) AddTrace(_run.Over);
                    }
                    else { now = _contact.Push(l); AddTrace(_contact.Over); }
                    _now = now;
                    if (now != was)
                    {
                        if (now == Heard.Touch) Event("касание");
                        else if (now == Heard.Repeat) Event("короткие звуки повторяются");
                        else if (now == Heard.Louder) Event("шум вырос");
                        else if (now == Heard.Quieter) Event("шум упал");
                        else if (now == Heard.Knock && was != Heard.Touch) Event("короткий звук");
                    }
                    if (Stage == Stage.Check) { _checkSec += step; _checkTouch |= now == Heard.Touch; _checkRepeat |= now == Heard.Repeat; }
                    break;
            }
        }

        /// <summary>Забыть исходный уровень и набрать новый.</summary>
        public void Learn()
        {
            lock (_lock)
            {
                Prepare(); if (_works) return;
                _learned = new Record(); Stage = Stage.Quiet; Event("замер фона");
            }
        }

        private void Fix()
        {
            if (_track == null) { _noRpm = true; return; }
            if (Missing > 0) { _armed = true; Event($"фиксация уровня через {MissingSec:0} с"); return; }
            _armed = false; _raw.Clear(); _usual = new Usual(_noises) { Hot = _hot > _all * 1e-4 }; Reference = new Reference(_spectra);
            Event($"уровень зафиксирован, {_rpm:0.#} об/мин"); Listen(Stage.Watch);
        }

        private void Listen(Stage next)
        {
            if (_works) _run = new Running(_usual, _track); else _contact = new Contact(_bg);
            _trigger = new Trigger(); _checkZone = Zone.None; if (next == Stage.Check) _analyzer.Reset();   // проверка не должна видеть то, что было до неё
            _now = null; _watched ??= new Record(); Stage = next;
            _checkSec = 0; _checkTouch = _checkRepeat = _checkLost = false;
            Event(next == Stage.Check ? "проверка после отвода" : "контроль");
        }

        /// <summary>Главная кнопка.</summary>
        public void Next()
        {
            lock (_lock)
                switch (Stage)
                {
                    case Stage.Off: if (_works) Fix(); else Learn(); break;
                    case Stage.Hand: _turning.Clear(); _spectra.Clear(); _levels.Reset(); _analyzer.Reset(); Stage = Stage.Turn; break;
                    case Stage.Watch: Listen(Stage.Check); break;
                    case Stage.Check: Finish(); break;
                    case Stage.Done: Listen(Stage.Watch); break;
                }
        }

        private void Finish()
        {
            double turned = _works ? 1 : _checkSec > 0 ? _contact.Turned * Detector.Frame / _checkSec : 0;
            if (_checkTouch) _result = (Tone.Bad, "ЗАДЕВАЕТ", "Отведите колесо ещё и проверьте снова.");
            else if (_checkZone == Zone.Red) _result = (Tone.Bad, "КРАСНАЯ ЗОНА", "Сигнал при проверке выше красного порога. Отведите колесо ещё и проверьте снова.");
            else if (_checkRepeat) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Повторялись короткие звуки. Если это не ключ, колесо слегка задевает.");
            else if (_checkLost) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Часть сигнала потеряна. Поднесите компьютер ближе к датчику и повторите.");
            else if (_checkSec < CheckSec) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", $"Слишком коротко. Нужно не меньше {CheckSec} с" + (_works ? "." : " и полный оборот вала."));
            else if (_checkZone == Zone.Yellow) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Сигнал при проверке выше жёлтого порога. Если изменился режим насоса, зафиксируйте уровень заново.");
            else if (_now == Heard.Louder || _now == Heard.Quieter) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Шум не такой, как при замере фона. Если изменился режим насоса, зафиксируйте уровень заново.");
            else if (turned < .7) _result = (Tone.Warn, "НЕ ЗАСЧИТАНО", "Вал почти всё время стоял. Проверните его на полный оборот.");
            else _result = (Tone.Good, "ЧИСТО", $"За {_checkSec:0} с касаний не слышно." + (_works || _bg.HearsTurning ? "" : " Вращение датчик не слышит, поэтому верно только если вал крутили."));
            Stage = Stage.Done;
            Event(_result.Item1 == Tone.Good ? "проверка: чисто" : _result.Item1 == Tone.Bad ? "проверка: касание" : "проверка не засчитана");
        }

        public string ButtonText => Stage switch
        {
            Stage.Off => _works ? _armed ? $"Зафиксируется через {MissingSec:0} с" : "Зафиксировать уровень" : "Замерить фон", Stage.Hand => "Кручу, запомнить фон", Stage.Watch => "Отвёл колесо, проверить",
            Stage.Check => _works ? "Закончить проверку" : "Оборот сделан", Stage.Done => "Продолжить контроль", _ => "Идёт замер"
        };

        public (Tone Tone, string Title, string Text) View()
        {
            lock (_lock)
            {
                switch (Stage)
                {
                    case Stage.Off when _noRpm: return (Tone.Warn, "Обороты?", $"Впишите обороты насоса, от {MinRpm} до {MaxRpm} в минуту. Не двигателя, если между ними ремни.");
                    case Stage.Off when _works: return (Tone.None, "Калибровка", _track == null ? "Впишите обороты насоса. Спектр внизу уже живой."
                        : _armed ? $"Не трогайте регулировку. Уровень зафиксируется сам через {MissingSec:0} с."
                        : Missing > 0 ? $"Смотрите спектр и не трогайте регулировку. Кнопку можно нажать сейчас, уровень зафиксируется через {MissingSec:0} с."
                        : "Последние 40 секунд набраны. Если спектр устоялся и зазор заведомо есть, зафиксируйте уровень.");
                    case Stage.Off: return (Tone.None, "Готов", "Зазор заведомо есть, вал стоит, рядом никто не стучит. Нажмите кнопку.");
                    case Stage.Quiet: return (Tone.None, "Тишина", $"Не трогайте насос. Осталось {Math.Ceiling(QuietSec - _quiet.Count * Detector.Frame):0} с.");
                    case Stage.Hand: return (Tone.None, "Крутите вал", "Крутите рукой ровно, как при регулировке, и нажмите кнопку.");
                    case Stage.Turn: return (Tone.None, "Запоминаю фон", $"Крутите ровно, не останавливайтесь. Осталось {Math.Ceiling(TurnSec - _turning.Count * Detector.Frame):0} с.");
                    case Stage.Done: return _result;
                }
                if (_works && _now != Heard.Touch && _trigger.Zone != Zone.None)
                    return _trigger.Zone == Zone.Red ? (Tone.Bad, "КРАСНАЯ ЗОНА", $"Остановите подачу. {Exceeded()}.") : (Tone.Warn, "ЖЁЛТАЯ ЗОНА", $"Подавайте осторожно. {Exceeded()}.");
                if (_now == null) return (Tone.None, "Слушаю", _works ? "Набираю 4 секунды шума…" : "Секунду…");
                return _now switch
                {
                    Heard.Touch => (Tone.Bad, "КАСАНИЕ", "Стоп. Колесо трётся о бронедиск."),
                    Heard.Louder => (Tone.Warn, "Шум вырос", "Раз в оборот он не повторяется. Это поток или колесо трётся по всему кругу. Остановите подачу и проверьте."),
                    Heard.Quieter => (Tone.Warn, "Шум упал", "Насос остановлен или изменился его режим. Нужен новый уровень."),
                    Heard.Repeat => (Tone.Warn, "ПОХОЖЕ", "Короткие звуки повторяются. Если это не ключ, колесо задевает раз в оборот."),
                    Heard.Knock => (Tone.Warn, "Стук", "Короткий звук, на трение не похоже."),
                    Heard.Still => (Tone.None, "Вал стоит", "Крутите вал: без вращения касания не слышно."),
                    _ when _works => (Tone.Good, "Чисто", _usual.Hot ? "Датчик перегружен, касание можно пропустить. Переставьте его и зафиксируйте уровень заново."
                        : _usual.Swings ? "Шум и так менялся раз в оборот. Если колесо уже задевало, отведите его и зафиксируйте уровень заново."
                        : "После каждой подачи ждите 5 секунд."),
                    _ => (Tone.Good, "Чисто", _bg.Uneven ? "Фон был неровный. Если при его замере колесо уже задевало, сделайте фон заново."
                        : _bg.HearsTurning ? "Трения не слышно." : "Трения не слышно. Вращение датчик не слышит, следите за валом сами.")
                };
            }
        }

        // ------------------------------------------------------------ запись для AnlViewer
        public void Save(Stream target)
        {
            // Блоки после приёма не меняются, поэтому под замком копируются только списки.
            List<(string Name, short[][][] Parts, int Length, DateTime End)> records; string[] rows; var lines = new List<string>();
            lock (_lock)
            {
                records = new[] { ("fon", _learned), ("kontrol", _watched) }.Where(r => r.Item2 != null && r.Item2.Length > 0)
                    .Select(r => (r.Item1, r.Item2.Parts.ToArray(), r.Item2.Length, r.Item2.End)).ToList();
                var list = new List<string> { Row("Время", "Событие") };
                list.AddRange(_events.Select(e => Row(Stamp(e.At), e.Text)));
                var (was, now) = (Reference, Spectra);
                if (was != null && _works)
                {
                    list.Add(""); list.Add(Row("Сигнал", "Жёлтая зона, раз", "Красная зона, раз", "Сейчас, раз")); var ratios = _trigger?.Now;
                    for (int i = 0; i < Reference.Count; i++) list.Add(Row(Reference.Names[i], N(_yellow[i], "0.##"), N(_red[i], "0.##"), ratios == null ? "" : N(ratios[i].Ratio, "0.00")));
                }
                if (now != null)
                {
                    lines.Add(Row("Спектр скорости, Гц", "Сейчас, мм/с СКЗ", "Исходный, мм/с СКЗ", "", "Спектр огибающей, Гц", "Сейчас, g СКЗ", "Исходный, g СКЗ"));
                    for (int i = 0; i < now.Velocity.Length; i++)
                    {
                        var row = new List<string> { N(i * _analyzer.LineHz, "0.00"), N(now.Velocity[i], "0.0000"), was == null ? "" : N(was.Velocity[i], "0.0000") };
                        if (i < now.EnvelopeLines.Length) row.AddRange(new[] { "", N(i * Analyzer.EnvelopeLineHz, "0.00"), N(now.EnvelopeLines[i], "0.00000"), was == null ? "" : N(was.EnvelopeLines[i], "0.00000") });
                        lines.Add(Row(row.ToArray()));
                    }
                }
                if (_usual != null)
                {
                    list.Add(""); list.Add(Row("Полоса, Гц", "Шум, дБ", "Порог роста, дБ", "Порог биения"));
                    for (int b = 0; b < _usual.Mid.Length; b++)
                        list.Add(Row($"{Detector.Bands[b + 1][0]}-{Detector.Bands[b + 1][1]}", N(_usual.Mid[b], "0.00"), N(_usual.Rise[b], "0.00"), N(_usual.Swing[b], "0.000")));
                }
                if (_bg != null)
                {
                    list.Add(""); list.Add(Row("Полоса, Гц", "Тишина, дБ", "Вращение, дБ", "95 %, дБ", "Порог, дБ"));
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
            void Text(string name, IEnumerable<string> text) { using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true)); w.Write(string.Join("\r\n", text)); }
            Text("info.csv", rows); if (lines.Count > 0) Text("spektr.csv", lines);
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
