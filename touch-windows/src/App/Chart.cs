using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Kasanie
{
    /// <summary>График с ползунком масштаба по вертикали. Кроме сигнала рисует записанное «до» и границы зон.</summary>
    internal sealed class Chart : TableLayoutPanel
    {
        private const int Steps = 200;
        private readonly TrackBar _scale = new TrackBar { Orientation = Orientation.Vertical, Dock = DockStyle.Fill, TickStyle = TickStyle.None, AutoSize = false, Maximum = Steps, SmallChange = 5, LargeChange = 20, Margin = new Padding(0) };
        private readonly CheckBox _auto = new CheckBox { Text = "Авто", Checked = true, AutoSize = true, Margin = new Padding(6, 1, 0, 0) };
        private readonly ComboBox _range = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 82, Margin = new Padding(6, 0, 0, 0) };
        private readonly Plot _plot;
        private readonly double _low, _high; private bool _own;

        /// <summary>Верх шкалы, поставленный рукой; 0, если масштаб выбирается сам.</summary>
        public double Manual
        {
            get => _auto.Checked ? 0 : Top;
            set { if (value < _low || value > _high) return; _auto.Checked = false; Turn(value); }
        }
        private new double Top => _low * Math.Pow(_high / _low, _scale.Value / (double)Steps);

        /// <summary>Длина оси времени, с.</summary>
        public double Span { set => _plot.Right = value; }

        /// <param name="ranges">Правый край оси, Гц; пусто: по оси время.</param>
        public Chart(string title, string unit, double low, double high, params int[] ranges)
        {
            _low = low; _high = high; Dock = DockStyle.Fill; ColumnCount = 2; RowCount = 2; Margin = new Padding(3);
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30)); ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            RowStyles.Add(new RowStyle(SizeType.AutoSize)); RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _plot = new Plot { Dock = DockStyle.Fill, Unit = unit, Hz = ranges.Length > 0, Right = 2, Margin = new Padding(0) };
            var head = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
            head.Controls.Add(new Label { Text = title, AutoSize = true, Margin = new Padding(3, 3, 0, 0) }); head.Controls.Add(_auto);
            if (ranges.Length > 0)
            {
                _range.Items.AddRange(ranges.Select(r => (object)("до " + r + " Гц")).ToArray());
                _range.SelectedIndexChanged += (s, e) => { _plot.Right = ranges[_range.SelectedIndex]; _plot.Invalidate(); };
                _range.SelectedIndex = 0; head.Controls.Add(_range);
            }
            Controls.Add(head, 0, 0); SetColumnSpan(head, 2); Controls.Add(_scale, 0, 1); Controls.Add(_plot, 1, 1);
            _scale.ValueChanged += (s, e) => { if (!_own) _auto.Checked = false; _plot.Top = Top; _plot.Invalidate(); };
            _auto.CheckedChanged += (s, e) => { if (_auto.Checked) Fit(); };
            Turn(Math.Sqrt(low * high));
        }

        private void Turn(double top)
        {
            _own = true; _scale.Value = Math.Clamp((int)Math.Round(Steps * Math.Log(top / _low) / Math.Log(_high / _low)), 0, Steps); _own = false;
            _plot.Top = Top; _plot.Invalidate();
        }

        // Границы зон должны быть видны, но не ценой того, что сам сигнал станет плоским.
        private void Fit()
        {
            if (_plot.Now == null) return;
            double need = _plot.Highest() * 1.25;
            if (need > Top || need < Top / 2.5) Turn(Math.Clamp(need * 1.2, _low, _high));
        }

        /// <param name="step">Шаг точек по оси: Гц или секунды.</param>
        /// <param name="was">Записанное «до»: линия спектра, одно число или null.</param>
        /// <param name="limit">То, что умножается на коэффициенты зон; в том же виде.</param>
        public void Show(double[] now, double step, double[] was, double[] limit, double yellow, double red, double turnHz)
        {
            _plot.Now = now; _plot.Step = step; _plot.Was = was; _plot.Limit = limit; _plot.Yellow = yellow; _plot.Red = red; _plot.TurnHz = turnHz;
            if (_auto.Checked) Fit(); _plot.Invalidate();
        }

        private sealed class Plot : Panel
        {
            public string Unit; public bool Hz; public new double Top, Right; public double[] Now, Was, Limit; public double Step, Yellow, Red, TurnHz;
            private int _mouse = -1;

            public Plot()
            {
                DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White;
                MouseMove += (s, e) => { _mouse = e.X; Invalidate(); }; MouseLeave += (s, e) => { _mouse = -1; Invalidate(); };
            }

            private int Count => Math.Min(Now.Length, (int)(Right / Step) + 1);
            private static double At(double[] a, int i) => a.Length == 1 ? a[0] : i < a.Length ? a[i] : 0;
            public double Highest() => Math.Max(Now.Take(Count).Max(), Was == null ? 0 : (Limit.Length == 1 ? Limit[0] : Limit.Take(Count).Max()) * Math.Min(Yellow, 3));
            private static string N(double v) => v.ToString(v == 0 || v >= 10 ? "0" : v >= 1 ? "0.0" : v >= .1 ? "0.00" : v >= .01 ? "0.000" : "0.0000", CultureInfo.GetCultureInfo("ru-RU"));

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; int line = Font.Height; var area = new RectangleF(line * 3.2f, line * .4f, ClientSize.Width - line * 3.8f, ClientSize.Height - line * 1.7f);
                if (area.Width < 20 || area.Height < 20) return;
                float X(double v) => area.Left + (float)(v / Right * area.Width);
                float Y(double v) => area.Bottom - (float)(Math.Min(v / Top, 1.02) * area.Height);
                using var grid = new Pen(Color.FromArgb(225, 229, 238)); using var ink = new SolidBrush(Color.DimGray);
                using var far = new StringFormat { Alignment = StringAlignment.Far }; using var mid = new StringFormat { Alignment = StringAlignment.Center };
                using var small = new Font(Font.FontFamily, Font.Size * .8f);
                for (int i = 0; i <= 4; i++)
                {
                    float y = Y(Top * i / 4), x = X(Right * i / 4);
                    g.DrawLine(grid, area.Left, y, area.Right, y); g.DrawLine(grid, x, area.Top, x, area.Bottom);
                    if (i % 2 == 0) g.DrawString(N(Top * i / 4), small, ink, area.Left - 3, y - (i == 0 ? line : line * .4f), far);
                    g.DrawString((Right * i / 4).ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + (i == 4 ? Hz ? " Гц" : " с" : ""), small, ink, i == 4 ? area.Right + 4 : x, area.Bottom + 2, i == 4 ? far : mid);
                }
                g.DrawString(Unit, small, ink, area.Left - 3, area.Top + line * .9f, far);
                if (Now == null) return;
                g.SetClip(area); g.SmoothingMode = SmoothingMode.AntiAlias; int n = Count;
                void Curve(Func<int, double> f, Color c, float w)
                {
                    using var pen = new Pen(c, w) { LineJoin = LineJoin.Round }; var p = Enumerable.Range(0, n).Select(i => new PointF(X(i * Step), Y(f(i)))).ToArray();
                    if (p.Length > 1) g.DrawLines(pen, p);
                }
                if (Hz && TurnHz > 0)
                {
                    using var dash = new Pen(Color.FromArgb(150, 160, 190)) { DashStyle = DashStyle.Dash };
                    g.DrawLine(dash, X(TurnHz), area.Top, X(TurnHz), area.Bottom); g.DrawString("1×", small, ink, X(TurnHz) + 1, area.Top + line * .9f);
                }
                if (Was != null)
                {
                    if (Red > 0) Curve(i => At(Limit, i) * Red, Color.FromArgb(208, 36, 28), 1.5f);
                    if (Yellow > 0) Curve(i => At(Limit, i) * Yellow, Color.FromArgb(230, 170, 0), 1.5f);
                    Curve(i => At(Was, i), Color.FromArgb(130, 135, 150), 1.8f);
                }
                Curve(i => Now[i], Color.FromArgb(18, 64, 224), 1.3f);
                if (_mouse < area.Left || _mouse > area.Right) return;
                int at = Math.Clamp((int)Math.Round((_mouse - area.Left) / area.Width * Right / Step), 0, n - 1);
                // На широкой оси в одну точку экрана попадает много линий: показать самую высокую рядом.
                int reach = (int)(4 / area.Width * Right / Step); at = Enumerable.Range(Math.Max(0, at - reach), Math.Min(n - 1, at + reach) - Math.Max(0, at - reach) + 1).OrderByDescending(i => Now[i]).First();
                using var cursor = new Pen(Color.FromArgb(90, 95, 110)); g.DrawLine(cursor, X(at * Step), area.Top, X(at * Step), area.Bottom);
                g.DrawString((at * Step).ToString(Hz ? "0.0" : "0.000", CultureInfo.GetCultureInfo("ru-RU")) + (Hz ? " Гц: " : " с: ") + N(Now[at]) + " " + Unit + (Was == null ? "" : $", до {N(At(Was, at))}"), small, Brushes.Black, area.Right - 3, area.Top, far);
            }
        }
    }
}
