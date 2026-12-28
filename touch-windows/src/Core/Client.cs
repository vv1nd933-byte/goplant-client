using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>Соединение с датчиком. События приходят из фонового потока.</summary>
    public sealed class WiserClient : IDisposable
    {
        private readonly FrameDecoder _decoder = new FrameDecoder();
        private readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _sendLock = new object(), _rawLock = new object();
        private TcpClient _tcp;
        private NetworkStream _stream;
        private Stream _raw;
        private volatile bool _closed;
        private int _dataLogged;

        public int Version { get; private set; } = 1;
        public uint? Serial { get; private set; }
        public int Type { get; private set; }
        public double? Battery { get; private set; }
        public double? Calibration { get; private set; }
        public bool Recording { get; private set; }
        public int BadBlocks { get; private set; }
        public double GPerCount => (Calibration ?? Protocol.DefaultCalibration) / Protocol.Sensitivity;

        public event Action<string> Log;
        public event Action InfoChanged;
        public event Action<short[][]> Data;
        /// <summary>true: датчик просит начать запись, false: остановить.</summary>
        public event Action<bool> RecordRequested;
        /// <summary>Соединение потеряно не по нашей инициативе.</summary>
        public event Action<string> Lost;

        /// <summary>Подключиться и дождаться, пока датчик представится.</summary>
        public async Task ConnectAsync(string host, int port, int timeoutMs = 8000)
        {
            Write($"Подключение к {host}:{port}");
            // Привязка к адресу в сети датчика: иначе VPN или второй адаптер могут забрать соединение себе.
            var own = Network.Local(host); Write("свой адрес в сети датчика: " + (own?.ToString() ?? "нет"));
            _tcp = own == null ? new TcpClient(AddressFamily.InterNetwork) : new TcpClient(new System.Net.IPEndPoint(own, 0)); _tcp.NoDelay = true; _tcp.ReceiveBufferSize = 1 << 20;
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try { await _tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw new TimeoutException($"{host}:{port} не отвечает."); }
            }
            Write("подтверждать каждый пакет: " + SteadyWifi.QuickAck(_tcp.Client));
            _stream = _tcp.GetStream();
            Write("TCP открыт, ждём датчик");
            _ = Task.Factory.StartNew(ReadLoop, TaskCreationOptions.LongRunning);
            if (await Task.WhenAny(_ready.Task, Task.Delay(timeoutMs)).ConfigureAwait(false) != _ready.Task)
                throw new TimeoutException("Соединение открыто, но датчик не представился. Возможно, к нему уже подключён телефон.");
            await _ready.Task.ConfigureAwait(false);
        }

        /// <summary>Копировать все принятые байты в поток (null выключает).</summary>
        public void CaptureRaw(Stream s) { lock (_rawLock) _raw = s; }

        public void Start(int rate, int rangeCode)
        {
            var cmd = Protocol.StartCommand(Version, rate, rangeCode);
            _dataLogged = 0;
            Recording = true;
            Send(cmd, Version >= 3 ? $"старт, {rate} Гц, код диапазона {rangeCode}" : "старт");
        }

        public void Stop()
        {
            if (!Recording) return;
            Recording = false;
            Send(Protocol.StopCommand(Version), "стоп");
        }

        private void Send(byte[] b, string what)
        {
            Write($"→ {Hex(b, 16)}  ({what})");
            lock (_sendLock) _stream.Write(b, 0, b.Length);
        }

        private void ReadLoop()
        {
            var buf = new byte[65536];
            string reason = "Датчик закрыл соединение.";
            try
            {
                int n;
                while ((n = _stream.Read(buf, 0, buf.Length)) > 0)
                {
                    lock (_rawLock) _raw?.Write(buf, 0, n);
                    foreach (var f in _decoder.Feed(buf, n)) Handle(f);
                }
            }
            catch (Exception ex) { reason = ex.Message; }
            if (_closed) return;
            Recording = false;
            Write("Соединение потеряно: " + reason);
            if (!_ready.TrySetException(new IOException(reason))) Lost?.Invoke(reason);
        }

        private void Handle(Frame f)
        {
            var p = f.Payload;
            if (f.Command == Cmd.Data)
            {
                var ch = Protocol.SplitChannels(p, Type);
                if (_dataLogged < 2) { _dataLogged++; Write($"← 1 отсчёты, {p.Length} байт: {Hex(p, 32)}"); }
                if (ch == null) { if (BadBlocks++ < 5) Write($"Блок неверной длины: {p.Length} байт"); return; }
                Data?.Invoke(ch);
                return;
            }
            if (f.Command != Cmd.KeepAlive || !_ready.Task.IsCompleted)
                Write($"← {(f.Command == Cmd.Upgrade ? "05" : f.Command.ToString())} {Cmd.Name(f.Command)}{(p.Length > 0 ? ": " + Hex(p, 64) : "")}");
            switch (f.Command)
            {
                case Cmd.Upgrade:
                    Version = 2;
                    Send(new byte[] { 5 }, "согласие на v2");
                    break;
                case Cmd.KeepAlive:
                    if (!_decoder.Framed) _ready.TrySetResult(true);
                    break;
                case Cmd.Version when p.Length >= 1: Version = p[0]; InfoChanged?.Invoke(); break;
                case Cmd.Id when p.Length >= 6:
                    Serial = BinaryPrimitives.ReadUInt32LittleEndian(p);
                    Type = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4));
                    _ready.TrySetResult(true);
                    InfoChanged?.Invoke();
                    break;
                case Cmd.Battery when p.Length >= 2:
                    Battery = BinaryPrimitives.ReadUInt16LittleEndian(p) / 1000.0; InfoChanged?.Invoke(); break;
                case Cmd.Calibration when p.Length >= 4:
                    double c = BinaryPrimitives.ReadSingleLittleEndian(p);
                    if (double.IsFinite(c) && c > 0) { Calibration = c; InfoChanged?.Invoke(); }
                    else Write("Калибровка не похожа на число, пропущена");
                    break;
                case Cmd.StartRequest: RecordRequested?.Invoke(true); break;
                case Cmd.StopRequest: RecordRequested?.Invoke(false); break;
            }
        }

        private void Write(string s) => Log?.Invoke(s);

        public static string Hex(byte[] b, int max)
        {
            string s = BitConverter.ToString(b, 0, Math.Min(b.Length, max)).Replace('-', ' ');
            return b.Length > max ? s + " …" : s;
        }

        public void Dispose()
        {
            if (_closed) return;
            try { if (_stream != null) Stop(); } catch { }
            _closed = true;
            CaptureRaw(null);
            _tcp?.Dispose();
        }
    }
}
