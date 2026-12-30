using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Kasanie
{
    /// <summary>Живые спектры и сравнение с записанными «до». Все методы можно звать из любого потока.</summary>
    public sealed class Live
    {
        public const double KeepSec = 60, TrendSec = 120;

        private readonly object _lock = new object();
        private readonly int _rate; private readonly bool _demo; private double _g;
        private readonly Analyzer _analyzer;
        private readonly LinkedList<short[][]> _record = new LinkedList<short[][]>(); private int _length; private DateTime _end;
        private readonly List<double> _trend = new List<double>();
        private readonly List<(DateTime At, string Text)> _events = new List<(DateTime, string)>();
        private double[] _yellow = Enumerable.Repeat(2d, Reference.Count).ToArray(), _red = Enumerable.Repeat(3d, Reference.Count).ToArray();
        private Before _before; private Trigger _trigger = new Trigger(); private Zone _zone;

        public Live(int rate, double g, bool demo) { _rate = rate; _g = g; _demo = demo; _analyzer = new Analyzer(rate, g); }

        public double LineHz => _analyzer.LineHz;
        /// <summary>Последние спектры. После потери сигнала остаются прежние.</summary>
        public Spectra Spectra { get; private set; }
        /// <summary>С чем сравнивать, или null.</summary>
        public Before Before
        {
            get => _before;
            set { lock (_lock) { if (value == _before) return; _before = value; _trigger = new Trigger(); _zone = Zone.None; Compare(); Event(value == null ? "сравнение выключено" : "сравниваю с: " + value); } }
        }
        public (double Ratio, int Line)[] Ratios { get { lock (_lock) return _before == null ? null : _trigger.Now; } }
        public Zone Zone { get { lock (_lock) return _zone; } }
        /// <summary>Что выросло сильнее порога.</summary>
        public string Exceeded { get { lock (_lock) return _zone == Zone.None ? "" : Describe(); } }
        public double[] Trend { get { lock (_lock) return _trend.ToArray(); } }
        public bool HasRecord { get { lock (_lock) return _length > 0; } }
        public string[] LastEvents(int n) { lock (_lock) return _events.AsEnumerable().Reverse().Take(n).Select(e => e.At.ToString("HH:mm:ss ") + e.Text).ToArray(); }
        /// <summary>Каждое событие, для журнала.</summary>
        public event Action<string> Log;

        /// <summary>Во сколько раз сигнал должен вырасти, по порядку Reference.Names.</summary>
        public void SetLimits(double[] yellow, double[] red) { lock (_lock) { _yellow = (double[])yellow.Clone(); _red = (double[])red.Clone(); } }

        public void Push(short[][] c, double g)
        {
            lock (_lock)
            {
                _g = _analyzer.G = g; _record.AddLast(c); _length += c[0].Length; _end = DateTime.Now;
                while (_length - _record.First.Value[0].Length >= KeepSec * _rate) { _length -= _record.First.Value[0].Length; _record.RemoveFirst(); }
                _analyzer.Push(c, Seen);
            }
        }

        /// <summary>Часть сигнала пропала.</summary>
        public void Lose() { lock (_lock) { _analyzer.Reset(); Event("разрыв сигнала"); } }

        private void Event(string s) { Log?.Invoke(s); _events.Add((DateTime.Now, s)); if (_events.Count > 500) _events.RemoveAt(0); }

        private void Seen(Spectra s)
        {
            Spectra = s; _trend.Add(s.VelocityRms); if (_trend.Count > TrendSec / Analyzer.StepSec) _trend.RemoveAt(0);
            Compare();
        }

        private void Compare()
        {
            if (_before == null || Spectra == null) return;
            _trigger.Push(_before.Reference.Compare(Spectra), _yellow, _red); var was = _zone; _zone = _trigger.Zone;
            if (_zone > was) Event((_zone == Zone.Red ? "красная зона: " : "жёлтая зона: ") + Describe());
            else if (_zone == Zone.None && was != Zone.None) Event("вернулось в норму");
        }

        private static string N(double v, string f = "0.0") => v.ToString(f, CultureInfo.GetCultureInfo("ru-RU"));

        private string Describe()
        {
            int i = _trigger.Which; var (ratio, line) = _trigger.Now[i];
            return Reference.Names[i] + (line < 0 ? "" : $", {N(line * (i == 0 ? _analyzer.LineHz : Analyzer.EnvelopeLineHz))} Гц") + $", в {N(ratio)} раза больше, чем «до»";
        }

        // ------------------------------------------------------------ запись для AnlViewer
        public void Save(Stream target)
        {
            // Блоки после приёма не меняются, поэтому под замком копируется только список.
            short[][][] parts; int length; DateTime end; Spectra now; Before before; var info = new List<string> { Row("Время", "Событие") }; var lines = new List<string>(); double g;
            lock (_lock)
            {
                parts = _record.ToArray(); length = _length; end = _end; now = Spectra; before = _before; g = _g; info.AddRange(_events.Select(e => Row(Stamp(e.At), e.Text)));
                if (now != null)
                {
                    var was = before?.Spectra; var ratios = before == null ? null : _trigger.Now;
                    double[] Values(Spectra s) => new[] { s.Velocity.Max(), s.EnvelopePeak, s.EnvelopeLines.Max(), s.VelocityRms };
                    double[] a = Values(now), b = was == null ? null : Values(was);
                    info.Add(""); info.Add(Row("Сигнал", "Сейчас", "До" + (before == null ? "" : ": " + before), "Рост, раз", "Жёлтая зона, раз", "Красная зона, раз"));
                    for (int i = 0; i < Reference.Count; i++) info.Add(Row(Reference.Names[i], N(a[i], "0.0000"), b == null ? "" : N(b[i], "0.0000"), ratios == null ? "" : N(ratios[i].Ratio, "0.00"), N(_yellow[i], "0.##"), N(_red[i], "0.##")));
                    for (int k = 0; k < 3; k++) info.Add(Row("Ось " + "XYZ"[k] + ", мм/с", N(now.Axes[k], "0.0000"), was?.Axes == null ? "" : N(was.Axes[k], "0.0000")));
                }
            }
            if (now != null)
            {
                var was = before?.Spectra; string Was(double[] v, int i) => v != null && i < v.Length ? N(v[i], "0.00000") : "";
                lines.Add(Row("Спектр скорости, Гц", "Сейчас, мм/с СКЗ", "До, мм/с СКЗ", "", "Спектр огибающей, Гц", "Сейчас, g СКЗ", "До, g СКЗ"));
                for (int i = 0; i < now.Velocity.Length; i++)
                {
                    var row = new List<string> { N(i * _analyzer.LineHz, "0.00"), Was(now.Velocity, i), Was(was?.Velocity, i) };
                    if (i < now.EnvelopeLines.Length) row.AddRange(new[] { "", N(i * Analyzer.EnvelopeLineHz, "0.00"), Was(now.EnvelopeLines, i), Was(was?.EnvelopeLines, i) });
                    lines.Add(Row(row.ToArray()));
                }
            }
            using var zip = new ZipArchive(target, ZipArchiveMode.Create, true);
            if (length > 0) { var at = end.AddSeconds(-length / (double)_rate); using var s = zip.CreateEntry($"{(_demo ? "DEMO " : "")}zapis {Stamp(at)}.anl", CompressionLevel.Fastest).Open(); Anl(s, parts, at, g); }
            void Text(string name, IEnumerable<string> text) { using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(true)); w.Write(string.Join("\r\n", text)); }
            Text("info.csv", info); if (lines.Count > 0) Text("spektr.csv", lines);
        }

        public static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
        private static string Row(params string[] c) => string.Join(";", c.Select(v => "\"" + v.Replace("\"", "\"\"") + "\""));

        // Как WiSER Vibe 2.19.8: заголовок 34 байта, затем каналы X, Y, Z, R целиком один за другим.
        private void Anl(Stream s, short[][][] parts, DateTime at, double g)
        {
            var m = new MemoryStream(); var w = new BinaryWriter(m);
            w.Write((byte)102); w.Write((byte)102); w.Write((ushort)4); w.Write((uint)_rate); w.Write((float)(g * Protocol.Sensitivity)); w.Write((float)Protocol.Sensitivity);
            w.Write((ushort)1); w.Write((DateTime.SpecifyKind(at, DateTimeKind.Utc) - DateTime.UnixEpoch).TotalSeconds); // местное время, записанное как UTC
            w.Write(-1); w.Write((short)-1); w.Write((short)-100);
            s.Write(m.ToArray());
            for (int c = 0; c < 4; c++)
                foreach (var p in parts) { var b = new byte[p[c].Length * 2]; Buffer.BlockCopy(p[c], 0, b, 0, b.Length); s.Write(b); }
        }
    }
}
