using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Kasanie
{
    public sealed class MainForm : Form
    {
        private static readonly Color Good = Color.FromArgb(20, 137, 74), Bad = Color.FromArgb(208, 36, 28), Warn = Color.FromArgb(255, 216, 74), Blue = Color.FromArgb(18, 64, 224), Ink = Color.FromArgb(11, 15, 26);
        private readonly Button _wifi = Btn("Настройки Wi-Fi…"), _connect = Btn("Подключить датчик"), _demo = Btn("Демо"),
            _again = Btn("Фон заново"), _save = Btn("Сохранить запись…");
        private readonly Button _go = new Button { Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Blue, ForeColor = Color.White, Font = new Font("Segoe UI", 17f, FontStyle.Bold), Margin = new Padding(3, 6, 3, 3) };
        private readonly CheckBox _sound = new CheckBox { Text = "Звук", Checked = true, AutoSize = true, Margin = new Padding(10, 9, 3, 3) };
        private readonly RadioButton _works = new RadioButton { Text = "Насос работает", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 3, 3) },
            _hand = new RadioButton { Text = "Вал крутят рукой", AutoSize = true, Margin = new Padding(10, 6, 3, 3) };
        private readonly TextBox _rpm = new TextBox { Width = 70 };
        private readonly FlowLayoutPanel _rpmLine;
        private readonly Label[] _worksHelp, _handHelp;
        private readonly Label _info = new Label { AutoSize = true, Margin = new Padding(10, 10, 3, 3) };
        private readonly Label _title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomCenter, UseMnemonic = false };
        private readonly Label _text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, Font = new Font("Segoe UI", 14f), Padding = new Padding(12, 4, 12, 0), UseMnemonic = false };
        private readonly TableLayoutPanel _state = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(3) };
        private readonly TracePanel _trace = new TracePanel { Dock = DockStyle.Fill, Margin = new Padding(3) };
        private readonly Label _log = new Label { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = Color.DimGray, UseMnemonic = false };
        private readonly TextBox _gap = new TextBox { Width = 70 }, _pitch = new TextBox { Width = 70 }, _pump = new TextBox { Width = 150, MaxLength = 60 };
        private readonly Label _turns = new Label { AutoSize = true, MaximumSize = new Size(330, 0), Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(3, 4, 3, 10) };
        private readonly Settings _settings = new Settings();
        private readonly Chart[] _charts =      // по порядку Reference.Names
        {
            new Chart("Спектр, мм/с СКЗ", "мм/с", .05, 100, 200, 50, 100, 500, 1000), new Chart("Огибающая, 1–10 кГц", "g", .005, 50), new Chart("Спектр огибающей", "g", .0005, 10, 50, 20, 100, 200)
        };
        private readonly NumericUpDown[] _yellow = new NumericUpDown[Reference.Count], _red = new NumericUpDown[Reference.Count];
        private readonly Label[] _now = new Label[Reference.Count];
        private Spectra _shown;
        private readonly Timer _timer = new Timer { Interval = 60 };
        private readonly Voice _voice = new Voice();

        private Link _link; private Session _session; private Emulator _emulator;
        private bool _busy, _noAddress; private Stage _was; private bool _knocked; private string _note;

        public MainForm(bool demo)
        {
            Text = "Касание бронедиска 1.5";
            Journal.Open(Text); SuspendLayout(); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 10f);
            ClientSize = new Size(1240, 780); MinimumSize = new Size(980, 640); StartPosition = FormStartPosition.CenterScreen;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4) };
            top.Controls.AddRange(new Control[] { _wifi, _connect, _demo, _info });

            _state.RowStyles.Add(new RowStyle(SizeType.Percent, 58)); _state.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            _state.Controls.Add(_title, 0, 0); _state.Controls.Add(_text, 0, 1);
            var second = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
            second.Controls.AddRange(new Control[] { _again, _sound });
            _rpmLine = Line(Lbl("Обороты насоса (не двигателя)"), _rpm); _rpmLine.Margin = new Padding(14, 0, 0, 0);
            var how = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 4) }; how.Controls.AddRange(new Control[] { _works, _hand, _rpmLine });
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6, 0, 6, 6) };
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize)); left.RowStyles.Add(new RowStyle(SizeType.Percent, 24)); left.RowStyles.Add(new RowStyle(SizeType.Absolute, 60)); left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 76));
            left.Controls.Add(how, 0, 0); left.Controls.Add(_state, 0, 1); left.Controls.Add(_go, 0, 2); left.Controls.Add(second, 0, 3);
            var friction = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(3) };
            friction.RowStyles.Add(new RowStyle(SizeType.AutoSize)); friction.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            friction.Controls.Add(Lbl("Признак касания за 30 с, красная линия: порог"), 0, 0); friction.Controls.Add(_trace, 0, 1);
            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
            for (int i = 0; i < 2; i++) { charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); }
            charts.Controls.Add(_charts[0], 0, 0); charts.Controls.Add(_charts[1], 1, 0); charts.Controls.Add(friction, 0, 1); charts.Controls.Add(_charts[2], 1, 1);
            left.Controls.Add(charts, 0, 4);

            FlowLayoutPanel Page() => new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Color.FromArgb(238, 242, 255), Padding = new Padding(8, 4, 4, 4) };
            var tabs = new TabControl { Dock = DockStyle.Right, Width = 380 }; var right = Page(); var help = Page();
            foreach (var (name, page) in new[] { ("Пороги и запись", right), ("Как работать", help) }) { var t = new TabPage(name); t.Controls.Add(page); tabs.TabPages.Add(t); }
            right.Controls.Add(Head("Зоны: во сколько раз больше исходного"));
            var zones = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Margin = new Padding(0) };
            zones.Controls.AddRange(new Control[] { Lbl(""), Lbl("Жёлтая"), Lbl("Красная"), Lbl("Сейчас") });
            for (int i = 0; i < Reference.Count; i++)
            {
                int k = i; _yellow[i] = Factor(_settings.Number("yellow" + i, 2)); _red[i] = Factor(_settings.Number("red" + i, 3)); _now[i] = Lbl("–"); _now[i].Font = new Font("Segoe UI", 10f, FontStyle.Bold);
                _yellow[i].ValueChanged += (s, e) => { if (_red[k].Value < _yellow[k].Value) _red[k].Value = _yellow[k].Value; Limits(); };
                _red[i].ValueChanged += (s, e) => { if (_yellow[k].Value > _red[k].Value) _yellow[k].Value = _red[k].Value; Limits(); };
                zones.Controls.AddRange(new Control[] { Lbl(Reference.Names[i]), _yellow[i], _red[i], _now[i] });
            }
            right.Controls.Add(zones);
            right.Controls.AddRange(Help("Сравнение начинается после «Зафиксировать уровень» и работает на работающем насосе. Серая линия на графиках: исходный сигнал. Чем меньше число, тем раньше предупреждение и тем больше ложных."));
            _worksHelp = Help(
                "1. Датчик поставьте заранее на магните на переднюю крышку, ближе к бронедиску, на чистый металл. К вращающимся частям не тянитесь.",
                "2. Впишите обороты насоса. По ним программа ищет трение, которое повторяется раз в оборот.",
                "3. Смотрите спектр, пока зазор заведомо есть. Когда он устоится, нажмите «Зафиксировать уровень». Нужны 40 секунд сигнала: если нажать раньше, программа доберёт их и зафиксирует сама. Расход и плотность не меняйте.",
                "Ползунок слева от графика меняет масштаб. «Авто» возвращает его к сигналу.",
                "4. Подавайте понемногу и после каждой подачи ждите 5 секунд.",
                "5. Загорелось «КАСАНИЕ»: сразу отведите на зазор из руководства и проверьте ещё 20 секунд.",
                "6. Жёлтая и красная зона: сигнал вырос против исходного в заданное число раз. Причиной может быть и режим насоса.",
                "7. Изменились обороты, расход или плотность: нажмите «Новый уровень».");
            _handHelp = Help(
                "1. Насос остановлен и заблокирован от пуска. Вал крутят только вручную.",
                "2. Поставьте датчик на магните на переднюю крышку, ближе к бронедиску, на чистый металл.",
                "3. Пока зазор заведомо есть, замерьте тишину и фон вращения.",
                "4. Поскребите отвёрткой по корпусу у бронедиска. Не загорелось «КАСАНИЕ»: переставьте датчик.",
                "5. Подавайте узел вперёд понемногу и каждый раз проворачивайте вал на полный оборот.",
                "6. После касания отведите колесо на зазор из руководства, затяните узел и проверьте ещё одним оборотом.");
            help.Controls.AddRange(_worksHelp); help.Controls.AddRange(_handHelp);
            help.Controls.AddRange(Help("Порог предварительный, контролируйте зазор и привычным способом. Программа слышит само касание, но не знает, сколько до него осталось. Резиновый бронедиск трётся тихо, касание можно пропустить."));
            right.Controls.Add(Head("На сколько отвести гайку"));
            right.Controls.Add(Line(Lbl("Зазор, мм"), _gap, Lbl("Шаг резьбы, мм"), _pitch)); right.Controls.Add(_turns);
            right.Controls.Add(Head("Запись")); right.Controls.Add(Line(Lbl("Насос"), _pump)); right.Controls.Add(_save); right.Controls.Add(Head("События")); right.Controls.Add(_log);

            Controls.Add(left); Controls.Add(tabs); Controls.Add(top);
            ResumeLayout(false); PerformLayout();
            var room = Screen.FromPoint(Cursor.Position).WorkingArea.Size;   // при крупном масштабе окно не должно выйти за экран
            MinimumSize = new Size(Math.Min(MinimumSize.Width, room.Width), Math.Min(MinimumSize.Height, room.Height));
            Size = new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height));

            _wifi.Click += (s, e) => Open("ms-settings:network-wifi");
            _connect.Click += async (s, e) => { if (_link != null) Disconnect(null); else await Connect(Protocol.DefaultHost, Protocol.DefaultPort); };
            _demo.Click += async (s, e) => { if (_link != null) Disconnect(null); else await Demo(); };
            _go.Click += (s, e) => { Journal.Add($"кнопка «{_go.Text}», обороты {_rpm.Text}"); _session?.Next(); if (_session != null && _session.Stage == Stage.Off) _rpm.Focus(); if (_session != null && _session.Stage == Stage.Done) _voice.Play(_session.ResultTone == Tone.Good ? "step" : "bad"); Follow(false); };
            _works.CheckedChanged += (s, e) => { Setup(); Follow(false); }; _rpm.TextChanged += (s, e) => { Setup(); Follow(false); };
            _again.Click += (s, e) => { Journal.Add($"кнопка «{_again.Text}»"); _session?.Learn(); Follow(false); };
            _sound.CheckedChanged += (s, e) => _voice.On = _sound.Checked;
            _save.Click += async (s, e) => await Save();
            _gap.TextChanged += (s, e) => Turns(); _pitch.TextChanged += (s, e) => Turns(); Turns();
            _state.Resize += (s, e) => Fit(true);
            _timer.Tick += (s, e) => Follow(true);
            FormClosing += (s, e) => { _timer.Stop(); Remember(); Disconnect(null); };
            Shown += async (s, e) => { if (demo) { await Demo(); while (_session != null && !_session.Ready) await Task.Delay(200); _session?.Next(); } };
            _rpm.Text = _settings["rpm"]; _gap.Text = _settings["gap"]; _pitch.Text = _settings["pitch"]; _hand.Checked = _settings["hand"] == "1";
            for (int i = 0; i < _charts.Length; i++) _charts[i].Manual = _settings.Number("scale" + i, 0);
            Setup(); Ready(); _timer.Start();
        }

        // ------------------------------------------------------------ элементы окна
        private static Button Btn(string t) => new Button { Text = t, AutoSize = true, MinimumSize = new Size(0, 34), Padding = new Padding(6, 0, 6, 0) };
        private static Label Lbl(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        private static Label Head(string t) => new Label { Text = t, AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(3, 8, 3, 4) };
        private static FlowLayoutPanel Line(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
        private static Label[] Help(params string[] lines) => lines.Select(s => new Label { Text = s, AutoSize = true, MaximumSize = new Size(330, 0), Font = new Font("Segoe UI", 9f), Margin = new Padding(3, 2, 3, 3) }).ToArray();
        private static bool Read(TextBox t, out double v) => double.TryParse(t.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 0;
        private void Ui(Action a) { if (IsHandleCreated && !IsDisposed) try { BeginInvoke(a); } catch (InvalidOperationException) { } }
        private void Error(string title, string text) => MessageBox.Show(this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        private void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { Error("Не удалось открыть", ex.Message); }
        }
        private static void Set(Control c, string t) { if (c.Text != t) c.Text = t; }

        private static NumericUpDown Factor(double v) => new NumericUpDown { DecimalPlaces = 1, Increment = .1m, Minimum = 1.1m, Maximum = 100, Width = 62, Value = (decimal)Math.Clamp(v, 1.1, 100) };
        private void Limits() { _shown = null; _session?.SetLimits(_yellow.Select(n => (double)n.Value).ToArray(), _red.Select(n => (double)n.Value).ToArray()); }

        private void Remember()
        {
            _settings["rpm"] = _rpm.Text; _settings["gap"] = _gap.Text; _settings["pitch"] = _pitch.Text; _settings["hand"] = _hand.Checked ? "1" : "0";
            for (int i = 0; i < Reference.Count; i++) { _settings.Put("yellow" + i, (double)_yellow[i].Value); _settings.Put("red" + i, (double)_red[i].Value); _settings.Put("scale" + i, _charts[i].Manual); }
            _settings.Save();
        }

        /// <summary>Графики и кратности, только когда пришли новые данные.</summary>
        private void Draw()
        {
            var s = _saved?.Spectra; if (s == null || s == _shown) return; _shown = s;
            var was = _saved.Reference; bool zones = _works.Checked; double turn = zones && Read(_rpm, out var rpm) ? rpm / 60 : 0;
            void One(int i, double[] now, double step, double[] level) => _charts[i].Show(now, step, level, zones ? (double)_yellow[i].Value : 0, zones ? (double)_red[i].Value : 0, turn);
            One(0, s.Velocity, _saved.LineHz, was?.Velocity); One(1, s.Envelope, .001, was == null ? null : new[] { was.EnvelopePeak }); One(2, s.EnvelopeLines, Analyzer.EnvelopeLineHz, was?.EnvelopeLines);
            var ratios = _saved.Ratios;
            for (int i = 0; i < Reference.Count; i++)
            {
                Set(_now[i], ratios == null || !zones ? "–" : "×" + ratios[i].Ratio.ToString("0.0"));
                _now[i].ForeColor = ratios == null || !zones ? Ink : ratios[i].Ratio > (double)_red[i].Value ? Bad : ratios[i].Ratio > (double)_yellow[i].Value ? Color.FromArgb(180, 120, 0) : Good;
            }
        }

        /// <summary>Как регулируют: выбранный режим и обороты.</summary>
        private void Setup()
        {
            double rpm = Read(_rpm, out var v) ? v : 0;
            _session?.Setup(_works.Checked, rpm);
            if (_emulator != null && rpm >= Session.MinRpm && rpm <= Session.MaxRpm) _emulator.Rpm = rpm;
            _rpmLine.Visible = _works.Checked;
            foreach (var l in _worksHelp) l.Visible = _works.Checked;
            foreach (var l in _handHelp) l.Visible = !_works.Checked;
        }

        private void Ready()
        {
            bool on = _session != null, demo = _emulator != null;
            Set(_connect, on && !demo ? "Отключить" : "Подключить датчик"); _connect.Enabled = !_busy && !demo;
            Set(_demo, demo && on ? "Закончить демо" : "Демо"); _demo.Enabled = !_busy && (!on || demo);
            var stage = on ? _session.Stage : Stage.Off;
            Set(_go, on ? _session.ButtonText : "Сначала подключите датчик"); Set(_again, _works.Checked ? "Новый уровень" : "Фон заново"); bool could = _go.Enabled;
            _go.Enabled = on && _session.Ready;
            if (_go.Enabled && !could && !(ActiveControl is TextBox)) _go.Focus();   // иначе пробел попал бы в «Фон заново»
            _go.BackColor = _go.Enabled ? Blue : Color.FromArgb(160, 170, 200);
            _rpm.Enabled = stage == Stage.Off;
            _again.Enabled = on && stage != Stage.Off && stage != Stage.Quiet; _save.Enabled = _saved != null && _saved.HasRecord && !_saving;
            Set(_info, !on ? "Подключите компьютер к Wi-Fi EIWISER, пароль 88888888" : demo ? "Демо: на 8-й секунде контроля стук, на 14-й касание"
                : $"WiSER 3X № {_link.Serial}{(_link.Battery is double b ? $", батарея {b:0.00} В" : "")}, {_link.Rate / 1000} кГц{(_link.Late > 0 ? $", приём начинался заново: {_link.Late} раз" : "")}{(_link.LagSec > .8 ? $", отстаёт на {_link.LagSec:0.0} с" : "")}{(_link.Share < .9 ? $", доходит {100 * _link.Share:0} %" : "")}");
        }

        /// <summary>Экран и звук по состоянию. timer: вызов по таймеру, а не по кнопке.</summary>
        private void Follow(bool timer)
        {
            var s = _session; Ready();
            (Tone Tone, string Title, string Text) v = _busy ? (Tone.None, "Подключаюсь", _noAddress ? "Жду адрес от Wi-Fi датчика, до 20 секунд…" : "Ищу датчик…") : s == null ? (_note == null ? Tone.None : Tone.Bad, "Нет датчика", _note ?? "Подключите датчик или включите демо.") : s.View();
            bool lost = s != null && (_link.Waiting || _link.Silent);
            if (lost) v = (Tone.Warn, "Нет данных", _link.Waiting ? "Связь пропала, подключаюсь снова. Не подавайте узел." : "Сигнал задержался. Не подавайте узел.");
            else if (s != null && (s.Stage == Stage.Watch || s.Stage == Stage.Check) && _link.LagSec > 1 && v.Tone != Tone.Bad)
            { lost = true; v = (Tone.Warn, "Сигнал опаздывает", $"Слышно то, что было {_link.LagSec:0} с назад. Не подавайте узел, подождите."); }
            Set(_title, v.Title); Set(_text, v.Text); Fit(false);
            var back = v.Tone switch { Tone.Good => Good, Tone.Bad => Bad, Tone.Warn => Warn, _ => Color.White };
            if (_state.BackColor != back) { _state.BackColor = back; _title.ForeColor = _text.ForeColor = v.Tone == Tone.Good || v.Tone == Tone.Bad ? Color.White : Ink; }
            if (_saved != null) { _trace.Show(_saved.Trace); Set(_log, string.Join("\n", _saved.LastEvents(4))); }
            Draw();
            if (s == null) { _voice.State(null); return; }

            if (timer && s.Stage != _was && (s.Stage == Stage.Hand || s.Stage == Stage.Watch && _was == Stage.Turn)) _voice.Play("step");
            _was = s.Stage; _link.Urgent = s.Stage != Stage.Off;
            _voice.State(lost ? "lost" : s.Zone == Zone.Red ? "touch" : s.Zone == Zone.Yellow && s.State != Heard.Touch ? "repeat" : s.State switch { Heard.Touch => "touch", Heard.Repeat => "repeat", Heard.Louder => "repeat", Heard.Quieter => "repeat", Heard.Clean => "alive", Heard.Still => "alive", _ => null });
            if (_emulator != null)
            {
                double t = s.WatchSec;
                if (_works.Checked) _emulator.Now = t > 14 && t < 34 ? Emulator.Sound.RunRub : Emulator.Sound.Run;
                else _emulator.Now = s.Stage == Stage.Off || s.Stage == Stage.Quiet ? Emulator.Sound.Quiet : t > 14 && t < 19 ? Emulator.Sound.Rub : Emulator.Sound.Turn;
                if (t > 8 && !_knocked) { _knocked = true; _emulator.Knock(); } else if (t < 8) _knocked = false;
            }
        }

        // Крупный заголовок: виден издалека, но длинные слова должны помещаться целиком.
        private string _fitted;
        private void Fit(bool resized)
        {
            if (!resized && _fitted == _title.Text || _title.Width < 50 || _title.Height < 20) return;
            _fitted = _title.Text;
            float size = 64;
            for (; size > 16; size -= 4)
                using (var f = new Font("Segoe UI", size, FontStyle.Bold))
                {
                    var m = TextRenderer.MeasureText(_title.Text, f);
                    if (m.Width < _title.Width - 16 && m.Height < _title.Height) break;
                }
            var old = _title.Font; _title.Font = new Font("Segoe UI", size, FontStyle.Bold);
            if (old != Font) old.Dispose();
        }

        // ------------------------------------------------------------ соединение
        private Session _saved; // последняя запись остаётся после отключения, чтобы её можно было сохранить

        private async Task Connect(string host, int port)
        {
            _busy = true; _note = null; Follow(false);
            var link = new Link(host, port); link.Log += Journal.Add;
            try
            {
                if (_emulator == null && Network.Local(host) == null) { _noAddress = true; await Network.Wait(host, 20); _noAddress = false; }
                await link.Open();
                var s = new Session(link.Rate, Protocol.DefaultCalibration / Protocol.Sensitivity, _emulator != null);
                s.Log += Journal.Add; link.Samples += s.Push; link.Gap += s.Lose; link.Lost += t => Ui(() => { if (_link == link) Disconnect(t); });
                _link = link; _session = _saved = s; _shown = null; Setup(); Limits(); _was = Stage.Off; _knocked = false;
                link.Start(); Awake(true);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is TimeoutException || ex is InvalidOperationException || ex is OperationCanceledException)
            {
                bool demo = _emulator != null; link.Dispose(); _emulator?.Dispose(); _emulator = null; _link = null; _session = null;
                Journal.Add(ex.ToString()); foreach (var a in Network.Adapters()) Journal.Add($"адаптер {a.Name}, Wi-Fi {a.Wireless}, DHCP {a.Automatic}: {string.Join(", ", a.Addresses.Select(x => x.ToString()))}");
                Error("Нет связи с датчиком", (demo ? "" : Network.Explain(host, Network.Adapters()) + "\n\n") + "Ответ Windows: " + ex.Message);
            }
            finally { _busy = false; Follow(false); }
        }

        private void Disconnect(string lost)
        {
            var working = _session != null && _session.Stage != Stage.Off && _session.Stage != Stage.Done;
            _link?.Dispose(); _link = null; _session = null; _emulator?.Dispose(); _emulator = null; Awake(false);
            _note = lost; if (lost != null && working) _voice.Play("bad");
            Follow(false);
        }

        private async Task Demo() { if (_works.Checked && _rpm.Text.Trim().Length == 0) _rpm.Text = "450"; _emulator = new Emulator(); await Connect("127.0.0.1", _emulator.Port); }

        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        /// <summary>Пока датчик подключён, компьютер и экран не засыпают.</summary>
        private static void Awake(bool on) => SetThreadExecutionState(on ? 0x80000003u : 0x80000000u);

        // ------------------------------------------------------------ зазор и запись
        private void Turns()
        {
            Set(_turns, Read(_gap, out var g) && Read(_pitch, out var p) && g < 1000 && p < 1000 ? $"Назад на {g / p:0.00} оборота, это {g / p * 6:0.0} грани. Счёт от точки касания, люфт резьбы сначала выберите." : "Введите оба числа.");
        }

        private bool _saving;
        private async Task Save()
        {
            var s = _saved; if (s == null) return;
            string pump = string.Concat(_pump.Text.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            using var d = new SaveFileDialog { Filter = "Архив|*.zip", FileName = "Kasanie_" + (pump.Length > 0 ? pump + "_" : "") + Session.Stamp(DateTime.Now).Replace(' ', '_') + ".zip" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            _saving = true; Ready();
            try { await Task.Run(() => { using var f = File.Create(d.FileName); s.Save(f); }); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Error("Не удалось сохранить", ex.Message); }
            finally { _saving = false; Ready(); }
        }

        private sealed class TracePanel : Panel
        {
            private double?[] _v = Array.Empty<double?>();
            public TracePanel() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White; }
            public void Show(double?[] v) { _v = v; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                float w = ClientSize.Width, h = ClientSize.Height, step = w / Session.TraceLength;
                float Y(double v) => (float)(h * (1 - (Math.Clamp(v, -25, 35) + 25) / 60));
                using var good = new SolidBrush(Good); using var bad = new SolidBrush(Bad); using var line = new Pen(Bad, 2);
                for (int i = 0; i < _v.Length; i++)
                    if (_v[i] is double v) e.Graphics.FillRectangle(v > 0 ? bad : good, w - (_v.Length - i) * step, Y(v), step + .6f, h - Y(v));
                e.Graphics.DrawLine(line, 0, Y(0), w, Y(0));
            }
        }
    }
}
