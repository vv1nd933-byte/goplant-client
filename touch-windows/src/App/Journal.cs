using System;
using System.IO;

namespace Kasanie
{
    /// <summary>Журнал связи рядом с программой: zhurnal.txt, прошлый запуск в zhurnal-prev.txt.</summary>
    internal static class Journal
    {
        private const long Limit = 5_000_000;
        private static readonly object Lock = new object();
        private static StreamWriter _to;

        public static void Open(string title)
        {
            foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetTempPath() })
                try
                {
                    string now = Path.Combine(dir, "zhurnal.txt"); if (File.Exists(now)) File.Move(now, Path.Combine(dir, "zhurnal-prev.txt"), true);
                    _to = new StreamWriter(new FileStream(now, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                    Add(title + ", " + Environment.OSVersion); return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        public static void Add(string text)
        {
            lock (Lock)
                try { if (_to != null && _to.BaseStream.Length < Limit) _to.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + text); }
                catch (IOException) { }
        }
    }
}
