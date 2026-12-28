using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Kasanie
{
    /// <summary>То, что вписал человек: строки «имя=значение» в %AppData%\Kasanie\settings.txt.</summary>
    internal sealed class Settings
    {
        private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kasanie", "settings.txt");
        private readonly Dictionary<string, string> _all = new Dictionary<string, string>();

        public Settings()
        {
            try { foreach (var s in System.IO.File.ReadAllLines(File)) { int i = s.IndexOf('='); if (i > 0) _all[s.Substring(0, i)] = s.Substring(i + 1); } }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        public string this[string name] { get => _all.TryGetValue(name, out var v) ? v : ""; set => _all[name] = value; }
        public double Number(string name, double otherwise) => double.TryParse(this[name], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : otherwise;
        public void Number(string name, double? value) => this[name] = value?.ToString(CultureInfo.InvariantCulture) ?? "";

        public void Save()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(File)); var lines = new List<string>(); foreach (var p in _all) lines.Add(p.Key + "=" + p.Value); System.IO.File.WriteAllLines(File, lines); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
