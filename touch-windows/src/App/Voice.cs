using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace Kasanie
{
    /// <summary>
    /// Звук: человек смотрит на ключ, а не на экран. Касание пищит часто и громко, «чисто» тихо щёлкает раз в 2 с,
    /// чтобы тишина означала потерю датчика.
    /// </summary>
    internal sealed class Voice
    {
        private readonly Dictionary<string, SoundPlayer> _sounds = new Dictionary<string, SoundPlayer>
        {
            ["touch"] = Tone(1800, .14, .5), ["repeat"] = Tone(1200, .1, .3), ["lost"] = Tone(260, .35, .4),
            ["alive"] = Tone(700, .03, .1), ["step"] = Tone(1200, .25, .3), ["bad"] = Tone(400, .5, .4)
        };
        private string _last; private DateTime _at;
        public bool On = true;

        /// <summary>Звать часто: повторяет звук состояния через нужный промежуток.</summary>
        public void State(string name)
        {
            double every = name switch { "touch" => .22, "repeat" => .9, "lost" => .7, "alive" => 2, _ => 0 };
            if (every > 0 && (name != _last || (DateTime.UtcNow - _at).TotalSeconds >= every)) { _at = DateTime.UtcNow; Play(name); }
            _last = name;
        }

        public void Play(string name)
        {
            if (!On) return;
            try { _sounds[name].Play(); } catch (InvalidOperationException) { }   // на компьютере нет звука
        }

        private static SoundPlayer Tone(double hz, double sec, double volume)
        {
            const int rate = 22050; int n = (int)(rate * sec);
            var m = new MemoryStream(); var w = new BinaryWriter(m);
            void Text(string s) { foreach (char c in s) w.Write((byte)c); }
            Text("RIFF"); w.Write(36 + n * 2); Text("WAVEfmt "); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            Text("data"); w.Write(n * 2);
            for (int i = 0; i < n; i++)
            {
                double edge = Math.Min(1, Math.Min(i, n - i) / (rate * .005));
                w.Write((short)(32767 * volume * edge * Math.Sign(Math.Sin(2 * Math.PI * hz * i / rate))));
            }
            m.Position = 0;
            var p = new SoundPlayer(m);
            try { p.Load(); } catch (InvalidOperationException) { }
            return p;
        }
    }
}
