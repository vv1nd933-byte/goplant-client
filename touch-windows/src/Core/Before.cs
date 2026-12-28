using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Kasanie
{
    /// <summary>Записанные спектры, с которыми потом сравнивают.</summary>
    public sealed class Before
    {
        public string Name; public DateTime At; public Spectra Spectra;
        internal string File;
        private Reference _reference;
        internal Reference Reference => _reference ??= new Reference(Spectra);
        public override string ToString() => (string.IsNullOrEmpty(Name) ? "" : Name + ", ") + At.ToString("dd.MM.yyyy HH:mm:ss") + $", {Spectra.VelocityRms:0.0} мм/с";
    }

    /// <summary>Все записанные «до», новые первыми. Каждое в своём файле, чтобы пережить перезапуск.</summary>
    public sealed class Befores
    {
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { IncludeFields = true };
        private readonly string _folder;
        public readonly List<Before> All = new List<Before>();

        /// <param name="folder">null: ничего не хранить (демо).</param>
        public Befores(string folder)
        {
            _folder = folder; if (folder == null || !Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder, "*.json"))
                try
                {
                    var b = JsonSerializer.Deserialize<Before>(File.ReadAllText(f), Json);
                    if (b?.Spectra?.Velocity?.Length > 0 && b.Spectra.EnvelopeLines?.Length > 0) { b.File = f; All.Add(b); }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { }   // испорченный файл не мешает остальным
            All = All.OrderByDescending(b => b.At).ToList();
        }

        /// <summary>Записывается сразу. Исключение ввода-вывода: в списке уже есть, но на диск не попало.</summary>
        public Before Add(string name, Spectra s)
        {
            var b = new Before { Name = name, At = DateTime.Now, Spectra = s }; All.Insert(0, b);
            if (_folder != null)
            {
                Directory.CreateDirectory(_folder); string file = Path.Combine(_folder, b.At.ToString("yyyyMMdd-HHmmss-fff") + ".json");
                File.WriteAllText(file, JsonSerializer.Serialize(b, Json)); b.File = file;
            }
            return b;
        }

        public void Remove(Before b) { if (b.File != null) File.Delete(b.File); All.Remove(b); }
    }
}
