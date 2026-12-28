using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Kasanie
{
    /// <summary>Команды от датчика. Описание протокола: PROTOCOL.md.</summary>
    public static class Cmd
    {
        public const int KeepAlive = 0, Data = 1, StopRequest = 2, StartRequest = 3,
                         Version = 4, Id = 5, Battery = 7, Calibration = 9;
        /// <summary>Служебный код: датчик предложил перейти на протокол v2.</summary>
        public const int Upgrade = -1;

        public static string Name(int c) => c switch
        {
            KeepAlive => "на связи", Data => "отсчёты", StopRequest => "просит остановить запись",
            StartRequest => "просит начать запись", Version => "версия протокола", Id => "номер и тип",
            Battery => "батарея", Calibration => "калибровка", Upgrade => "предлагает протокол v2",
            _ => "неизвестная команда"
        };
    }

    public readonly struct Frame
    {
        public readonly int Command;
        public readonly byte[] Payload;
        public Frame(int command, byte[] payload) { Command = command; Payload = payload; }
    }

    /// <summary>Собирает кадры из порций TCP. До байта 05 идёт протокол v1 без заголовков.</summary>
    public sealed class FrameDecoder
    {
        private const int V1Block = 2048;
        private byte[] _buf = new byte[65536];
        private int _start, _end;
        public bool Framed { get; private set; }

        public List<Frame> Feed(byte[] data, int count)
        {
            if (_end + count > _buf.Length)
            {
                int used = _end - _start;
                var target = used + count > _buf.Length ? new byte[Math.Max(_buf.Length * 2, used + count)] : _buf;
                Buffer.BlockCopy(_buf, _start, target, 0, used);
                _buf = target; _start = 0; _end = used;
            }
            Buffer.BlockCopy(data, 0, _buf, _end, count);
            _end += count;

            var frames = new List<Frame>();
            while (_end > _start)
            {
                int have = _end - _start;
                if (Framed)
                {
                    if (have < 4) break;
                    int cmd = BinaryPrimitives.ReadUInt16LittleEndian(_buf.AsSpan(_start));
                    int size = BinaryPrimitives.ReadUInt16LittleEndian(_buf.AsSpan(_start + 2));
                    if (have < 4 + size) break;
                    frames.Add(new Frame(cmd, _buf.AsSpan(_start + 4, size).ToArray()));
                    _start += 4 + size;
                    continue;
                }
                int c = _buf[_start];
                if (c == Cmd.Data)
                {
                    if (have < 1 + V1Block) break;
                    frames.Add(new Frame(c, _buf.AsSpan(_start + 1, V1Block).ToArray()));
                    _start += 1 + V1Block;
                    continue;
                }
                _start++;
                if (c == Cmd.Id) { Framed = true; frames.Add(new Frame(Cmd.Upgrade, Array.Empty<byte>())); }
                else frames.Add(new Frame(c, Array.Empty<byte>()));
            }
            if (_start == _end) _start = _end = 0;
            return frames;
        }
    }

    public static class Protocol
    {
        public const string DefaultHost = "192.168.4.1";
        public const int DefaultPort = 11050;
        public const double DefaultCalibration = 0.045, Sensitivity = 100;
        public static readonly int[] Rates = { 48000, 32000, 24000 };
        /// <summary>Диапазоны в g, 0 = авто. Код для датчика равен индексу + 1.</summary>
        public static readonly int[] Ranges = { 0, 10, 20, 30, 40, 50 };
        public const int RangeCodeAuto = 1;

        public static string TypeName(int t) => t switch { 0 => "WiSER 3X", 1 => "WiSER 1X", 2 => "USB 4CH", _ => "тип " + t };
        public static string[] ChannelNames(int type) => type == 1 ? new[] { "Y", "R" } : new[] { "X", "Y", "Z", "R" };
        public static bool IsAxis(string name) => name != "R";

        public static byte[] StartCommand(int version, int rate, int rangeCode)
        {
            if (version >= 3)
            {
                int code = Array.IndexOf(Rates, rate);
                if (code < 0) throw new ArgumentException("Частота не поддерживается: " + rate);
                return new byte[] { 5, (byte)code, (byte)rangeCode, 0 };
            }
            if (rate != 48000) throw new ArgumentException("Датчик с протоколом ниже v3 работает только на 48 кГц.");
            return version == 2 ? new byte[] { 1, 0, 0, 0 } : new byte[] { 1 };
        }

        public static byte[] StopCommand(int version) => version >= 2 ? new byte[] { 2, 0, 0, 0 } : new byte[] { 2 };

        /// <summary>Блок отсчётов в каналы: X, Y, Z, R, а для WiSER 1X только Y, R. null, если длина неверная.</summary>
        public static short[][] SplitChannels(byte[] p, int type)
        {
            bool one = type == 1;
            if (p.Length == 0 || p.Length % (one ? 4 : 8) != 0) return null;
            short At(int i) => BinaryPrimitives.ReadInt16LittleEndian(p.AsSpan(i * 2));
            int n = p.Length / (one ? 4 : 8);
            var ch = new short[one ? 2 : 4][];
            for (int k = 0; k < ch.Length; k++) ch[k] = new short[n];
            for (int i = 0; i < n; i++)
            {
                if (one) { ch[0][i] = At(2 * i); ch[1][i] = At(2 * i + 1); continue; }
                ch[1][i] = At(2 * i); ch[0][i] = At(2 * i + 1);                   // Y, X
                ch[3][i] = At(2 * n + 2 * i); ch[2][i] = At(2 * n + 2 * i + 1);   // R, Z
            }
            return ch;
        }
    }
}
