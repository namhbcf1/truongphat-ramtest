using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RamTestPro
{
    public enum RamLayoutMode
    {
        X8SingleRank, // 8 chips C1..C8 (1 side)
        X8DualRank,   // 8 chips Front (Rank 0) + 8 chips Back (Rank 1)
        X16FourChip,  // 4 chips x16 (LPDDR / Onboard / 8GB x16)
        Ddr5DualSub   // DDR5 Sub-channel A (4 chips) + Sub-channel B (4 chips)
    }

    public static class Theme
    {
        // Anodized Tungsten Hardware Bench Chassis Tokens
        public static readonly Color BgDark = Color.FromArgb(20, 22, 26);        // #14161A Chassis Graphite
        public static readonly Color SidebarBg = Color.FromArgb(15, 17, 20);     // #0F1114 Recessed Meter Well
        public static readonly Color CardBg = Color.FromArgb(27, 30, 36);        // #1B1E24 Panel Face
        public static readonly Color CardBorder = Color.FromArgb(48, 53, 64);    // #303540 Machined Rule
        public static readonly Color AccentCyan = Color.FromArgb(125, 174, 248); // #7DAEF8 Signal Readout Blue
        public static readonly Color AccentBlue = Color.FromArgb(31, 87, 184);   // #1F57B8 Cobalt Switch
        public static readonly Color AccentGreen = Color.FromArgb(74, 194, 107); // #4AC26B Phosphor Green
        public static readonly Color AccentAmber = Color.FromArgb(227, 179, 65); // #E3B341 Trace Amber
        public static readonly Color AccentRed = Color.FromArgb(232, 77, 74);    // #E84D4A Fault Red
        public static readonly Color TextPrimary = Color.FromArgb(230, 234, 240);// #E6EAF0 Silkscreen White
        public static readonly Color TextMuted = Color.FromArgb(141, 150, 165);  // #8D96A5 Engraved Grey

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (d <= 0) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class DarkComboBox : ComboBox
    {
        public DarkComboBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.SidebarBg;
            ForeColor = Theme.TextPrimary;
            ItemHeight = 25;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(31, 61, 117) : Theme.SidebarBg;
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            string text = GetItemText(Items[e.Index]);
            using (var tb = new SolidBrush(Theme.TextPrimary))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height);
                e.Graphics.DrawString(text, e.Font, tb, r, sf);
            }
        }
    }

    public class RoundedCard : Panel
    {
        public int CornerRadius { get; set; }
        public Color BorderColor { get; set; }
        public Color FillColor { get; set; }
        public Color AccentBarColor { get; set; }

        public RoundedCard()
        {
            DoubleBuffered = true;
            CornerRadius = 2;
            BorderColor = Theme.CardBorder;
            FillColor = Theme.CardBg;
            AccentBarColor = Color.Empty;
            BackColor = Color.Transparent;
            Padding = new Padding(12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            var rect = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                g.FillRectangle(fill, rect);
                if (AccentBarColor != Color.Empty)
                {
                    using (var ab = new SolidBrush(AccentBarColor))
                        g.FillRectangle(ab, 0, 0, 2, Height);
                }
                g.DrawRectangle(pen, rect);
            }
            base.OnPaint(e);
        }
    }

    /// <summary>
    /// Precision 24-segment hardware bench meter & digital counter replacing circular AI gauges.
    /// Keeps existing RadialGauge API for drop-in compatibility.
    /// </summary>
    public class RadialGauge : Control
    {
        private double _value;
        private string _centerText = "0%";
        private string _subText = "Sẵn sàng";
        private Color _ringColor = Theme.AccentCyan;

        public double Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        public string CenterText
        {
            get { return _centerText; }
            set { _centerText = value; Invalidate(); }
        }

        public string SubText
        {
            get { return _subText; }
            set { _subText = value; Invalidate(); }
        }

        public Color RingColor
        {
            get { return _ringColor; }
            set { _ringColor = value; Invalidate(); }
        }

        public RadialGauge()
        {
            DoubleBuffered = true;
            Size = new Size(190, 170);
            BackColor = Theme.SidebarBg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var well = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using (var bg = new SolidBrush(Theme.SidebarBg))
            using (var bd = new Pen(Color.FromArgb(42, 47, 57), 1f))
            {
                g.FillRectangle(bg, well);
                g.DrawRectangle(bd, well);
            }

            int padX = 14;
            int innerW = Math.Max(40, Width - padX * 2);

            // Small square indicator LED + label
            using (var led = new SolidBrush(_ringColor))
            using (var fLbl = new Font("Segoe UI", 8.5f, FontStyle.Regular))
            using (var bLbl = new SolidBrush(Theme.TextMuted))
            {
                g.FillRectangle(led, padX, 14, 7, 7);
                g.DrawString("Tiến độ chu kỳ", fLbl, bLbl, padX + 12, 10);
            }

            // Monospace digital percentage readout
            using (var fBig = new Font("Consolas", 23f, FontStyle.Bold))
            using (var bBig = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString(_centerText, fBig, bBig, padX - 2, 34);
            }

            // 24-segment horizontal LED bar
            int segCount = 24;
            int barY = Math.Max(82, Height / 2 + 2);
            int barH = 16;
            int segGap = 2;
            float segW = Math.Max(3f, (innerW - (segCount - 1) * segGap) / (float)segCount);
            int litCount = (int)Math.Round((_value / 100.0) * segCount);

            using (var bOff = new SolidBrush(Color.FromArgb(32, 36, 44)))
            using (var bOn = new SolidBrush(_ringColor))
            using (var bHi = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
            {
                for (int i = 0; i < segCount; i++)
                {
                    int sx = padX + (int)Math.Round(i * (segW + segGap));
                    int sw = Math.Max(2, (int)Math.Floor(segW));
                    g.FillRectangle(i < litCount ? bOn : bOff, sx, barY, sw, barH);
                    if (i < litCount)
                        g.FillRectangle(bHi, sx, barY, sw, 2);
                }
            }

            // Scale ruler ticks below bar
            int tickY = barY + barH + 5;
            using (var tickPen = new Pen(Color.FromArgb(62, 68, 80), 1f))
            using (var fScale = new Font("Consolas", 7.4f))
            using (var bScale = new SolidBrush(Theme.TextMuted))
            using (var sfRight = new StringFormat { Alignment = StringAlignment.Far })
            using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center })
            {
                g.DrawLine(tickPen, padX, tickY, padX + innerW, tickY);
                g.DrawString("0%", fScale, bScale, padX, tickY + 3);
                g.DrawString("50%", fScale, bScale, new RectangleF(padX, tickY + 3, innerW, 14), sfCenter);
                g.DrawString("100%", fScale, bScale, new RectangleF(padX, tickY + 3, innerW, 14), sfRight);
            }

            // Footer pass/sub-status line
            using (var fSub = new Font("Consolas", 8.6f, FontStyle.Bold))
            using (var bSub = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString(_subText, fSub, bSub, padX, Math.Max(tickY + 20, Height - 26));
            }
        }
    }

    public class LiveBandwidthChart : Control
    {
        private readonly List<double> _points = new List<double>();
        private const int MaxPoints = 90;
        public string Title { get; set; }
        public string Unit { get; set; }
        public Color LineColor { get; set; }
        public string EmptyText { get; set; }

        public LiveBandwidthChart()
        {
            DoubleBuffered = true;
            Title = "Tốc độ ghi/đọc trên bus";
            Unit = "MB/s";
            LineColor = Theme.AccentCyan;
            EmptyText = "Chờ dữ liệu đo từ luồng test...";
            BackColor = Theme.CardBg;
        }

        public void AddPoint(double val)
        {
            _points.Add(Math.Max(0, val));
            if (_points.Count > MaxPoints) _points.RemoveAt(0);
            Invalidate();
        }

        public void Clear()
        {
            _points.Clear();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var padL = 56; var padR = 14; var padT = 34; var padB = 22;
            var plot = new Rectangle(padL, padT, Math.Max(10, Width - padL - padR), Math.Max(10, Height - padT - padB));

            using (var fTitle = new Font("Segoe UI", 9.3f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString(Title, fTitle, bTitle, 8, 6);
            }

            double maxVal = Unit == "lỗi/s" ? 10 : 1000;
            foreach (var p in _points) if (p > maxVal) maxVal = p;
            maxVal = Unit == "lỗi/s" ? Math.Ceiling(maxVal / 5.0) * 5.0 : Math.Ceiling(maxVal / 500.0) * 500.0;

            using (var well = new SolidBrush(Theme.SidebarBg))
            using (var framePen = new Pen(Color.FromArgb(46, 52, 62), 1f))
            using (var gridPen = new Pen(Color.FromArgb(35, 40, 49), 1f) { DashStyle = DashStyle.Dot })
            using (var fAxis = new Font("Consolas", 7.8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                g.FillRectangle(well, plot);
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    if (i > 0 && i < 4) g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    double lblVal = maxVal * (4 - i) / 4.0;
                    g.DrawString(string.Format("{0:0}", lblVal), fAxis, bAxis, 4, y - 6);
                }
                for (int c = 1; c < 6; c++)
                {
                    int x = plot.Left + (plot.Width * c) / 6;
                    g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
                }
                g.DrawRectangle(framePen, plot);
            }

            if (_points.Count < 2)
            {
                using (var fEmpty = new Font("Consolas", 8.6f))
                using (var bEmpty = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(EmptyText, fEmpty, bEmpty, plot, sf);
                }
                return;
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] pts = new PointF[_points.Count];
            for (int i = 0; i < _points.Count; i++)
            {
                float x = plot.Left + (float)i / (MaxPoints - 1) * plot.Width;
                float y = plot.Bottom - (float)(_points[i] / maxVal) * plot.Height;
                pts[i] = new PointF(x, Math.Max(plot.Top, Math.Min(plot.Bottom, y)));
            }

            using (var linePen = new Pen(LineColor, 1.8f))
            {
                g.DrawLines(linePen, pts);
            }

            var last = _points[_points.Count - 1];
            using (var fVal = new Font("Consolas", 9.0f, FontStyle.Bold))
            using (var bVal = new SolidBrush(LineColor))
            {
                string txt = string.Format("{0:0.0} {1}", last, Unit);
                var sz = g.MeasureString(txt, fVal);
                g.DrawString(txt, fVal, bVal, Width - sz.Width - 14, 7);
            }
        }
    }

    public class RamStickPcbPanel : Control
    {
        public long[] LaneErrors = new long[8];
        public bool IsTesting { get; set; }
        public RamLayoutMode LayoutMode { get; set; }
        public bool MultiStickAmbiguous { get; set; }

        public RamStickPcbPanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.CardBg;
            LayoutMode = RamLayoutMode.X8DualRank;
        }

        public void UpdateLanes(long[] counts, bool testing, bool multiStickAmbiguous)
        {
            if (counts != null && counts.Length == 8)
                Array.Copy(counts, LaneErrors, 8);
            IsTesting = testing;
            MultiStickAmbiguous = multiStickAmbiguous;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (LayoutMode == RamLayoutMode.X8DualRank)
            {
                int halfH = (Height - 14) / 2;
                DrawSinglePcb(g, new Rectangle(10, 4, Width - 20, halfH - 4), "Mặt trước (Rank 0 | Chip C1..C8)", 8, false, false);
                DrawSinglePcb(g, new Rectangle(10, halfH + 8, Width - 20, halfH - 4), "Mặt sau (Rank 1 | Cặp DQ đối diện C1B..C8B)", 8, true, false);
            }
            else if (LayoutMode == RamLayoutMode.X16FourChip)
            {
                DrawSinglePcb(g, new Rectangle(10, 12, Width - 20, Height - 24), "Kiến trúc x16 / LPDDR Onboard (4 chip 16-bit: C1..C4)", 4, false, false);
            }
            else if (LayoutMode == RamLayoutMode.Ddr5DualSub)
            {
                DrawSinglePcb(g, new Rectangle(10, 12, Width - 20, Height - 24), "DDR5 Dual Sub-Channel (Kênh A: A1..A4 | Kênh B: B1..B4)", 8, false, true);
            }
            else
            {
                DrawSinglePcb(g, new Rectangle(10, 12, Width - 20, Height - 24), "RAM x8 Single Rank (1 mặt | 8 chip C1..C8)", 8, false, false);
            }
        }

        private void DrawSinglePcb(Graphics g, Rectangle bounds, string title, int chipCount, bool isBackSide, bool isDdr5)
        {
            using (var fTitle = new Font("Segoe UI", 8.8f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString(title, fTitle, bTitle, bounds.X + 2, bounds.Y);
            }

            // Matte FR-4 soldermask substrate
            var pcbRect = new Rectangle(bounds.X, bounds.Y + 20, bounds.Width, Math.Max(68, bounds.Height - 22));
            using (var pcbBrush = new SolidBrush(Color.FromArgb(22, 38, 30)))
            using (var pcbPen = new Pen(Color.FromArgb(45, 78, 62), 1f))
            {
                g.FillRectangle(pcbBrush, pcbRect);
                g.DrawRectangle(pcbPen, pcbRect);
            }

            // Matte gold edge fingers + alignment key notch
            int pinCount = Math.Max(36, pcbRect.Width / 8);
            int notchIndex = (int)(pinCount * 0.56);
            using (var goldBrush = new SolidBrush(Color.FromArgb(196, 154, 46)))
            using (var notchBrush = new SolidBrush(Theme.CardBg))
            {
                for (int i = 0; i < pinCount; i++)
                {
                    if (Math.Abs(i - notchIndex) <= 1) continue;
                    int px = pcbRect.X + 10 + i * ((pcbRect.Width - 20) / pinCount);
                    g.FillRectangle(goldBrush, px, pcbRect.Bottom - 7, 3, 6);
                }
                int nx = pcbRect.X + 10 + notchIndex * ((pcbRect.Width - 20) / pinCount);
                g.FillRectangle(notchBrush, nx - 2, pcbRect.Bottom - 8, 8, 9);
            }

            int marginX = 18;
            int gap = isDdr5 ? 10 : 12;
            int extraCenterGap = isDdr5 ? 24 : 0;
            int chipW = (pcbRect.Width - marginX * 2 - gap * (chipCount - 1) - extraCenterGap) / chipCount;
            int chipH = pcbRect.Height - 18;
            int chipY = pcbRect.Y + 5;

            using (var fChip = new Font("Consolas", 9.5f, FontStyle.Bold))
            using (var fBits = new Font("Consolas", 7.4f))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int i = 0; i < chipCount; i++)
                {
                    int cx = pcbRect.X + marginX + i * (chipW + gap) + (isDdr5 && i >= 4 ? extraCenterGap : 0);
                    var chipRect = new Rectangle(cx, chipY, chipW, chipH);

                    long errs = chipCount == 4 ? (LaneErrors[i * 2] + LaneErrors[i * 2 + 1]) : LaneErrors[i];
                    bool suspect = errs > 0 && (isBackSide || MultiStickAmbiguous);

                    Color chipFill = errs > 0 ? (suspect ? Color.FromArgb(58, 43, 18) : Color.FromArgb(62, 22, 24)) : (IsTesting ? Color.FromArgb(24, 37, 62) : Color.FromArgb(21, 24, 30));
                    Color chipBorder = errs > 0 ? (suspect ? Theme.AccentAmber : Theme.AccentRed) : (IsTesting ? Theme.AccentCyan : Color.FromArgb(62, 118, 82));

                    using (var cBrush = new SolidBrush(chipFill))
                    using (var cPen = new Pen(chipBorder, errs > 0 ? 1.8f : 1f))
                    using (var pin1 = new SolidBrush(Color.FromArgb(120, 130, 145)))
                    {
                        g.FillRectangle(cBrush, chipRect);
                        g.DrawRectangle(cPen, chipRect);
                        g.FillRectangle(pin1, cx + 4, chipY + 4, 3, 3); // IC Pin-1 chamfer index mark
                    }

                    string name = isDdr5 ? (i < 4 ? "A" + (i + 1) : "B" + (i - 3)) : (isBackSide ? "C" + (i + 1) + "B" : "C" + (i + 1));
                    string bitRange = chipCount == 4 ? string.Format("DQ{0}-{1}", i * 16, i * 16 + 15) : string.Format("DQ{0}-{1}", i * 8, i * 8 + 7);
                    string status = errs > 0 ? (suspect ? string.Format("NGHI:{0}", errs) : string.Format("ERR:{0}", errs)) : (IsTesting ? "RUN" : "OK");

                    using (var bTxt = new SolidBrush(Theme.TextPrimary))
                    using (var bSub = new SolidBrush(errs > 0 ? Theme.AccentAmber : Theme.TextMuted))
                    {
                        float h3 = chipH / 3f;
                        g.DrawString(name, fChip, bTxt, new RectangleF(cx, chipY + 2, chipW, h3), sf);
                        g.DrawString(bitRange, fBits, bSub, new RectangleF(cx, chipY + h3, chipW, h3), sf);
                        Color stColor = errs > 0 ? (suspect ? Theme.AccentAmber : Theme.AccentRed) : (IsTesting ? Theme.AccentCyan : Theme.AccentGreen);
                        using (var stBrush = new SolidBrush(stColor))
                            g.DrawString(status, fBits, stBrush, new RectangleF(cx, chipY + h3 * 2f - 1f, chipW, h3), sf);
                    }
                }
            }
        }
    }

    public class BitMatrixPanel : Control
    {
        public ulong FaultMask { get; set; }

        public BitMatrixPanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.CardBg;
        }

        public void SetMask(ulong mask)
        {
            FaultMask = mask;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 9.0f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString("Bản đồ 64 đường dữ liệu DQ0..DQ63 (Xanh: bình thường | Đỏ: bit lỗi)", fTitle, bTitle, 10, 6);
            }

            int startX = 10, startY = 30;
            int cols = 16, rows = 4;
            int gap = 4;
            int cellW = Math.Max(20, (Width - 20 - gap * (cols - 1)) / cols);
            int cellH = Math.Max(18, (Height - 38 - gap * (rows - 1)) / rows);

            using (var fBit = new Font("Consolas", 8f, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int bit = 0; bit < 64; bit++)
                {
                    int r = bit / cols;
                    int c = bit % cols;
                    var rect = new Rectangle(startX + c * (cellW + gap), startY + r * (cellH + gap), cellW, cellH);
                    bool bad = ((FaultMask >> bit) & 1UL) != 0;

                    using (var fill = new SolidBrush(bad ? Color.FromArgb(88, 24, 27) : Color.FromArgb(20, 42, 30)))
                    using (var pen = new Pen(bad ? Theme.AccentRed : Color.FromArgb(46, 128, 78), 1f))
                    using (var txtBr = new SolidBrush(bad ? Color.White : Theme.TextPrimary))
                    {
                        g.FillRectangle(fill, rect);
                        g.DrawRectangle(pen, rect);
                        g.DrawString(bit.ToString("00"), fBit, txtBr, rect, sf);
                    }
                }
            }
        }
    }

    public class LatencyLadderChart : Control
    {
        private List<LatencyPoint> _points = new List<LatencyPoint>();

        public LatencyLadderChart()
        {
            DoubleBuffered = true;
            BackColor = Theme.CardBg;
        }

        public void SetData(List<LatencyPoint> pts)
        {
            _points = pts ?? new List<LatencyPoint>();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 9.3f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString("Bậc thang độ trễ Pointer-Chasing (L1 -> L2 -> L3 -> Main DRAM, ns)", fTitle, bTitle, 10, 6);
            }

            var plot = new Rectangle(52, 34, Math.Max(40, Width - 68), Math.Max(40, Height - 68));
            using (var well = new SolidBrush(Theme.SidebarBg))
            using (var framePen = new Pen(Color.FromArgb(46, 52, 62), 1f))
            {
                g.FillRectangle(well, plot);
                g.DrawRectangle(framePen, plot);
            }

            if (_points == null || _points.Count == 0)
            {
                using (var f = new Font("Consolas", 8.8f))
                using (var b = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Chạy đo độ trễ L1 -> DRAM để hiển thị dữ liệu theo tầng nhớ.", f, b, plot, sf);
                }
                return;
            }

            double maxNs = 10;
            foreach (var p in _points) if (p.LatencyNs > maxNs) maxNs = p.LatencyNs;
            maxNs = Math.Ceiling(maxNs / 10.0) * 10.0;

            using (var gridPen = new Pen(Color.FromArgb(35, 40, 49), 1f) { DashStyle = DashStyle.Dot })
            using (var fAxis = new Font("Consolas", 7.8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    if (i > 0 && i < 4) g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    g.DrawString(string.Format("{0:0}ns", maxNs * (4 - i) / 4.0), fAxis, bAxis, 4, y - 6);
                }
            }

            int count = _points.Count;
            int gap = 14;
            int barW = Math.Max(26, (plot.Width - gap * (count + 1)) / count);

            using (var fLbl = new Font("Consolas", 8f, FontStyle.Bold))
            using (var fVal = new Font("Consolas", 8.4f, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
            {
                for (int i = 0; i < count; i++)
                {
                    var pt = _points[i];
                    int barH = Math.Max(6, (int)((pt.LatencyNs / maxNs) * plot.Height));
                    int bx = plot.Left + gap + i * (barW + gap);
                    int by = plot.Bottom - barH;
                    var rect = new Rectangle(bx, by, barW, barH);

                    Color barColor = pt.TierHint == "L1 Cache" ? Theme.AccentCyan :
                                     (pt.TierHint == "L2 Cache" ? Color.FromArgb(72, 128, 224) :
                                     (pt.TierHint == "L3 Cache" ? Theme.AccentAmber : Theme.AccentGreen));

                    using (var fill = new SolidBrush(Color.FromArgb(205, barColor)))
                    using (var topCap = new SolidBrush(barColor))
                    {
                        g.FillRectangle(fill, rect);
                        g.FillRectangle(topCap, bx, by, barW, 2);
                    }

                    using (var bVal = new SolidBrush(Theme.TextPrimary))
                    using (var bSub = new SolidBrush(Theme.TextMuted))
                    using (var bTier = new SolidBrush(barColor))
                    {
                        g.DrawString(string.Format("{0:0.0}ns", pt.LatencyNs), fVal, bVal, new RectangleF(bx - 8, by - 16, barW + 16, 15), sf);
                        g.DrawString(pt.Label, fLbl, bSub, new RectangleF(bx - 8, plot.Bottom + 4, barW + 16, 15), sf);
                        g.DrawString(pt.TierHint.Replace(" Cache", "").Replace("Main ", ""), fLbl, bTier, new RectangleF(bx - 8, plot.Bottom + 18, barW + 16, 14), sf);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Dual-axis oscilloscope graph plotting CPU/RAM temperature (°C) alongside cumulative errors over time.
    /// </summary>
    public class ThermalChartPanel : Control
    {
        private List<ThermalSample> _samples = new List<ThermalSample>();

        public ThermalChartPanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.CardBg;
        }

        public void SetSamples(List<ThermalSample> list)
        {
            _samples = list != null ? new List<ThermalSample>(list) : new List<ThermalSample>();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 9.3f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            using (var fLeg = new Font("Consolas", 8.0f, FontStyle.Bold))
            {
                g.DrawString("Biểu đồ Nhiệt độ (°C) và Lỗi tích lũy theo thời gian", fTitle, bTitle, 10, 6);
                g.DrawString("[CPU C]", fLeg, new SolidBrush(Theme.AccentAmber), Width - 252, 8);
                g.DrawString("[RAM C]", fLeg, new SolidBrush(Theme.AccentCyan), Width - 182, 8);
                g.DrawString("[LỖI]", fLeg, new SolidBrush(Theme.AccentRed), Width - 102, 8);
            }

            var plot = new Rectangle(46, 32, Math.Max(40, Width - 96), Math.Max(40, Height - 56));
            using (var well = new SolidBrush(Theme.SidebarBg))
            using (var framePen = new Pen(Color.FromArgb(46, 52, 62), 1f))
            {
                g.FillRectangle(well, plot);
                g.DrawRectangle(framePen, plot);
            }

            if (_samples == null || _samples.Count < 2)
            {
                using (var f = new Font("Consolas", 8.8f))
                using (var b = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Chờ dữ liệu cảm biến trong khi chạy test hoặc nạp Mẫu lỗi nhiệt.", f, b, plot, sf);
                }
                return;
            }

            double maxT = 60, minT = 20;
            long maxErr = 1;
            bool hasTemp = false;
            foreach (var s in _samples)
            {
                if (!double.IsNaN(s.CpuTempC)) { hasTemp = true; if (s.CpuTempC > maxT) maxT = s.CpuTempC; if (s.CpuTempC < minT) minT = s.CpuTempC; }
                if (!double.IsNaN(s.RamTempC)) { hasTemp = true; if (s.RamTempC > maxT) maxT = s.RamTempC; if (s.RamTempC < minT) minT = s.RamTempC; }
                if (s.CumulativeErrors > maxErr) maxErr = s.CumulativeErrors;
            }
            maxT = Math.Ceiling((maxT + 5) / 10.0) * 10.0;
            minT = Math.Max(0, Math.Floor((minT - 5) / 10.0) * 10.0);
            if (maxT <= minT) maxT = minT + 40;

            using (var gridPen = new Pen(Color.FromArgb(35, 40, 49), 1f) { DashStyle = DashStyle.Dot })
            using (var fAxis = new Font("Consolas", 7.8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            using (var bRed = new SolidBrush(Theme.AccentRed))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    if (i > 0 && i < 4) g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    double tv = maxT - ((maxT - minT) * i) / 4.0;
                    g.DrawString(string.Format("{0:0}C", tv), fAxis, bAxis, 4, y - 6);
                    long ev = (long)Math.Round(maxErr * (4 - i) / 4.0);
                    g.DrawString(ev.ToString(), fAxis, bRed, plot.Right + 6, y - 6);
                }
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            double maxSec = Math.Max(1.0, _samples[_samples.Count - 1].Seconds);
            var errPts = new List<PointF>();
            var cpuPts = new List<PointF>();
            var ramPts = new List<PointF>();

            for (int i = 0; i < _samples.Count; i++)
            {
                var s = _samples[i];
                float x = plot.Left + (float)((s.Seconds / maxSec) * plot.Width);
                float ye = plot.Bottom - (float)((s.CumulativeErrors / (double)maxErr) * plot.Height);
                errPts.Add(new PointF(x, ye));
                if (!double.IsNaN(s.CpuTempC))
                    cpuPts.Add(new PointF(x, plot.Bottom - (float)(((s.CpuTempC - minT) / (maxT - minT)) * plot.Height)));
                if (!double.IsNaN(s.RamTempC))
                    ramPts.Add(new PointF(x, plot.Bottom - (float)(((s.RamTempC - minT) / (maxT - minT)) * plot.Height)));
            }

            if (errPts.Count >= 2 && _samples[_samples.Count - 1].CumulativeErrors > 0)
                using (var pen = new Pen(Theme.AccentRed, 2.0f))
                    g.DrawLines(pen, errPts.ToArray());

            if (hasTemp && cpuPts.Count >= 2)
                using (var pen = new Pen(Theme.AccentAmber, 1.8f))
                    g.DrawLines(pen, cpuPts.ToArray());

            if (hasTemp && ramPts.Count >= 2)
                using (var pen = new Pen(Theme.AccentCyan, 2.0f))
                    g.DrawLines(pen, ramPts.ToArray());

            using (var fAxis = new Font("Consolas", 7.8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString("0s", fAxis, bAxis, plot.Left, plot.Bottom + 4);
                g.DrawString(string.Format("{0:0}s", maxSec / 2.0), fAxis, bAxis, plot.Left + plot.Width / 2 - 14, plot.Bottom + 4);
                g.DrawString(string.Format("{0:0}s", maxSec), fAxis, bAxis, plot.Right - 28, plot.Bottom + 4);
            }
        }
    }

    public class QrCodePanel : Control
    {
        private bool[,] _matrix;
        private string _url = "";
        private string _code = "";

        public QrCodePanel()
        {
            DoubleBuffered = true;
            BackColor = Theme.CardBg;
            Cursor = Cursors.Hand;
            Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_url))
                {
                    try { Clipboard.SetText(_url); } catch { }
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_url) { UseShellExecute = true }); } catch { }
                }
            };
        }

        public void SetUrl(string url, string code)
        {
            _url = url ?? "";
            _code = code ?? "";
            _matrix = string.IsNullOrEmpty(_url) ? null : QrCodeGenerator.EncodeText(_url);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int side = Math.Max(48, Math.Min(Width - 8, Height - 24));
            int ox = (Width - side) / 2;
            int oy = 4;

            if (_matrix == null)
            {
                using (var well = new SolidBrush(Theme.SidebarBg))
                using (var pen = new Pen(Theme.CardBorder, 1f))
                using (var f = new Font("Consolas", 7.6f))
                using (var br = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    var box = new Rectangle(ox, oy, side, side);
                    g.FillRectangle(well, box);
                    g.DrawRectangle(pen, box);
                    g.DrawString("QR PHIẾU\n(Sau khi gửi)", f, br, box, sf);
                }
                return;
            }

            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            int n = _matrix.GetLength(0);
            int quiet = 2;
            int totalMods = n + quiet * 2;
            int cell = Math.Max(1, side / totalMods);
            int qrDraw = cell * totalMods;
            int qx = (Width - qrDraw) / 2;
            int qy = oy + Math.Max(0, (side - qrDraw) / 2);

            using (var white = new SolidBrush(Color.White))
            using (var black = new SolidBrush(Color.FromArgb(15, 17, 20)))
            {
                g.FillRectangle(white, qx, qy, qrDraw, qrDraw);
                for (int r = 0; r < n; r++)
                {
                    for (int c = 0; c < n; c++)
                    {
                        if (_matrix[r, c])
                            g.FillRectangle(black, qx + (c + quiet) * cell, qy + (r + quiet) * cell, cell, cell);
                    }
                }
            }

            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var fc = new Font("Consolas", 8.3f, FontStyle.Bold))
            using (var bc = new SolidBrush(Theme.AccentCyan))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near })
            {
                string label = string.IsNullOrEmpty(_code) ? "MÃ PHIẾU" : _code;
                g.DrawString(label, fc, bc, new RectangleF(0, qy + qrDraw + 3, Width, 18), sf);
            }
        }
    }

    public class SubTabHost : Panel
    {
        private readonly FlowLayoutPanel _bar;
        private readonly Panel _body;
        private readonly List<Button> _tabs = new List<Button>();
        private readonly List<Control> _views = new List<Control>();
        private int _active = 0;

        public event Action<int> ActiveChanged;

        public SubTabHost()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.BgDark;

            _bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 38,
                BackColor = Theme.SidebarBg,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 0, 0, 0)
            };
            _bar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.CardBorder, 1f))
                    e.Graphics.DrawLine(pen, 0, _bar.Height - 1, _bar.Width, _bar.Height - 1);
            };

            _body = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgDark,
                Padding = new Padding(0, 10, 0, 0)
            };

            Controls.Add(_body);
            Controls.Add(_bar);
        }

        public void AddTab(string title, Control content)
        {
            int idx = _tabs.Count;
            var btn = new Button
            {
                Text = title,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(110, 36),
                Padding = new Padding(14, 0, 14, 0),
                Margin = new Padding(0, 0, 1, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Bold),
                BackColor = Theme.SidebarBg,
                ForeColor = Theme.TextMuted,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Paint += (s, e) =>
            {
                if (_active == idx)
                {
                    using (var bar = new SolidBrush(Theme.AccentCyan))
                        e.Graphics.FillRectangle(bar, 0, btn.Height - 2, btn.Width, 2);
                }
            };
            btn.Click += (s, e) => SelectTab(idx);

            content.Dock = DockStyle.Fill;
            content.Visible = (idx == 0);
            _bar.Controls.Add(btn);
            _body.Controls.Add(content);
            _tabs.Add(btn);
            _views.Add(content);
            if (idx == 0) UpdateTabStyles();
        }

        public void SelectTab(int index)
        {
            if (index < 0 || index >= _views.Count) return;
            _active = index;
            for (int i = 0; i < _views.Count; i++)
                _views[i].Visible = (i == index);
            UpdateTabStyles();
            var h = ActiveChanged;
            if (h != null) h(index);
        }

        private void UpdateTabStyles()
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool on = (i == _active);
                _tabs[i].BackColor = on ? Theme.CardBg : Theme.SidebarBg;
                _tabs[i].ForeColor = on ? Theme.TextPrimary : Theme.TextMuted;
                _tabs[i].Invalidate();
            }
        }
    }

    public class SingleLineLabel : Label
    {
        public SingleLineLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = (BackColor == Color.Transparent && Parent != null) ? Parent.BackColor : BackColor;
            using (var br = new SolidBrush(bg))
                e.Graphics.FillRectangle(br, ClientRectangle);
            TextRenderer.DrawText(
                e.Graphics,
                Text ?? "",
                Font,
                ClientRectangle,
                ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
