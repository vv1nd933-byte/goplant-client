using System;
using System.Collections.Generic;
using System.Linq;

namespace Kasanie
{
    // Расчёт для вала, который крутят рукой, тот же, что в touch-android/assets/index.html (блок detector). Менять только вместе:
    // tests/compare.js сравнивает обе версии кадр за кадром. Расчёт для работающего насоса (Track, Usual, Running) пока только здесь.
    public static class Detector
    {
        /// <summary>Полосы, Гц. Первая нужна только чтобы слышать, крутится ли вал.</summary>
        public static readonly double[][] Bands = { new double[] { 60, 400 }, new double[] { 1000, 2500 }, new double[] { 2500, 5000 }, new double[] { 5000, 10000 } };
        public const double Frame = .05;            // с
        public const int Window = 10, Long = 5;     // касание: не меньше Long громких кадров из Window
        public const double Fall = 8;               // дБ; кадры настолько тише самого громкого в окне считаются его звоном
        public const double Fade = 4;               // дБ; звук, который настолько ослаб за окно, это хвост сильного удара
        public const double Jump = 20;              // дБ; такой скачок это стук,
        public const int Deaf = 10;                 // и столько кадров после него могут быть звоном или перегрузкой датчика
        public const int Repeat = 3; public const double RepeatSec = 20;   // столько коротких звуков за столько секунд: возможно, касание раз в оборот
        public const double Hold = 1.5;             // с держится сообщение о касании

        // Работающий насос: шум громкий, но ровный, поэтому касание видно как шум, который усиливается раз в оборот.
        public const double Fine = .01;             // с, кадр
        public const int Span = 400, Step = 25;     // кадров в окне (4 с) и между двумя результатами (0,25 с)
        public const int Bins = 8;                  // частей оборота
        public const double Drift = .04;            // настолько настоящие обороты могут отличаться от введённых
        public const int Sure = 3;                  // столько результатов подряд это касание
        public const double HoldRunning = 3;        // с держится сообщение о касании

