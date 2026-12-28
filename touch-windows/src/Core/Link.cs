using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>
    /// Непрерывный сигнал с датчика. Если Wi-Fi не успевает, сигнал копится в датчике и приходит всё позже. Старый сигнал опасен,
    /// поэтому время от времени датчик останавливается, очередь принимается до конца и приём начинается заново. Между остановками
    /// всегда проходит достаточно времени на целый спектр. Если связь пропала, она восстанавливается сама.
    /// События приходят из фоновых потоков.
    /// </summary>
    public sealed class Link : IDisposable
    {
        private const int LagMs = 800, SilentMs = 2500, DrainMs = 15000, Tries = 6;
        private const double WholeSec = 7, WholeCalmSec = 20;   // с сигнала подряд, раньше которых приём не прерывается: под контролем и до него
        private readonly object _lock = new object();
        private readonly string _host; private readonly int _port;
        private WiserClient _client;
        private Timer _watch;
        private SteadyWifi _wifi;
        private long _started, _samples, _last, _drained;      // мс по часам Clock, отсчёты
        private double _pace = 1;                              // настоящая частота датчика относительно заявленной
        private volatile bool _waiting, _closed; private int _restarting;
        private long _logAt, _logSamples, _logGap, _logWork;
        private static long Clock => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        public int Rate { get; private set; }
        /// <summary>Сколько раз приём начинался заново.</summary>
        public int Late { get; private set; }
        /// <summary>Связь восстанавливается, данных нет.</summary>
        public bool Waiting => _waiting;
        public bool Silent => !_waiting && Clock - Interlocked.Read(ref _last) > 700;
        /// <summary>Сейчас важна свежесть: идёт контроль или проверка.</summary>
        public volatile bool Urgent;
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

        public Link(string host, int port) { _host = host; _port = port; }

        private long Lag => Clock - _started - (long)(_samples * 1000 / (Rate * _pace));

        public async Task Open()
        {
            _wifi = new SteadyWifi(); Log?.Invoke("потоковый режим Wi-Fi: " + _wifi.Begin());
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

        private async Task<WiserClient> Dial()
        {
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
            return c;
        }

        private void Begin()
        {
            lock (_lock) { _started = 0; _samples = 0; }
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
                if (_started == 0) _started = now - d[0].Length * 1000 / Rate;
                _samples += d[0].Length; _drained += d[0].Length; _logSamples += d[0].Length; _logGap = Math.Max(_logGap, gap);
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
            long lag, samples; lock (_lock) { lag = _started == 0 ? 0 : Lag; samples = _samples; }
            // Пока данные не идут, ждём: отставание станет видно, когда они придут, или сработает SilentMs.
            if (lag > LagMs && samples > (Urgent ? WholeSec : WholeCalmSec) * Rate && Clock - Interlocked.Read(ref _last) < 200) _ = Catch(lag);
        }

        private void Note()
        {
            long now = Clock; if (now - _logAt < 1000) return;
            double sec = (now - _logAt) / 1000d; long got, gap, work, lag;
            lock (_lock) { got = _logSamples; gap = _logGap; _logSamples = _logGap = 0; lag = _started == 0 ? 0 : Lag; }
            work = Interlocked.Exchange(ref _logWork, 0); _logAt = now; Share = got / sec / Rate;
            Log?.Invoke($"дошло {100 * Share:0} %, отставание {lag} мс, перерыв до {gap} мс, обработка {work} мс");
        }

        // Остановить датчик, принять очередь до конца и начать снова. Пока очередь идёт, это обычный сигнал.
        private async Task Catch(long lag)
        {
            if (Interlocked.CompareExchange(ref _restarting, 1, 0) != 0) return;
            try
            {
                double pace; lock (_lock) { pace = _samples * 1000d / Rate / Math.Max(1, Clock - _started); _drained = 0; }
                long from = Clock; _client.Stop(); Interlocked.Exchange(ref _last, from);
                while (!_closed && !_waiting && Clock - Interlocked.Read(ref _last) <= 300 && Clock - from < DrainMs) await Task.Delay(30).ConfigureAwait(false);
                if (_closed || _waiting) return;
                double queue; lock (_lock) queue = _drained * 1000d / Rate;
                // Очереди не было: датчик сам шлёт медленнее заявленного, и это не отставание.
                if (queue < lag * .3) { _pace = Math.Max(.5, pace * .998); Log?.Invoke($"очереди нет ({queue:0} мс из {lag}), датчик шлёт {100 * pace:0.0} % заявленной частоты"); }
                else Log?.Invoke($"очередь {queue:0} мс принята за {Clock - from} мс");
                Late++; Gap?.Invoke(); Begin();
            }
            catch (Exception ex) { Repair("перезапуск: " + ex.Message); }
            finally { Interlocked.Exchange(ref _restarting, 0); }
        }

        // Связь пропала: несколько попыток с паузами. Датчик не сразу замечает, что прежнее соединение закрыто.
        private async void Repair(string why)
        {
            lock (_lock) { if (_closed || _waiting) return; _waiting = true; }
            Log?.Invoke("связь пропала, " + why); Late++; Gap?.Invoke();
            string last = why;
            for (int i = 0; i < Tries && !_closed; i++)
                try
                {
                    _client.Dispose(); await Task.Delay(500 + 500 * i).ConfigureAwait(false); if (_closed) return;
                    await Dial().ConfigureAwait(false); Begin(); return;
                }
                catch (Exception ex) { last = ex.Message; Log?.Invoke($"попытка {i + 1}: {last}"); }
            if (!_closed) Fail("Связь с датчиком пропала и не восстановилась. Подключитесь ещё раз. (" + last + ")");
        }

        private void Fail(string text)
        {
            lock (_lock) if (_closed) return;
            Log?.Invoke(text); Dispose();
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
