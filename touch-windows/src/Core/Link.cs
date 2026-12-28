using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>
    /// Непрерывный сигнал с датчика. Wi-Fi датчика замирает на секунды, сигнал копится в датчике и потом приходит вдвое быстрее, без потерь.
    /// Такое отставание проходит само. Если оно не уменьшается, а сигнал нужен свежий, приём начинается заново: очередь датчик при этом
    /// выбрасывает. Если связь пропала, она восстанавливается сама, пока её не закроют.
    /// События приходят из фоновых потоков.
    /// </summary>
    public sealed class Link : IDisposable
    {
        private const int LagMs = 3000, SilentMs = 8000, DrainMs = 15000, FlowMs = 3000, SignalMs = 10000;
        private const double WholeSec = 7;      // с сигнала подряд, раньше которых приём не прерывается: иначе не хватит на спектр
        private readonly object _lock = new object();
        private readonly string _host; private readonly int _port;
        private WiserClient _client;
        private Timer _watch;
        private readonly Wifi _wifi;           // null, если датчик ненастоящий
        private DateTime _joined; private long _signalAt;
        private long _started, _samples, _last, _drained;      // мс по часам Clock, отсчёты
        private double _base;                                  // мс, отставание без очереди: часы датчика и компьютера немного расходятся
        private long _flowAt, _flowLag;                        // с какого времени данные идут без перерывов и какое было отставание
        private volatile bool _waiting, _closed; private int _restarting;
        private long _logAt, _logSamples, _logGap, _logWork;
        private static long Clock => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        public int Rate { get; private set; }
        /// <summary>Сколько раз приём начинался заново.</summary>
        public int Late { get; private set; }
        /// <summary>Связь восстанавливается, данных нет.</summary>
        public bool Waiting => _waiting;
        public bool Silent => !_waiting && Clock - Interlocked.Read(ref _last) > 700;
        /// <summary>Чем занята, пока нет соединения.</summary>
        public string Doing { get; private set; } = "";
        /// <summary>Сигнал Wi-Fi в процентах, если известен.</summary>
        public int? Signal { get; private set; }
        /// <summary>Сколько раз за минуту Windows искала сети.</summary>
        public int Scans => _wifi?.Scans ?? 0;
        /// <summary>На сколько секунд сигнал отстаёт.</summary>
        public double LagSec { get { lock (_lock) return _started == 0 ? 0 : Math.Max(0, Lag / 1000d); } }
        /// <summary>Какая часть сигнала доходит вовремя, за последнюю секунду.</summary>
        public double Share { get; private set; } = 1;
        public uint? Serial => _client?.Serial;
        public double? Battery => _client?.Battery;

        public event Action<short[][], double> Samples;
        public event Action Gap;
        public event Action<string> Lost;
        public event Action<string> Log;

        public Link(string host, int port)
        {
            _host = host; _port = port; if (!System.Net.IPAddress.IsLoopback(System.Net.IPAddress.Parse(host))) _wifi = new Wifi(s => Log?.Invoke(s));
        }

        private long Lag => Clock - _started - _samples * 1000 / Rate - (long)_base;

        public async Task Open()
        {
            _wifi?.Open(); await Reach(20).ConfigureAwait(false);
            var c = await Dial().ConfigureAwait(false);
            // 24 кГц вдвое уменьшает поток: на 48 Wi-Fi часто не успевает.
            Rate = c.Version >= 3 ? 24000 : 48000;
            Log?.Invoke($"протокол v{c.Version}, частота {Rate} Гц");
        }

        /// <summary>Начать приём. Отдельно от Open, чтобы сначала узнать частоту.</summary>
        public void Start()
        {
            Begin(); _logAt = Clock;
            _watch = new Timer(_ => Watch(), null, 100, 100);
        }

        // Компьютер должен быть в сети датчика и получить в ней адрес.
        private async Task Reach(double sec)
        {
            if (_wifi == null || Network.Local(_host) != null) return;
            Doing = "Подключаю компьютер к Wi-Fi датчика…"; await _wifi.Join().ConfigureAwait(false); _joined = DateTime.UtcNow;
            if (_closed) return;
            Doing = "Жду адрес от Wi-Fi датчика, до 20 секунд…"; await Network.Wait(_host, sec).ConfigureAwait(false);
        }

        private async Task<WiserClient> Dial()
        {
            Doing = "Ищу датчик…";
            var c = new WiserClient();
            c.Log += s => Log?.Invoke(s);
            c.Data += d => Receive(c, d);
            c.Lost += why => { if (c == _client) Repair("соединение закрыто: " + why); };
            try
            {
                await c.ConnectAsync(_host, _port).ConfigureAwait(false);
                if (c.Type != 0) throw new InvalidOperationException("Это не WiSER 3X. Нужен трёхосевой датчик.");
            }
            catch { c.Dispose(); throw; }
            lock (_lock) { if (_closed) { c.Dispose(); throw new OperationCanceledException(); } _client = c; }
            _wifi?.Steady(); return c;
        }

        private void Begin()
        {
            lock (_lock) { _started = 0; _samples = 0; _base = 0; }
            Interlocked.Exchange(ref _last, Clock);
            _waiting = false;
            _client.Start(Rate, Protocol.RangeCodeAuto);
        }

        private void Receive(WiserClient c, short[][] d)
        {
            long now = Clock; long gap = now - Interlocked.Exchange(ref _last, now);
            if (c != _client || _waiting || _closed) return;
            lock (_lock)
            {
                bool first = _started == 0; if (first) _started = now - d[0].Length * 1000 / Rate;
                _samples += d[0].Length; _drained += d[0].Length; _logSamples += d[0].Length; _logGap = Math.Max(_logGap, gap);
                _base += first ? 0 : gap * .002; if (Lag < 0) _base += Lag;
                if (first || gap > 500) { _flowAt = now; _flowLag = Lag; }
            }
            Samples?.Invoke(d, c.GPerCount);
            Interlocked.Add(ref _logWork, Clock - now);
        }

        private void Watch()
        {
            if (_closed) return;
            Note();
            if (_waiting || _restarting != 0) return;
            if (Clock - Interlocked.Read(ref _last) > SilentMs) { Repair("датчик молчит"); return; }
            bool stuck = false; long lag;
            lock (_lock)
            {
                long now = Clock; lag = _started == 0 ? 0 : Lag;
                // Пока данные не идут, ждём: очередь может дойти сама, или сработает SilentMs.
                if (now - _last < 200 && now - _flowAt > FlowMs) { stuck = lag > LagMs && lag > _flowLag - 300 && _samples > WholeSec * Rate; _flowAt = now; _flowLag = lag; }
            }
            if (stuck) _ = Catch(lag);
        }

        private void Note()
        {
            long now = Clock; if (now - _logAt < 1000) return;
            double sec = (now - _logAt) / 1000d; long got, gap, work, lag;
            lock (_lock) { got = _logSamples; gap = _logGap; _logSamples = _logGap = 0; lag = _started == 0 ? 0 : Lag; }
            if (_wifi != null && now - _signalAt >= SignalMs) { _signalAt = now; Signal = _wifi.Now()?.Signal; Log?.Invoke($"сигнал Wi-Fi {Signal} %"); }
            work = Interlocked.Exchange(ref _logWork, 0); _logAt = now; Share = got / sec / Rate;
            Log?.Invoke($"дошло {100 * Share:0} %, отставание {lag} мс, перерыв до {gap} мс, обработка {work} мс");
        }

        // Остановить датчик, принять то, что он ещё дошлёт, и начать снова.
        private async Task Catch(long lag)
        {
            if (Interlocked.CompareExchange(ref _restarting, 1, 0) != 0) return;
            try
            {
                lock (_lock) _drained = 0;
                long from = Clock; _client.Stop(); Interlocked.Exchange(ref _last, from);
                while (!_closed && !_waiting && Clock - Interlocked.Read(ref _last) <= 300 && Clock - from < DrainMs) await Task.Delay(30).ConfigureAwait(false);
                if (_closed || _waiting) return;
                double queue; lock (_lock) queue = _drained * 1000d / Rate;
                Log?.Invoke($"приём заново: отставание {lag} мс, после остановки дошло {queue:0} мс за {Clock - from} мс");
                Late++; Gap?.Invoke(); Begin();
            }
            catch (Exception ex) { Repair("перезапуск: " + ex.Message); }
            finally { Interlocked.Exchange(ref _restarting, 0); }
        }

        // Связь пропала: пробовать, пока не получится. Датчик не сразу замечает, что прежнее соединение закрыто.
        private async void Repair(string why)
        {
            lock (_lock) { if (_closed || _waiting) return; _waiting = true; }
            Log?.Invoke("связь пропала, " + why); Late++; Gap?.Invoke();
            for (int i = 0; !_closed; i++)
                try
                {
                    _client.Dispose(); Doing = "Ищу датчик…"; await Task.Delay(Math.Min(500 + 500 * i, 3000)).ConfigureAwait(false); if (_closed) return;
                    // Только что вернулись к датчику, а компьютер снова в другой сети: её выбрал человек, спорить не надо.
                    var other = _wifi?.Now();
                    if (other != null && !Wifi.IsSensor(other.Value.Ssid) && (DateTime.UtcNow - _joined).TotalSeconds < 60 && _joined != default && i == 0)
                    { Fail("Компьютер перешёл в другую сеть Wi-Fi. Чтобы вернуться, нажмите «Подключить датчик».", true); return; }
                    await Reach(10).ConfigureAwait(false); if (_closed) return;
                    await Dial().ConfigureAwait(false); Begin(); return;
                }
                catch (Exception ex) { Log?.Invoke($"попытка {i + 1}: {ex.Message}"); }
        }

        private void Fail(string text, bool stay)
        {
            lock (_lock) if (_closed) return;
            Log?.Invoke(text); if (stay) _wifi?.Forget(); Dispose();
            Lost?.Invoke(text);
        }

        public void Dispose()
        {
            WiserClient c;
            lock (_lock) { if (_closed) return; _closed = true; c = _client; }
            _watch?.Dispose(); c?.Dispose(); _wifi?.Dispose();
        }
    }
}