        public static double Part(double[] sorted, double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(sorted.Length * p))];
        public static double[] Sorted(IEnumerable<double> a) { var s = a.ToArray(); Array.Sort(s); return s; }
    }

    /// <summary>Отсчёты трёх осей в уровни по полосам, дБ относительно 1 g, один кадр за 50 мс (или Fine).</summary>
    public sealed class Levels
    {
        private readonly int _size, _settle;
        private readonly double[][][] _sos;
        private double[][][] _z;
        private double[] _sum, _first;
        private int _n, _skip;
        public double G;

        public Levels(int rate, double g, double frame = Detector.Frame)
        {
            G = g; _size = (int)Math.Round(rate * frame); _settle = (int)Math.Round(.2 / frame);
            _sos = Detector.Bands.Select(b => { var h = Section(true, b[0], rate); var l = Section(false, b[1], rate); return new[] { h, h, l, l }; }).ToArray();
            Reset();
        }

        internal static double[] Section(bool high, double f, double rate)
        {
            double w = 2 * Math.PI * f / rate, c = Math.Cos(w), q = Math.Sin(w) / Math.Sqrt(2), k = high ? (1 + c) / 2 : (1 - c) / 2, a = 1 + q;
            return new[] { k / a, (high ? -2 : 2) * k / a, k / a, -2 * c / a, (1 - q) / a };
        }

        public void Reset()
        {
            _z = Detector.Bands.Select(_ => new[] { new double[8], new double[8], new double[8] }).ToArray();
            _sum = new double[Detector.Bands.Length]; _n = 0; _first = null; _skip = _settle;   // фильтры успокаиваются
        }

        public void Push(short[][] c, Action<double[]> ready)
        {
            int len = c[0].Length;
            if (len == 0) return;
            _first ??= new double[] { c[0][0], c[1][0], c[2][0] };
            for (int from = 0; from < len;)
            {
                int to = Math.Min(len, from + _size - _n);
                for (int b = 0; b < _sos.Length; b++)
                {
                    double e = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        var x = c[k]; var z = _z[b][k]; double o = _first[k];
                        for (int i = from; i < to; i++)
                        {
                            double v = x[i] - o;
                            for (int s = 0; s < 4; s++)
                            {
                                var q = _sos[b][s]; double y = q[0] * v + z[2 * s];
                                z[2 * s] = q[1] * v - q[3] * y + z[2 * s + 1];
                                z[2 * s + 1] = q[2] * v - q[4] * y;
                                v = y;
                            }
                            e += v * v;
                        }
                    }
                    _sum[b] += e;
                }
                _n += to - from; from = to;
                if (_n < _size) continue;
                if (_skip > 0) _skip--;
                else ready(_sum.Select(e => 10 * Math.Log10(e / _size * G * G + 1e-12)).ToArray());
                Array.Clear(_sum); _n = 0;
            }
        }
    }

    /// <summary>Как звучит тишина и вращение вала, пока зазор заведомо есть.</summary>
    public sealed class Background
    {
        public readonly double[] Quiet, Mid, High, Limit;
        public readonly int Ear;               // полоса, где вращение слышно лучше всего
        public readonly double Rise;
        public readonly bool HearsTurning, Uneven;

        public Background(IReadOnlyList<double[]> quiet, IReadOnlyList<double[]> turning)
        {
            int n = Detector.Bands.Length;
            Quiet = new double[n]; Mid = new double[n]; High = new double[n]; Limit = new double[n];
            Rise = double.NegativeInfinity;
            for (int b = 0; b < n; b++)
            {
                int k = b;
                Quiet[b] = Detector.Part(Detector.Sorted(quiet.Select(l => l[k])), .5);
                var t = Detector.Sorted(turning.Select(l => l[k]));
                Mid[b] = Detector.Part(t, .5); High[b] = Detector.Part(t, .95);
                Limit[b] = Math.Max(Mid[b] + 8, High[b] + 4);
                if (Mid[b] - Quiet[b] > Rise) { Rise = Mid[b] - Quiet[b]; Ear = b; }
                if (b > 0 && High[b] - Mid[b] > 12) Uneven = true;
            }
            HearsTurning = Rise >= 4;
        }
    }

    public enum Heard { Clean, Still, Knock, Repeat, Touch, Louder, Quieter }

    public sealed class Contact
    {
        private sealed class Item { public double[] L; public bool Ringing; }
        private readonly Background _bg;
        private List<Item> _frames = new List<Item>();
        private readonly Queue<double> _slow = new Queue<double>();
        private readonly List<double> _shorts = new List<double>();
        private int _deaf, _cold; private double _touchAt = -1e9, _runAt; private bool _run, _runLong;

        public int Frames { get; private set; }
        public int Touches { get; private set; }
        public int Turned { get; private set; }
        public double Over { get; private set; }     // дБ над порогом
        public Heard State { get; private set; }

        public Contact(Background bg) { _bg = bg; }

        /// <summary>Часть отсчётов потеряна.</summary>
        public void Gap() { _frames.Clear(); _run = false; _slow.Clear(); }

        public Heard Push(double[] l)
        {
            var limit = _bg.Limit; double t = Frames++ * Detector.Frame; int n = _frames.Count;
            if (n > 1)
                for (int b = 1; b < l.Length; b++)
                    if (l[b] > limit[b] && l[b] - Math.Min(_frames[n - 1].L[b], _frames[n - 2].L[b]) > Detector.Jump) _deaf = Detector.Deaf;
            _frames.Add(new Item { L = l, Ringing = _deaf-- > 0 });
            if (_frames.Count > Detector.Window) _frames.RemoveAt(0);

            var calm = _frames.Where(f => !f.Ringing).Select(f => f.L).ToArray(); int half = calm.Length / 2;
            double over = -1e9; bool lasts = false;
            for (int b = 1; b < l.Length; b++)
            {
                int k = b;
                over = Math.Max(over, l[b] - limit[b]);
                if (calm.Length < Detector.Long) continue;
                double top = calm.Max(f => f[k]);
                if (calm.Count(f => f[k] > limit[k] && f[k] > top - Detector.Fall) >= Detector.Long
                    && calm.Skip(calm.Length - half).Average(f => f[k]) > calm.Take(half).Average(f => f[k]) - Detector.Fade) lasts = true;
            }
            if (over > 0) { _cold = 0; if (!_run) { _run = true; _runAt = t; _runLong = false; } } else _cold++;
            if (lasts) { if (t - _touchAt > Detector.Hold) Touches++; _touchAt = t; if (_run) _runLong = true; }
            if (_run && _cold >= 3) { if (!_runLong) _shorts.Add(_runAt); _run = false; }
            _shorts.RemoveAll(s => t - s >= Detector.RepeatSec);

            _slow.Enqueue(l[_bg.Ear]); if (_slow.Count > 30) _slow.Dequeue();
            bool turning = !_bg.HearsTurning || Detector.Part(Detector.Sorted(_slow), .5) > _bg.Quiet[_bg.Ear] + _bg.Rise / 3 || over > 0;
            if (turning) Turned++;
            Over = over;
            return State = t - _touchAt < Detector.Hold ? Heard.Touch
                : _shorts.Count >= Detector.Repeat ? Heard.Repeat
                : over > 0 || _shorts.Count > 0 && t - _shorts[^1] < Detector.Hold ? Heard.Knock
                : turning ? Heard.Clean : Heard.Still;
        }
    }

    /// <summary>Складывает шум по обороту вала. Медиана по оборотам убирает стуки, которые не повторяются.</summary>
    public sealed class Track
    {
        /// <summary>Уровень, дБ, и биение раз в оборот как доля уровня: расход меняет первое, касание ещё и второе.</summary>
        public sealed class Result
        {
            public readonly double[] Level = new double[Detector.Bands.Length - 1], Swing = new double[Detector.Bands.Length - 1];
            public bool Fell = true;    // последняя секунда намного тише первой: насос останавливается
        }

        private readonly double _turnsPerSec;
        private readonly List<double[]> _e = new List<double[]>();
        private int _n;

        public Track(double rpm) { _turnsPerSec = rpm / 60; }
        public void Reset() { _e.Clear(); _n = 0; }

        /// <summary>null, пока нет нового результата.</summary>
        public Result Push(double[] l)
        {
            const int span = Detector.Span, quarter = span / 4;
            _e.Add(l.Skip(1).Select(v => Math.Pow(10, v / 10)).ToArray()); if (_e.Count > span) _e.RemoveAt(0);
            if (++_n % Detector.Step != 0 || _e.Count < span) return null;
            var r = new Result();
            for (int b = 0; b < r.Level.Length; b++)
            {
                int k = b; var x = _e.Select(v => v[k]).ToArray(); double mid = Median(x);
                if (Median(x.Skip(span - quarter)) > Median(x.Take(quarter)) / 2) r.Fell = false;
                r.Level[b] = 10 * Math.Log10(x.Skip(span / 2).Average(v => Math.Min(v, 4 * mid)));
                // Между двумя пробами оборотов сдвиг за окно не больше четверти оборота.
                double best = 0; int steps = (int)Math.Ceiling(_turnsPerSec * span * Detector.Fine * Detector.Drift * 4);
                for (int i = -steps; i <= steps; i++) best = Math.Max(best, Beat(x, _turnsPerSec * (1 + Detector.Drift * i / steps) * Detector.Fine));
                r.Swing[b] = best / Math.Pow(10, r.Level[b] / 10);
            }
            return r;
        }

        private static double Median(IEnumerable<double> a) => Detector.Part(Detector.Sorted(a), .5);

        private static double Beat(double[] x, double turnsPerFrame)
        {
            var bins = Enumerable.Range(0, Detector.Bins).Select(_ => new List<double>()).ToArray();
            for (int i = 0; i < x.Length; i++) bins[(int)(i * turnsPerFrame % 1 * Detector.Bins)].Add(x[i]);
            // На некоторых оборотах в часть оборота не попадает ни одного кадра, поэтому считаются только остальные и без среднего.
            var got = Enumerable.Range(0, bins.Length).Where(j => bins[j].Count > 0).Select(j => (Turn: 2 * Math.PI * j / bins.Length, Mid: Median(bins[j]))).ToArray();
            double mean = got.Average(g => g.Mid), re = got.Sum(g => (g.Mid - mean) * Math.Cos(g.Turn)), im = got.Sum(g => (g.Mid - mean) * Math.Sin(g.Turn));
            return 2 * Math.Sqrt(re * re + im * im) / got.Length;
        }
    }

    /// <summary>Обычный шум этого насоса, пока зазор заведомо есть.</summary>
    public sealed class Usual
    {
        public readonly double[] Mid, Rise, Swing;
        public readonly bool Swings;           // шум и без того меняется раз в оборот: возможно, колесо уже задевает
        public bool Hot;                       // датчик перегружен

        public Usual(IReadOnlyList<Track.Result> list)
        {
            int n = list[0].Level.Length; Mid = new double[n]; Rise = new double[n]; Swing = new double[n];
            for (int b = 0; b < n; b++)
            {
                int k = b; Mid[b] = list.Average(r => r.Level[k]);
                Rise[b] = Math.Max(1.5, list.Max(r => Math.Abs(r.Level[k] - Mid[k])) + 1);
                var s = Detector.Sorted(list.Select(r => r.Swing[k]));
                Swing[b] = Math.Max(Math.Max(Detector.Part(s, .95) * 1.2, s[^1] + .04), .08);
                if (Detector.Part(s, .5) > .3) Swings = true;
            }
        }
    }

    public sealed class Running
    {
        private readonly Usual _bg; private readonly Track _track;
        private int _row, _loud; private double _touchAt = -1e9;

        public int Frames { get; private set; }
        public int Touches { get; private set; }
        public double Over { get; private set; }     // дБ над порогом
        public Heard? State { get; private set; }    // null, пока не набралось окно

        public Running(Usual bg, Track track) { _bg = bg; _track = track; _track.Reset(); }

        /// <summary>Часть отсчётов потеряна.</summary>
        public void Gap() { _track.Reset(); _row = _loud = 0; }

        /// <summary>true, когда есть новый результат.</summary>
        public bool Push(double[] l)
        {
            double t = Frames++ * Detector.Fine; var r = _track.Push(l); if (r == null) return false;
            double up = -1e9, above = -1e9, beat = -1e9;
            for (int b = 0; b < r.Level.Length; b++)
            {
                above = Math.Max(above, r.Level[b] - _bg.Mid[b]); up = Math.Max(up, r.Level[b] - _bg.Mid[b] - _bg.Rise[b]);
                beat = Math.Max(beat, 20 * Math.Log10(r.Swing[b] / _bg.Swing[b]));
            }
            Over = Math.Max(beat, up - 6);           // колесо трётся по всему кругу: биения нет, но шум вырос намного
            _row = Over > 0 && !r.Fell ? _row + 1 : 0; _loud = up > 0 ? _loud + 1 : 0;
            if (_row >= Detector.Sure) { if (t - _touchAt > Detector.HoldRunning) Touches++; _touchAt = t; }
            State = t - _touchAt < Detector.HoldRunning ? Heard.Touch : _loud >= Detector.Sure ? Heard.Louder : above < -4 ? Heard.Quieter : Heard.Clean;
            return true;
        }
    }
}
