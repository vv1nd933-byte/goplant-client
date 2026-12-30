using System;
using System.Collections.Generic;
using System.Linq;

namespace Kasanie
{
    /// <summary>Спектры и огибающая за последние 4 с, сразу после начала за меньшее время. Массивы после создания не меняются.</summary>
    public sealed class Spectra
    {
        public double[] Velocity;       // мм/с, СКЗ линии, все три оси вместе
        public double[] Envelope;       // g, последние 2 с, одна точка на миллисекунду
        public double[] EnvelopeLines;  // g, СКЗ линии
        public double VelocityRms;      // мм/с, MinHz..MaxHz, все три оси вместе
        public double[] Axes;           // мм/с, то же по осям X, Y, Z
        public double EnvelopePeak;     // g, 95 % огибающей ниже этого уровня: одиночный стук его не поднимает
    }

    /// <summary>Отсчёты трёх осей в спектры, новый результат четыре раза в секунду.</summary>
    public sealed class Analyzer
    {
        public const double MinHz = 2, MaxHz = 1000, EnvelopeMinHz = 1, EnvelopeMaxHz = 200, StepSec = .25;
        public const double BandLow = 1000, BandHigh = 10000;       // полоса огибающей, Гц
        private const int Segments = 5, EnvelopeRate = 1000, EnvelopeSpan = 4096, EnvelopeFft = 2048, EnvelopePart = 1024, Clip = 4;
        private const double MmPerG = 9806.65;

        private readonly int _rate, _n, _perPoint, _perStep;
        private readonly double[] _window, _envelopeWindow;
        private readonly double[][] _sos;
        private double[][] _z, _raw;
        private double[] _first;
        private int _filled, _count, _step, _skip; private double _sum;
        private readonly List<double[]> _powers = new List<double[]>(), _axes = new List<double[]>();
        private readonly List<double> _points = new List<double>();
        public double G;

        /// <summary>Шаг линий спектра скорости и спектра огибающей, Гц. Линия i стоит на частоте i × шаг.</summary>
        public double LineHz => _rate / (double)_n;
        public const double EnvelopeLineHz = EnvelopeRate / (double)EnvelopeFft;

        public Analyzer(int rate, double g)
        {
            _rate = rate; G = g; _n = 32768 * (rate / 24000); _perPoint = rate / EnvelopeRate; _perStep = (int)(rate * StepSec);
            _window = Hann(_n); _envelopeWindow = Hann(EnvelopePart);
            var h = Calc.Section(true, BandLow, rate); var l = Calc.Section(false, BandHigh, rate); _sos = new[] { h, h, l, l };
            Reset();
        }

        public void Reset()
        {
            _z = new[] { new double[8], new double[8], new double[8] }; _raw = new[] { new double[_n], new double[_n], new double[_n] };
            _first = null; _filled = _count = _step = 0; _sum = 0; _powers.Clear(); _axes.Clear(); _points.Clear(); _skip = EnvelopeRate / 5;   // фильтры успокаиваются
        }

        private static double[] Hann(int n) => Enumerable.Range(0, n).Select(i => .5 - .5 * Math.Cos(2 * Math.PI * i / n)).ToArray();

        public void Push(short[][] c, Action<Spectra> ready)
        {
            int len = c[0].Length; if (len == 0) return;
            _first ??= new double[] { c[0][0], c[1][0], c[2][0] };
            for (int i = 0; i < len; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    double v = c[k][i] - _first[k]; _raw[k][_filled] = v; var z = _z[k];
                    for (int s = 0; s < 4; s++)
                    {
                        var q = _sos[s]; double y = q[0] * v + z[2 * s];
                        z[2 * s] = q[1] * v - q[3] * y + z[2 * s + 1]; z[2 * s + 1] = q[2] * v - q[4] * y; v = y;
                    }
                    _sum += v * v;
                }
                if (++_filled == _n)
                {
                    _powers.Add(Power(out var axes)); _axes.Add(axes); if (_powers.Count > Segments) { _powers.RemoveAt(0); _axes.RemoveAt(0); }
                    foreach (var r in _raw) Array.Copy(r, _n / 2, r, 0, _n / 2);
                    _filled = _n / 2;
                }
                if (++_count == _perPoint)
                {
                    if (_skip > 0) _skip--; else { _points.Add(Math.Sqrt(_sum / _perPoint) * G); if (_points.Count > EnvelopeSpan) _points.RemoveAt(0); }
                    _count = 0; _sum = 0;
                }
                if (++_step >= _perStep && _powers.Count > 0 && _points.Count >= EnvelopePart) { _step = 0; ready(Result()); }
            }
        }

