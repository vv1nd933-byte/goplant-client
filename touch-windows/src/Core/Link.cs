using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>
    /// Непрерывный сигнал с датчика. Старый сигнал здесь опасен: если Wi-Fi не успевает, очередь сбрасывается.
    /// События приходят из фоновых потоков.
    /// </summary>
    public sealed class Link : IDisposable
    {
        private const int LagMs = 800, SilentMs = 3000;
        private readonly object _lock = new object();
        private readonly string _host; private readonly int _port;
        private WiserClient _client;
        private Timer _watch;
        private long _started, _samples, _last;      // мс по часам Clock
        private volatile bool _waiting, _closed;
        private static long Clock => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        public int Rate { get; private set; }
        public int Late { get; private set; }
        /// <summary>Очередь сбрасывается, свежих данных пока нет.</summary>
        public bool Waiting => _waiting;
        public bool Silent => !_waiting && Clock - Interlocked.Read(ref _last) > 700;
        public uint? Serial => _client?.Serial;
        public double? Battery => _client?.Battery;

        public event Action<short[][], double> Samples;
        public event Action Gap;
        public event Action<string> Lost;

        public Link(string host, int port) { _host = host; _port = port; }

        public async Task Open()
        {
            var c = await Dial().ConfigureAwait(false);
            // 24 кГц вдвое уменьшает поток: на 48 Wi-Fi часто не успевает.
            Rate = c.Version >= 3 ? 24000 : 48000;
        }

        /// <summary>Начать приём. Отдельно от Open, чтобы сначала узнать частоту.</summary>
        public void Start()
        {
            Begin();
            _watch = new Timer(_ => Watch(), null, 100, 100);
        }

        private async Task<WiserClient> Dial()
        {
            var c = new WiserClient();
            c.Data += d => Receive(c, d);
            c.Lost += _ => { if (c == _client && !_waiting) Fail("Связь с датчиком прервалась. Подключитесь ещё раз."); };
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
            Interlocked.Exchange(ref _last, Clock);
            if (c != _client || _waiting || _closed) return;
            lock (_lock) { if (_started == 0) _started = Clock - d[0].Length * 1000 / Rate; _samples += d[0].Length; }
            Samples?.Invoke(d, c.GPerCount);
        }

        private void Watch()
        {
            if (_closed || _waiting) return;
            if (Clock - Interlocked.Read(ref _last) > SilentMs) { Fail("Датчик перестал присылать данные. Подключитесь ещё раз."); return; }
            long lag; lock (_lock) lag = _started == 0 ? 0 : Clock - _started - _samples * 1000 / Rate;
            // Пока данные не идут, ждём: отставание станет видно, когда они придут, или сработает SilentMs.
            if (lag > LagMs && Clock - Interlocked.Read(ref _last) < 200) { _waiting = true; Late++; _ = Restart(); }
        }

        private async Task Restart()
        {
            try
            {
                Gap?.Invoke();
                _client.Stop();
                long from = Clock; Interlocked.Exchange(ref _last, from);
                while (Clock - Interlocked.Read(ref _last) <= 200 && Clock - from < 1200) await Task.Delay(40).ConfigureAwait(false);
                if (_closed) return;
                if (Clock - Interlocked.Read(ref _last) <= 200) { _client.Dispose(); await Task.Delay(300).ConfigureAwait(false); await Dial().ConfigureAwait(false); }
                if (!_closed) Begin();
            }
            catch (Exception ex) when (!_closed) { Fail("Датчик не отвечает. Подключитесь ещё раз. (" + ex.Message + ")"); }
            catch (Exception) { }
        }

        private void Fail(string text)
        {
            lock (_lock) if (_closed) return;
            Dispose();
            Lost?.Invoke(text);
        }

        public void Dispose()
        {
            WiserClient c;
            lock (_lock) { if (_closed) return; _closed = true; c = _client; }
            _watch?.Dispose(); c?.Dispose();
        }
    }
}
