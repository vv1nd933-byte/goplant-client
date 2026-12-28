using System;
using System.Collections.Generic;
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
        private static readonly int[] Order = { 3, 0, 1, 2 };       // строки таблицы: сначала общий уровень
        private readonly Button _connect = Btn("Подключить датчик"), _demo = Btn("Демо"), _remove = Btn("Удалить"), _save = Btn("Сохранить запись…");
        private readonly Button _go = new Button { Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Blue, ForeColor = Color.White, Font = new Font("Segoe UI", 17f, FontStyle.Bold), Margin = new Padding(3, 6, 3, 3) };
        private readonly CheckBox _sound = new CheckBox { Text = "Звук при росте", AutoSize = true, Margin = new Padding(10, 9, 3, 3) };
        private readonly ComboBox _list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 400, Margin = new Padding(3, 5, 3, 3) };
        private readonly TextBox _rpm = new TextBox { Width = 70 }, _name = new TextBox { Width = 170, MaxLength = 60 };
        private readonly Label _info = new Label { AutoSize = true, Margin = new Padding(10, 10, 3, 3) };
        private readonly Label _title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomCenter, UseMnemonic = false };
        private readonly Label _text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, Font = new Font("Segoe UI", 14f), Padding = new Padding(12, 4, 12, 0), UseMnemonic = false };
        private readonly TableLayoutPanel _state = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = new Padding(3) };
        private readonly Label _log = new Label { AutoSize = true, MaximumSize = new Size(410, 0), ForeColor = Color.DimGray, UseMnemonic = false };
        private readonly Label _axes = new Label { AutoSize = true, Margin = new Padding(3, 4, 3, 6) };
        private readonly Settings _settings = new Settings();
        private readonly Chart[] _charts =      // по порядку Reference.Names
        {
            new Chart("Спектр, мм/с СКЗ", "мм/с", .05, 100, 200, 50, 100, 500, 1000), new Chart("Огибающая, 1–10 кГц", "g", .005, 50) { Span = 2 },
            new Chart("Спектр огибающей", "g", .0005, 10, 50, 20, 100, 200), new Chart("Общий уровень за 2 минуты", "мм/с", .1, 200) { Span = Live.TrendSec }
        };
        private readonly NumericUpDown[] _yellow = new NumericUpDown[Reference.Count], _red = new NumericUpDown[Reference.Count];
        private readonly Label[] _was = new Label[Reference.Count], _is = new Label[Reference.Count], _times = new Label[Reference.Count];
        private readonly Timer _timer = new Timer { Interval = 60 };
        private readonly Voice _voice = new Voice();

        private Link _link; private Live _live, _saved;     // _saved остаётся после отключения, чтобы запись можно было сохранить
        private Emulator _emulator; private Befores _befores; private readonly Befores _real;
        private Spectra _shown; private bool _busy, _filling, _saving; private string _note; private readonly Stopwatch _demoAt = new Stopwatch();

        public MainForm(bool demo)
        {
            Text = "Монитор вибрации WiSER 2.0";
            Journal.Open(Text); SuspendLayout(); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 10f);
            ClientSize = new Size(1300, 800); MinimumSize = new Size(1000, 640); StartPosition = FormStartPosition.CenterScreen;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 4, 6, 4) };
            top.Controls.AddRange(new Control[] { _connect, _demo, _sound, _info });
            _state.RowStyles.Add(new RowStyle(SizeType.Percent, 62)); _state.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            _state.Controls.Add(_title, 0, 0); _state.Controls.Add(_text, 0, 1);
            var compare = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) }; compare.Controls.AddRange(new Control[] { Lbl("Сравнивать с"), _list, _remove });
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(6, 0, 6, 6) };
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 24)); left.RowStyles.Add(new RowStyle(SizeType.Absolute, 60)); left.RowStyles.Add(new RowStyle(SizeType.AutoSize)); left.RowStyles.Add(new RowStyle(SizeType.Percent, 76));
            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
            for (int i = 0; i < 2; i++) { charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); }
            charts.Controls.Add(_charts[0], 0, 0); charts.Controls.Add(_charts[1], 1, 0); charts.Controls.Add(_charts[3], 0, 1); charts.Controls.Add(_charts[2], 1, 1);
            left.Controls.Add(_state, 0, 0); left.Controls.Add(_go, 0, 1); left.Controls.Add(compare, 0, 2); left.Controls.Add(charts, 0, 3);

            FlowLayoutPanel Page() => new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Color.FromArgb(238, 242, 255), Padding = new Padding(8, 4, 4, 4) };
            var tabs = new TabControl { Dock = DockStyle.Right, Width = 460 }; var right = Page(); var help = Page();
            foreach (var (name, page) in new[] { ("Сравнение", right), ("Как работать", help) }) { var t = new TabPage(name); t.Controls.Add(page); tabs.TabPages.Add(t); }
            right.Controls.Add(Head("Было и стало"));
            var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, Margin = new Padding(0) };
            table.Controls.AddRange(new[] { "", "До", "Сейчас", "Рост", "Жёлтая", "Красная" }.Select(Lbl).ToArray());
            foreach (int i in Order)
            {
                int k = i; _yellow[i] = Factor(_settings.Number("yellow" + i, 2)); _red[i] = Factor(_settings.Number("red" + i, 3));
                _was[i] = Lbl("–"); _is[i] = Lbl("–"); _times[i] = Lbl("–"); _times[i].Font = new Font("Segoe UI", 10f, FontStyle.Bold);
                _yellow[i].ValueChanged += (s, e) => { if (_red[k].Value < _yellow[k].Value) _red[k].Value = _yellow[k].Value; Limits(); };
                _red[i].ValueChanged += (s, e) => { if (_yellow[k].Value > _red[k].Value) _yellow[k].Value = _red[k].Value; Limits(); };
                table.Controls.AddRange(new Control[] { Lbl(new[] { "Пик спектра, мм/с", "Огибающая, g", "Пик огибающей, g", "Уровень, мм/с" }[i]), _was[i], _is[i], _times[i], _yellow[i], _red[i] });
            }
            right.Controls.Add(table); right.Controls.Add(_axes);
            right.Controls.AddRange(Help("Жёлтая и красная: во сколько раз сигнал должен вырасти против «до». У спектров «Рост» показывает линию, которая выросла сильнее всех, а не самую высокую."));
            right.Controls.Add(Head("Подписи")); right.Controls.Add(Line(Lbl("Название для «до»"), _name)); right.Controls.Add(Line(Lbl("Обороты для метки 1× (не обязательно)"), _rpm));
            right.Controls.Add(Head("Запись")); right.Controls.AddRange(Help("Последняя минута сигнала для AnlViewer и таблицы спектров.")); right.Controls.Add(_save);
            right.Controls.Add(Head("События")); right.Controls.Add(_log);
            help.Controls.AddRange(Help(
                "1. Поставьте датчик на магните на чистый металл и включите его. На телефоне выключите Wi-Fi: датчик держит одно соединение.",
                "2. Нажмите «Подключить датчик». Программа сама переведёт компьютер в сеть EIWISER, интернет на это время пропадёт. «Отключить» вернёт прежнюю сеть.",
                "3. Живой спектр появится через пару секунд. Через 5 секунд он успокоится: тогда считается по целым 4 секундам сигнала.",
                "4. «Записать «до»» запоминает спектры, огибающую и уровень в этот момент. Записей может быть сколько угодно, они остаются и после закрытия программы.",
                "5. Дальше всё сравнивается с выбранной записью. Серая линия: «до», синяя: сейчас, жёлтая и красная: границы зон.",
                "6. Сравнивайте при тех же оборотах, расходе и плотности и не переставляйте датчик: иначе вырастет или упадёт всё сразу.",
                "Ползунок слева от графика меняет масштаб. «Авто» возвращает его к сигналу. Мышь показывает значение.",
                "Если связь пропала, программа подключается снова, пока не нажмёте «Отключить». Окно «Параметры» и список сетей Wi-Fi держите закрытыми: пока они открыты, Windows ищет сети и приём замирает.",
                "Рост вибрации не говорит, почему она выросла. О касании бронедиска программа сама не судит, зазор контролируйте привычным способом."));

            Controls.Add(left); Controls.Add(tabs); Controls.Add(top);
            ResumeLayout(false); PerformLayout();
            var room = Screen.FromPoint(Cursor.Position).WorkingArea.Size;   // при крупном масштабе окно не должно выйти за экран
            MinimumSize = new Size(Math.Min(MinimumSize.Width, room.Width), Math.Min(MinimumSize.Height, room.Height));
            Size = new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height));

            _connect.Click += async (s, e) => { if (_link != null) Disconnect(null); else await Connect(Protocol.DefaultHost, Protocol.DefaultPort); };
            _demo.Click += async (s, e) => { if (_link != null) Disconnect(null); else await Demo(); };
            _go.Click += (s, e) => Record();
            _list.SelectedIndexChanged += (s, e) => { if (!_filling) Choose(); };
            _remove.Click += (s, e) => Remove();
            _sound.CheckedChanged += (s, e) => _voice.On = _sound.Checked;
            _rpm.TextChanged += (s, e) => _shown = null;
            _save.Click += async (s, e) => await Save();
            _state.Resize += (s, e) => Fit(true);
            _timer.Tick += (s, e) => Follow();
            FormClosing += (s, e) => { _timer.Stop(); Remember(); Disconnect(null); };
            Shown += async (s, e) => { if (demo) await Demo(); };
            _rpm.Text = _settings["rpm"]; _name.Text = _settings["name"]; _voice.On = _sound.Checked = _settings["sound"] != "0";
            for (int i = 0; i < _charts.Length; i++) _charts[i].Manual = _settings.Number("scale" + i, 0);
            _befores = _real = new Befores(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kasanie", "do")); Fill(null);
            Follow(); _timer.Start();
        }

        // ------------------------------------------------------------ элементы окна
        private static Button Btn(string t) => new Button { Text = t, AutoSize = true, MinimumSize = new Size(0, 34), Padding = new Padding(6, 0, 6, 0) };
        private static Label Lbl(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        private static Label Head(string t) => new Label { Text = t, AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Margin = new Padding(3, 8, 3, 4) };
        private static FlowLayoutPanel Line(params Control[] c) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) }; p.Controls.AddRange(c); return p; }
        private static Label[] Help(params string[] lines) => lines.Select(s => new Label { Text = s, AutoSize = true, MaximumSize = new Size(410, 0), Font = new Font("Segoe UI", 9f), Margin = new Padding(3, 2, 3, 3) }).ToArray();
        private static bool Read(TextBox t, out double v) => double.TryParse(t.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 0;
        private static string N(double v) => v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : v >= .1 ? "0.00" : v >= .01 ? "0.000" : "0.0000");
        private void Ui(Action a) { if (IsHandleCreated && !IsDisposed) try { BeginInvoke(a); } catch (InvalidOperationException) { } }
        private void Error(string title, string text) => MessageBox.Show(this, text, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        private static void Set(Control c, string t) { if (c.Text != t) c.Text = t; }

        private static NumericUpDown Factor(double v) => new NumericUpDown { DecimalPlaces = 1, Increment = .1m, Minimum = 1.1m, Maximum = 100, Width = 58, Value = (decimal)Math.Clamp(v, 1.1, 100) };
        private void Limits() { _shown = null; _live?.SetLimits(_yellow.Select(n => (double)n.Value).ToArray(), _red.Select(n => (double)n.Value).ToArray()); }

        private void Remember()
        {
            _settings["rpm"] = _rpm.Text; _settings["name"] = _name.Text; _settings["sound"] = _sound.Checked ? "1" : "0";
            for (int i = 0; i < Reference.Count; i++) { _settings.Put("yellow" + i, (double)_yellow[i].Value); _settings.Put("red" + i, (double)_red[i].Value); _settings.Put("scale" + i, _charts[i].Manual); }
            _settings.Save();
        }

        // ------------------------------------------------------------ записи «до»
        private Before Chosen => _list.SelectedItem as Before;

        private void Fill(Before choose)
        {
            _filling = true; _list.Items.Clear(); _list.Items.Add("ни с чем"); foreach (var b in _befores.All) _list.Items.Add(b);
            _list.SelectedItem = choose; if (choose == null) _list.SelectedIndex = 0;
            _filling = false; Choose();
        }

        private void Choose() { _shown = null; if (_saved != null) _saved.Before = Chosen; }

        private void Record()
        {
            var s = _live?.Spectra; if (s == null) return; Before b;
            try { b = _befores.Add(_name.Text.Trim(), s); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { b = _befores.All[0]; Error("«До» не сохранилось на диск", "Сравнивать можно, пока программа открыта.\n\n" + ex.Message); }
            Journal.Add("записано «до»: " + b); if (_voice.On) _voice.Play("done"); Fill(b);
        }

        private void Remove()
        {
            var b = Chosen; if (b == null || MessageBox.Show(this, $"Удалить запись «{b}»?", "Удалить", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { _befores.Remove(b); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Error("Не удалось удалить", ex.Message); return; }
            Fill(null);
        }

        // ------------------------------------------------------------ экран
        /// <summary>Графики и таблица, только когда есть что менять.</summary>
        private void Draw()
        {
            var s = _saved?.Spectra; if (s == null || s == _shown) return; _shown = s;
            var before = _saved.Before; var was = before?.Spectra; var limit = was == null ? null : new Reference(was); var ratios = _saved.Ratios; double turn = Read(_rpm, out var rpm) ? rpm / 60 : 0;
            double[] One(double? v) => v == null ? null : new[] { v.Value };
            void Show(int i, double[] now, double step, double[] old, double[] edge) => _charts[i].Show(now, step, old, edge, (double)_yellow[i].Value, (double)_red[i].Value, turn);
            Show(0, s.Velocity, _saved.LineHz, was?.Velocity, limit?.Velocity); Show(1, s.Envelope, .001, One(was?.EnvelopePeak), One(was?.EnvelopePeak));
            Show(2, s.EnvelopeLines, Analyzer.EnvelopeLineHz, was?.EnvelopeLines, limit?.EnvelopeLines); Show(3, _saved.Trend, Analyzer.StepSec, One(was?.VelocityRms), One(was?.VelocityRms));
            double[] Values(Spectra x) => new[] { x.Velocity.Max(), x.EnvelopePeak, x.EnvelopeLines.Max(), x.VelocityRms }; double[] a = Values(s), b = was == null ? null : Values(was);
            for (int i = 0; i < Reference.Count; i++)
            {
                Set(_is[i], N(a[i])); Set(_was[i], b == null ? "–" : N(b[i])); Set(_times[i], ratios == null ? "–" : "×" + ratios[i].Ratio.ToString("0.0"));
                _times[i].ForeColor = ratios == null ? Ink : ratios[i].Ratio > (double)_red[i].Value ? Bad : ratios[i].Ratio > (double)_yellow[i].Value ? Color.FromArgb(180, 120, 0) : Good;
            }
            Set(_axes, "Сейчас по осям, мм/с:  X " + N(s.Axes[0]) + "   Y " + N(s.Axes[1]) + "   Z " + N(s.Axes[2]));
        }

        private void Buttons()
        {
            bool on = _live != null, demo = _emulator != null, ready = on && _live.Spectra != null;
            Set(_connect, on && !demo ? "Отключить" : "Подключить датчик"); _connect.Enabled = !_busy && !demo;
            Set(_demo, demo && on ? "Закончить демо" : "Демо"); _demo.Enabled = !_busy && (!on || demo);
            Set(_go, !on ? "Сначала подключите датчик" : ready ? "Записать «до»" : "Жду первый спектр"); _go.Enabled = ready; _go.BackColor = ready ? Blue : Color.FromArgb(160, 170, 200);
            _remove.Enabled = Chosen != null; _save.Enabled = _saved != null && _saved.HasRecord && !_saving;
            var info = new List<string>();
            if (!on) info.Add(_busy ? "" : "Программа сама перейдёт в сеть EIWISER, интернет на это время пропадёт");
            else if (demo) info.Add("Демо: «до» записано само, через 12 с вибрация растёт");
            else
            {
                info.Add("WiSER 3X № " + _link.Serial); if (_link.Battery is double b) info.Add($"батарея {b:0.00} В"); if (_link.Signal is int q) info.Add($"Wi-Fi {q} %");
                if (_link.LagSec > .8) info.Add($"отстаёт на {_link.LagSec:0.0} с"); if (_link.Scans >= 3) info.Add($"Windows ищет сети ({_link.Scans} раз за минуту): закройте «Параметры» и список Wi-Fi");
            }
            Set(_info, string.Join(", ", info));
        }

        private void Follow()
        {
            Buttons(); Draw(); var s = _live; var now = s?.Spectra; var zone = s?.Zone ?? Zone.None; bool waiting = s != null && _link.Waiting, late = s != null && !waiting && _link.Silent;
            string title, text; var back = Color.White;
            if (_busy) { title = "Подключаюсь"; text = _link?.Doing ?? ""; }
            else if (s == null) { title = "Нет датчика"; text = _note ?? "Подключите датчик или включите демо."; if (_note != null) back = Warn; }
            else if (now == null) { title = waiting ? "Нет связи" : "Слушаю"; text = waiting ? _link.Doing : "Первый спектр будет через пару секунд."; if (waiting) back = Warn; }
            else
            {
                title = N(now.VelocityRms) + " мм/с"; var r = s.Ratios; var before = s.Before;
                if (waiting) { back = Warn; text = "Связь пропала, на экране последний сигнал. " + _link.Doing; }
                else if (late) { back = Color.Gainsboro; text = "Сигнал задержался, на экране последний."; }
                else if (r == null || before == null) text = "Общий уровень, СКЗ 2–1000 Гц, три оси вместе. Чтобы сравнивать, запишите «до».";
                else
                {
                    back = zone == Zone.Red ? Bad : zone == Zone.Yellow ? Warn : Good;
                    text = $"До было {N(before.Spectra.VelocityRms)} мм/с, сейчас ×{r[3].Ratio:0.00}" + (zone == Zone.None ? ". Выше порогов ничего нет." : ". " + s.Exceeded + ".");
                }
            }
            Set(_title, title); Set(_text, text); Fit(false);
            if (_state.BackColor != back) { _state.BackColor = back; _title.ForeColor = _text.ForeColor = back == Good || back == Bad ? Color.White : Ink; }
            if (_saved != null) Set(_log, string.Join("\n", _saved.LastEvents(5)));
            _voice.State(s == null ? null : waiting ? "lost" : late ? null : zone == Zone.Red ? "red" : zone == Zone.Yellow ? "yellow" : null);
            if (_emulator == null || now == null) return;
            if (!_demoAt.IsRunning && _saved.Trend.Length > 12) { _demoAt.Restart(); Record(); }
            _emulator.Now = _demoAt.Elapsed.TotalSeconds % 36 > 12 ? Emulator.Sound.Worse : Emulator.Sound.Run;
        }

        // Крупный заголовок: виден издалека, но должен помещаться целиком.
        private string _fitted;
        private void Fit(bool resized)
        {
            if (!resized && _fitted?.Length == _title.Text.Length || _title.Width < 50 || _title.Height < 20) return;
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
        private async Task Connect(string host, int port)
        {
            _busy = true; _note = null; var link = new Link(host, port); link.Log += Journal.Add; _link = link;
            try
            {
                await Task.Run(link.Open);
                var s = new Live(link.Rate, Protocol.DefaultCalibration / Protocol.Sensitivity, _emulator != null);
                s.Log += Journal.Add; link.Samples += s.Push; link.Gap += s.Lose; link.Lost += t => Ui(() => { if (_link == link) Disconnect(t); });
                _live = _saved = s; Limits(); if (_emulator != null) { _befores = new Befores(null); Fill(null); } else Choose();
                link.Start(); Awake(true);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is TimeoutException || ex is InvalidOperationException || ex is OperationCanceledException)
            {
                bool demo = _emulator != null; var adapters = Network.Adapters(); link.Dispose(); _emulator?.Dispose(); _emulator = null; _link = null; _live = null;
                Journal.Add(ex.ToString()); foreach (var a in adapters) Journal.Add($"адаптер {a.Name}, Wi-Fi {a.Wireless}, DHCP {a.Automatic}: {string.Join(", ", a.Addresses.Select(x => x.ToString()))}");
                _busy = false; if (!IsDisposed) Error("Нет связи с датчиком", (demo ? "" : Network.Explain(host, adapters) + "\n\n") + "Ответ Windows: " + ex.Message);
            }
            finally { _busy = false; }
        }

        private void Disconnect(string lost)
        {
            _link?.Dispose(); _link = null; _live = null; Awake(false); _note = lost; _demoAt.Reset();
            if (_emulator == null) return;
            _emulator.Dispose(); _emulator = null; if (_saved != null) _saved.Before = null; _befores = _real; Fill(null);
        }

        private async Task Demo() { _emulator = new Emulator(); if (Read(_rpm, out var rpm) && rpm >= 60 && rpm <= 3000) _emulator.Rpm = rpm; await Connect("127.0.0.1", _emulator.Port); }

        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
        /// <summary>Пока датчик подключён, компьютер и экран не засыпают.</summary>
        private static void Awake(bool on) => SetThreadExecutionState(on ? 0x80000003u : 0x80000000u);

        // ------------------------------------------------------------ запись
        private async Task Save()
        {
            var s = _saved; if (s == null) return;
            string name = string.Concat(_name.Text.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            using var d = new SaveFileDialog { Filter = "Архив|*.zip", FileName = "Vibro_" + (name.Length > 0 ? name + "_" : "") + Live.Stamp(DateTime.Now).Replace(' ', '_') + ".zip" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            _saving = true;
            try { await Task.Run(() => { using var f = File.Create(d.FileName); s.Save(f); }); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Error("Не удалось сохранить", ex.Message); }
            finally { _saving = false; }
        }
    }
}