        // Квадрат СКЗ скорости в каждой линии, (мм/с)².
        private double[] Power(out double[] axes)
        {
            int lines = (int)(MaxHz / LineHz) + 1; var p = new double[lines]; double scale = 2 / Math.Pow(_window.Sum(), 2); axes = new double[3];
            for (int k = 0; k < 3; k++)
            {
                var r = _raw[k];
                double mean = r.Average(); var re = new double[_n]; var im = new double[_n];
                for (int i = 0; i < _n; i++) re[i] = (r[i] - mean) * _window[i];
                Fft(re, im);
                for (int i = (int)Math.Ceiling(MinHz / LineHz); i < lines; i++)
                {
                    double toSpeed = G * MmPerG / (2 * Math.PI * i * LineHz);
                    double v = (re[i] * re[i] + im[i] * im[i]) * scale * toSpeed * toSpeed; p[i] += v; axes[k] += v;
                }
            }
            return p;
        }

        private Spectra Result()
        {
            // Медиана по пяти отрезкам: стук попадает не больше чем в два из них.
            int n = _powers.Count; var v = new double[_powers[0].Length]; var five = new double[n];
            for (int i = 0; i < v.Length; i++)
            {
                for (int s = 0; s < n; s++) five[s] = _powers[s][i];
                Array.Sort(five); v[i] = Math.Sqrt(five[n / 2]);
            }
            var axes = Enumerable.Range(0, 3).Select(k => _axes.Average(a => a[k]) / 1.5).ToArray();       // 1,5: шумовая ширина окна Ханна
            var points = _points.ToArray(); var sorted = Calc.Sorted(points); double top = Calc.Part(sorted, .5) * Clip;
            int lines = (int)(EnvelopeMaxHz / EnvelopeLineHz) + 1, from = (int)Math.Ceiling(EnvelopeMinHz / EnvelopeLineHz);
            var e = new double[lines]; double scale = 2 / Math.Pow(_envelopeWindow.Sum(), 2);
            // Отрезки по секунде дополнены нулями вдвое. Одиночный стук попадает в два-три из семи, и медиана его убирает.
            var parts = Enumerable.Range(0, 2 * points.Length / EnvelopePart - 1).Select(s =>
            {
                var part = points.Skip(s * EnvelopePart / 2).Take(EnvelopePart).Select(x => Math.Min(x, top)).ToArray(); double mean = part.Average();
                var re = new double[EnvelopeFft]; var im = new double[EnvelopeFft];
                for (int i = 0; i < part.Length; i++) re[i] = (part[i] - mean) * _envelopeWindow[i];
                Fft(re, im);
                return re.Zip(im, (a, b) => (a * a + b * b) * scale).ToArray();
            }).ToArray();
            for (int i = from; i < lines; i++) e[i] = Calc.Part(Calc.Sorted(parts.Select(p => p[i])), .5);
            return new Spectra
            {
                Velocity = v, VelocityRms = Math.Sqrt(axes.Sum()), Axes = axes.Select(Math.Sqrt).ToArray(),
                Envelope = points.Skip(points.Length - 2 * EnvelopeRate).ToArray(), EnvelopeLines = e.Select(Math.Sqrt).ToArray(), EnvelopePeak = Calc.Part(sorted, .95)
            };
        }

        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int size = 2; size <= n; size *= 2)
            {
                int half = size / 2; double wr = Math.Cos(2 * Math.PI / size), wi = -Math.Sin(2 * Math.PI / size), r = 1, m = 0;
                for (int k = 0; k < half; k++)
                {
                    for (int i = k; i < n; i += size)
                    {
                        int j = i + half; double a = re[j] * r - im[j] * m, b = re[j] * m + im[j] * r;
                        re[j] = re[i] - a; im[j] = im[i] - b; re[i] += a; im[i] += b;
                    }
                    (r, m) = (r * wr - m * wi, r * wi + m * wr);
                }
            }
        }
    }

    public enum Zone { None, Yellow, Red }

    /// <summary>С чем сравнивать: записанное «до». Пороги зон это оно, умноженное на коэффициент.</summary>
    public sealed class Reference
    {
        public const int Count = 4;
        public static readonly string[] Names = { "Спектр, мм/с", "Огибающая", "Спектр огибающей", "Общий уровень, мм/с" };
        private const int Wide = 3;            // линий в каждую сторону: обороты немного плывут
        private const double Floor = .1;       // линии тише этой доли самой высокой не сравниваются: их кратность ничего не значит

        private const double Swing = .01;      // огибающая, которая меняется меньше чем на эту долю, это просто шум

        public readonly Spectra Was; public readonly double[] Velocity, EnvelopeLines;       // линии с запасом на обороты

        public Reference(Spectra was) { Was = was; Velocity = Wider(was.Velocity, 0); EnvelopeLines = Wider(was.EnvelopeLines, was.EnvelopePeak * Swing); }

        private static double[] Wider(double[] max, double least)
        {
            double floor = Math.Max(max.Max() * Floor, least); var wide = new double[max.Length];
            for (int i = 0; i < max.Length; i++)
            {
                double m = floor; for (int j = Math.Max(0, i - Wide); j <= Math.Min(max.Length - 1, i + Wide); j++) m = Math.Max(m, max[j]);
                wide[i] = m;
            }
            return wide;
        }

        /// <summary>Во сколько раз сигнал сейчас больше записанного и на какой линии (-1, если это не спектр).</summary>
        public (double Ratio, int Line)[] Compare(Spectra s) => new[] { Lines(s.Velocity, Velocity), (s.EnvelopePeak / Math.Max(Was.EnvelopePeak, 1e-9), -1), Lines(s.EnvelopeLines, EnvelopeLines), (s.VelocityRms / Math.Max(Was.VelocityRms, 1e-9), -1) };

        private static (double, int) Lines(double[] now, double[] was)
        {
            double best = 0; int at = 0;
            for (int i = 0; i < now.Length; i++) { double r = now[i] / Math.Max(was[i], 1e-9); if (r > best) { best = r; at = i; } }
            return (best, at);
        }
    }

    /// <summary>Жёлтая и красная зона: порог держится секунду, предупреждение держится 3 с.</summary>
    public sealed class Trigger
    {
        private const int Sure = 4, Hold = 12;      // результатов по 0,25 с
        private readonly int[] _yellow = new int[Reference.Count], _red = new int[Reference.Count], _hold = new int[Reference.Count];
        private readonly Zone[] _zone = new Zone[Reference.Count];
        public (double Ratio, int Line)[] Now { get; private set; }
        public Zone Zone => _zone.Max();
        /// <summary>Что вышло за порог сильнее всего.</summary>
        public int Which => Array.IndexOf(_zone, Zone);

        public void Push((double Ratio, int Line)[] now, double[] yellow, double[] red)
        {
            Now = now;
            for (int i = 0; i < now.Length; i++)
            {
                _yellow[i] = now[i].Ratio > yellow[i] ? _yellow[i] + 1 : 0; _red[i] = now[i].Ratio > red[i] ? _red[i] + 1 : 0;
                var z = _red[i] >= Sure ? Zone.Red : _yellow[i] >= Sure ? Zone.Yellow : Zone.None;
                if (z >= _zone[i]) { _zone[i] = z; _hold[i] = Hold; } else if (--_hold[i] <= 0) { _zone[i] = z; _hold[i] = Hold; }
            }
        }
    }
}
