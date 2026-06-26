using VrSeats.Core.Seats;

namespace VrSeats.Host;

/// <summary>A scrollable window that renders an OccupancyMatrix as a colored seat × segment grid.</summary>
public sealed class OccupancyView : Form
{
    public OccupancyView(OccupancyMatrix matrix, string title)
    {
        Text = title;
        Width = 1000;
        Height = 800;
        StartPosition = FormStartPosition.CenterScreen;

        var hover = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, BackColor = SystemColors.ControlLight };
        var legend = new Label
        {
            Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft,
            Text = "  ■ free    ■ taken     — columns are sellable segments; rows are seats grouped by coach"
        };
        legend.Paint += (s, e) =>
        {
            e.Graphics.FillRectangle(new SolidBrush(ChartControl.FreeColor), 4, 6, 12, 12);
            e.Graphics.FillRectangle(new SolidBrush(ChartControl.TakenColor), 70, 6, 12, 12);
        };

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var chart = new ChartControl(matrix) { Location = new Point(0, 0) };
        chart.HoverInfo += info => hover.Text = "  " + info;
        scroll.Controls.Add(chart);

        Controls.Add(scroll);
        Controls.Add(hover);
        Controls.Add(legend);
    }

    /// <summary>Custom-painted grid; sized to its content so the parent panel scrolls it.</summary>
    private sealed class ChartControl : Control
    {
        public static readonly Color FreeColor = Color.FromArgb(96, 196, 120);
        public static readonly Color TakenColor = Color.FromArgb(222, 96, 96);

        private const int LeftMargin = 110;
        private const int TopMargin = 70;
        private const int CellW = 46;
        private const int CellH = 16;

        private readonly OccupancyMatrix _m;
        private readonly List<(SeatKey key, SeatInfo info)> _rows;
        public event Action<string>? HoverInfo;

        public ChartControl(OccupancyMatrix m)
        {
            _m = m;
            _rows = m.Seats.OrderBy(k => k.Key.Coach).ThenBy(k => k.Key.Floor).ThenBy(k => k.Key.Number)
                           .Select(k => (k.Key, k.Value)).ToList();
            DoubleBuffered = true;
            Size = new Size(LeftMargin + _m.SegmentCount * CellW + 20, TopMargin + _rows.Count * CellH + 20);
            Font = new Font("Consolas", 8f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int row = (e.Y - TopMargin) / CellH;
            if (row < 0 || row >= _rows.Count) { HoverInfo?.Invoke(""); return; }
            var (key, info) = _rows[row];
            var taken = new List<string>();
            for (int s = 0; s < _m.SegmentCount; s++)
                if ((_m.MaskFor(key) & (1UL << s)) != 0) taken.Add($"{_m.Stops[s]}→{_m.Stops[s + 1]}");
            HoverInfo?.Invoke($"coach {key.Coach} floor {key.Floor} seat {key.Number}  [{info.ProductType} {info.Position}]  " +
                              (taken.Count == 0 ? "free entire route" : "taken: " + string.Join(", ", taken)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.White);
            using var grid = new Pen(Color.FromArgb(220, 220, 220));
            using var stopPen = new Pen(Color.FromArgb(120, 120, 120));
            using var text = new SolidBrush(Color.Black);
            using var freeB = new SolidBrush(FreeColor);
            using var takenB = new SolidBrush(TakenColor);

            // Column headers: stop codes at each segment boundary (rotated).
            for (int i = 0; i <= _m.SegmentCount; i++)
            {
                int x = LeftMargin + i * CellW;
                g.DrawLine(stopPen, x, TopMargin - 6, x, TopMargin + _rows.Count * CellH);
                var st = g.Save();
                g.TranslateTransform(x + 2, TopMargin - 8);
                g.RotateTransform(-55);
                g.DrawString(_m.Stops[i], Font, text, 0, 0);
                g.Restore(st);
            }

            int lastCoach = int.MinValue;
            for (int r = 0; r < _rows.Count; r++)
            {
                var (key, _) = _rows[r];
                int y = TopMargin + r * CellH;

                // Coach separator + label when the coach changes.
                if (key.Coach != lastCoach)
                {
                    lastCoach = key.Coach;
                    g.DrawLine(stopPen, 0, y, LeftMargin + _m.SegmentCount * CellW, y);
                    g.DrawString($"Coach {key.Coach}", Font, text, 2, y + 1);
                }
                g.DrawString($"{key.Floor}/{key.Number}", Font, text, 52, y + 1);

                ulong mask = _m.MaskFor(key);
                for (int s = 0; s < _m.SegmentCount; s++)
                {
                    int x = LeftMargin + s * CellW;
                    bool taken = (mask & (1UL << s)) != 0;
                    g.FillRectangle(taken ? takenB : freeB, x + 1, y + 1, CellW - 2, CellH - 2);
                }
            }
        }
    }
}
