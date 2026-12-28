using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Kasanie
{
    /// <summary>Поддельный WiSER 3X для «Демо» и проверок: звуки придуманы.</summary>
    public sealed class Emulator : IDisposable
    {
        public enum Sound { Quiet, Turn, Rub, Run, RunRub, RunLoud }
        private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        private volatile bool _stop;
        private long _knock = -1, _stallTill;
        public volatile Sound Now = Sound.Quiet;
        /// <summary>Меньше 1: связь не успевает за датчиком и сигнал всё больше отстаёт.</summary>
        public double Speed = 1;
        /// <summary>Настоящая частота датчика относительно заявленной, очереди при этом нет.</summary>
        public double Pace = 1;
        /// <summary>Датчик сам закрывает соединение.</summary>
        public void Drop() => _drop = true;
        private volatile bool _drop;
        /// <summary>Обороты работающего насоса (Run, RunRub).</summary>
        public double Rpm = 450;
        public byte[] LastStart;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Emulator() { _listener.Start(); _ = Task.Factory.StartNew(Accept, TaskCreationOptions.LongRunning); }
        public void Knock() => Interlocked.Exchange(ref _knock, Stopwatch.GetTimestamp());
        /// <summary>Связь зависает, потом всё накопленное приходит сразу.</summary>
        public void Stall(double sec) => Interlocked.Exchange(ref _stallTill, Stopwatch.GetTimestamp() + (long)(sec * Stopwatch.Frequency));

        private void Accept()
        {
            while (!_stop)
                try { using var c = _listener.AcceptTcpClient(); c.NoDelay = true; Serve(c); }
                catch (Exception) when (_stop) { return; }
                catch (Exception ex) when (ex is System.IO.IOException || ex is SocketException) { }
        }

        private static byte[] Pack(int cmd, byte[] p)
        {
            var b = new byte[4 + p.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)cmd);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)p.Length);
            p.CopyTo(b, 4);
            return b;
        }

        private void Serve(TcpClient c)
        {
            var s = c.GetStream(); var cmd = new byte[64];
            s.WriteByte(5);
            if (s.ReadByte() != 5) return;
            s.Write(Pack(Cmd.Version, new byte[] { 3 }));
            s.Write(Pack(Cmd.Id, new byte[] { 0x40, 0xE2, 1, 0, 0, 0 }));      // 123456, WiSER 3X
            s.Write(Pack(Cmd.Battery, new byte[] { 0x42, 0x0E }));
            s.Write(Pack(Cmd.Calibration, BitConverter.GetBytes(.046f)));
            bool on = false, ending = false; int rate = 48000; long n = 0, left = 0, start = 0, seen = 0; double due = 0; var rnd = new Random(1);
            while (!_stop)
            {
                if (c.Client.Poll(0, SelectMode.SelectRead))
                {
                    int k = s.Read(cmd, 0, cmd.Length);
                    if (k == 0) return;
                    if (cmd[0] == 5 && k >= 4) { rate = Protocol.Rates[cmd[1]]; on = true; ending = false; n = 0; LastStart = cmd.AsSpan(0, k).ToArray(); start = seen = Stopwatch.GetTimestamp(); due = 0; }
                    else if (cmd[0] == 2) { ending = true; left = (long)((Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency * rate * Pace); }   // очередь датчик досылает
                }
                if (_drop) { _drop = false; return; }
                if (ending && n >= left) on = false;
                long now = Stopwatch.GetTimestamp();
                due += (now - seen) / (double)Stopwatch.Frequency * rate * Math.Min(Speed, Pace); seen = now;   // сколько отсчётов связь уже пропустила
                if (!on || now < Interlocked.Read(ref _stallTill) || n > due) { Thread.Sleep(2); continue; }
                const int N = 256; var p = new byte[N * 8];
                void Put(int i, double v) => BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(i * 2), (short)Math.Round(v));
                var sound = Now; double a = sound == Sound.Run || sound == Sound.RunRub ? 400 : sound == Sound.RunLoud ? 570 : 6 + (sound == Sound.Quiet ? 0 : 20) + (sound == Sound.Rub ? 300 : 0);
                long knock = Interlocked.Read(ref _knock); double shift = (start - knock) / (double)Stopwatch.Frequency;
                for (int i = 0; i < N; i++, n++)
                {
                    double q = shift + n / (double)rate, h = knock >= 0 && q >= 0 && q < 1 ? 5000 * Math.Exp(-q / .03) * Math.Sin(2 * Math.PI * 1800 * q) : 0;
                    // Работающий насос: оборотная 3 мм/с и лопаточная (5 лопаток) 2 мм/с.
                    double turn = 2 * Math.PI * Rpm / 60 * n / rate, hum = sound < Sound.Run ? 0 : (Math.Sin(turn) + 10 / 3d * Math.Sin(5 * turn)) * Rpm * .0985;
                    double loud = sound == Sound.RunRub && n / (double)rate * Rpm / 60 % 1 < .2 ? 1.6 : 1; double R() => (rnd.NextDouble() * 2 - 1) * a * loud;
                    Put(2 * i, R() + h * .5 + hum); Put(2 * i + 1, R() + h * .4); Put(2 * N + 2 * i, n % 1000); Put(2 * N + 2 * i + 1, 2000 + R() + h);
                }
                s.Write(Pack(Cmd.Data, p));
            }
        }

        public void Dispose() { _stop = true; _listener.Stop(); }
    }
}
