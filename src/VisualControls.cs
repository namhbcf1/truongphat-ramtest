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
        public static readonly Color BgDark = Color.FromArgb(11, 17, 32);
        public static readonly Color SidebarBg = Color.FromArgb(15, 23, 42);
        public static readonly Color CardBg = Color.FromArgb(23, 33, 54);
        public static readonly Color CardBorder = Color.FromArgb(42, 57, 88);
        public static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);
        public static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
        public static readonly Color AccentGreen = Color.FromArgb(52, 211, 153);
        public static readonly Color AccentAmber = Color.FromArgb(251, 191, 36);
        public static readonly Color AccentRed = Color.FromArgb(248, 113, 113);
        public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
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
            ItemHeight = 26;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(30, 58, 138) : Theme.SidebarBg;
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
            CornerRadius = 12;
            BorderColor = Theme.CardBorder;
            FillColor = Theme.CardBg;
            AccentBarColor = Color.Empty;
            BackColor = Color.Transparent;
            Padding = new Padding(14);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundedRect(rect, CornerRadius))
            using (var fill = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(fill, path);
                if (AccentBarColor != Color.Empty)
                {
                    var oldClip = e.Graphics.Clip;
                    e.Graphics.SetClip(path);
                    using (var ab = new SolidBrush(AccentBarColor))
                        e.Graphics.FillRectangle(ab, 0, 0, Width, 3);
                    e.Graphics.Clip = oldClip;
                }
                e.Graphics.DrawPath(pen, path);
            }
            base.OnPaint(e);
        }
    }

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
            Size = new Size(190, 190);
            BackColor = Theme.CardBg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int size = Math.Min(Width, Height) - 24;
            int x = (Width - size) / 2;
            int y = (Height - size) / 2;
            var rect = new Rectangle(x, y, size, size);

            using (var bgPen = new Pen(Color.FromArgb(38, 52, 79), 14f))
            {
                bgPen.StartCap = LineCap.Round;
                bgPen.EndCap = LineCap.Round;
                g.DrawArc(bgPen, rect, 135, 270);
            }

            float sweep = (float)(270.0 * (_value / 100.0));
            if (sweep > 0.5f)
            {
                using (var glowPen = new Pen(Color.FromArgb(55, _ringColor), 20f))
                {
                    glowPen.StartCap = LineCap.Round;
                    glowPen.EndCap = LineCap.Round;
                    g.DrawArc(glowPen, rect, 135, sweep);
                }
                using (var fgPen = new Pen(_ringColor, 14f))
                {
                    fgPen.StartCap = LineCap.Round;
                    fgPen.EndCap = LineCap.Round;
                    g.DrawArc(fgPen, rect, 135, sweep);
                }
            }

            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var fBig = new Font("Segoe UI", 22f, FontStyle.Bold))
            using (var fSub = new Font("Segoe UI", 9.5f))
            using (var bMain = new SolidBrush(Theme.TextPrimary))
            using (var bSub = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString(_centerText, fBig, bMain, new RectangleF(0, Height * 0.30f, Width, 42), sf);
                g.DrawString(_subText, fSub, bSub, new RectangleF(8, Height * 0.56f, Width - 16, 32), sf);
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
            Title = "Tốc độ kiểm tra RAM theo thời gian";
            Unit = "MB/s";
            LineColor = Theme.AccentCyan;
            EmptyText = "Bắt đầu test để xem biểu đồ thời gian thực...";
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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var padL = 56; var padR = 16; var padT = 44; var padB = 26;
            var plot = new Rectangle(padL, padT, Math.Max(10, Width - padL - padR), Math.Max(10, Height - padT - padB));

            using (var fTitle = new Font("Segoe UI", 10f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString(Title, fTitle, bTitle, 12, 8);
            }

            double maxVal = Unit == "lỗi/s" ? 10 : 1000;
            foreach (var p in _points) if (p > maxVal) maxVal = p;
            maxVal = Unit == "lỗi/s" ? Math.Ceiling(maxVal / 5.0) * 5.0 : Math.Ceiling(maxVal / 500.0) * 500.0;

            using (var gridPen = new Pen(Color.FromArgb(40, 56, 86), 1f))
            using (var fAxis = new Font("Segoe UI", 8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    double lblVal = maxVal * (4 - i) / 4.0;
                    g.DrawString(string.Format("{0:0}", lblVal), fAxis, bAxis, 6, y - 7);
                }
                g.DrawRectangle(gridPen, plot);
            }

            if (_points.Count < 2)
            {
                using (var fEmpty = new Font("Segoe UI", 9.5f, FontStyle.Italic))
                using (var bEmpty = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString(EmptyText, fEmpty, bEmpty, plot, sf);
                }
                return;
            }

            PointF[] pts = new PointF[_points.Count];
            for (int i = 0; i < _points.Count; i++)
            {
                float x = plot.Left + (float)i / (MaxPoints - 1) * plot.Width;
                float y = plot.Bottom - (float)(_points[i] / maxVal) * plot.Height;
                pts[i] = new PointF(x, Math.Max(plot.Top, Math.Min(plot.Bottom, y)));
            }

            using (var areaPath = new GraphicsPath())
            {
                areaPath.AddLine(pts[0].X, plot.Bottom, pts[0].X, pts[0].Y);
                areaPath.AddLines(pts);
                areaPath.AddLine(pts[pts.Length - 1].X, pts[pts.Length - 1].Y, pts[pts.Length - 1].X, plot.Bottom);
                areaPath.CloseFigure();
                using (var grad = new LinearGradientBrush(plot, Color.FromArgb(95, LineColor), Color.FromArgb(5, LineColor), 90f))
                {
                    g.FillPath(grad, areaPath);
                }
            }

            using (var linePen = new Pen(LineColor, 2.2f))
            {
                g.DrawLines(linePen, pts);
            }

            var last = _points[_points.Count - 1];
            using (var fVal = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var bVal = new SolidBrush(LineColor))
            {
                string txt = string.Format("Hiện tại: {0:0.0} {1}", last, Unit);
                var sz = g.MeasureString(txt, fVal);
                g.DrawString(txt, fVal, bVal, Width - sz.Width - 14, 8);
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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (LayoutMode == RamLayoutMode.X8DualRank)
            {
                int halfH = (Height - 16) / 2;
                DrawSinglePcb(g, new Rectangle(14, 6, Width - 28, halfH - 4), "Mặt trước (Rank 0 — Chip C1 → C8)", 8, false, false);
                DrawSinglePcb(g, new Rectangle(14, halfH + 8, Width - 28, halfH - 4), "Mặt sau (Rank 1 — Cặp DQ đối diện C1B → C8B)", 8, true, false);
            }
            else if (LayoutMode == RamLayoutMode.X16FourChip)
            {
                DrawSinglePcb(g, new Rectangle(14, 16, Width - 28, Height - 32), "RAM x16 / LPDDR Onboard (4 chip 16-bit: C1 → C4)", 4, false, false);
            }
            else if (LayoutMode == RamLayoutMode.Ddr5DualSub)
            {
                DrawSinglePcb(g, new Rectangle(14, 16, Width - 28, Height - 32), "DDR5 Dual Sub-Channel (Kênh A: A1–A4 | Kênh B: B1–B4)", 8, false, true);
            }
            else
            {
                DrawSinglePcb(g, new Rectangle(14, 16, Width - 28, Height - 32), "RAM x8 Single Rank (1 mặt — 8 chip C1 → C8)", 8, false, false);
            }
        }

        private void DrawSinglePcb(Graphics g, Rectangle bounds, string title, int chipCount, bool isBackSide, bool isDdr5)
        {
            using (var fTitle = new Font("Segoe UI", 9f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString(title, fTitle, bTitle, bounds.X + 4, bounds.Y);
            }

            var pcbRect = new Rectangle(bounds.X, bounds.Y + 20, bounds.Width, Math.Max(70, bounds.Height - 22));
            using (var pcbPath = Theme.RoundedRect(pcbRect, 8))
            using (var pcbBrush = new LinearGradientBrush(pcbRect, Color.FromArgb(14, 48, 38), Color.FromArgb(10, 32, 26), 90f))
            using (var pcbPen = new Pen(Color.FromArgb(34, 120, 88), 1.6f))
            {
                g.FillPath(pcbBrush, pcbPath);
                g.DrawPath(pcbPen, pcbPath);
            }

            // Gold pins
            int pinCount = Math.Max(32, pcbRect.Width / 9);
            int notchIndex = (int)(pinCount * 0.56);
            using (var goldBrush = new SolidBrush(Color.FromArgb(234, 179, 8)))
            {
                for (int i = 0; i < pinCount; i++)
                {
                    if (Math.Abs(i - notchIndex) <= 1) continue;
                    int px = pcbRect.X + 10 + i * ((pcbRect.Width - 20) / pinCount);
                    g.FillRectangle(goldBrush, px, pcbRect.Bottom - 8, 4, 7);
                }
            }

            int marginX = 20;
            int gap = isDdr5 ? 10 : 12;
            int extraCenterGap = isDdr5 ? 24 : 0;
            int chipW = (pcbRect.Width - marginX * 2 - gap * (chipCount - 1) - extraCenterGap) / chipCount;
            int chipH = pcbRect.Height - 20;
            int chipY = pcbRect.Y + 6;

            using (var fChip = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var fBits = new Font("Segoe UI", 7.5f))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int i = 0; i < chipCount; i++)
                {
                    int cx = pcbRect.X + marginX + i * (chipW + gap) + (isDdr5 && i >= 4 ? extraCenterGap : 0);
                    var chipRect = new Rectangle(cx, chipY, chipW, chipH);

                    long errs = chipCount == 4 ? (LaneErrors[i * 2] + LaneErrors[i * 2 + 1]) : LaneErrors[i];
                    bool suspect = errs > 0 && (isBackSide || MultiStickAmbiguous);

                    Color chipFill = errs > 0 ? (suspect ? Color.FromArgb(120, 53, 15) : Color.FromArgb(127, 29, 29)) : (IsTesting ? Color.FromArgb(30, 58, 138) : Color.FromArgb(22, 28, 38));
                    Color chipBorder = errs > 0 ? (suspect ? Theme.AccentAmber : Theme.AccentRed) : (IsTesting ? Theme.AccentCyan : Theme.AccentGreen);

                    using (var cPath = Theme.RoundedRect(chipRect, 5))
                    using (var cBrush = new SolidBrush(chipFill))
                    using (var cPen = new Pen(chipBorder, errs > 0 ? 2.2f : 1.4f))
                    {
                        g.FillPath(cBrush, cPath);
                        g.DrawPath(cPen, cPath);
                    }

                    string name = isDdr5 ? (i < 4 ? "A" + (i + 1) : "B" + (i - 3)) : (isBackSide ? "C" + (i + 1) + "B" : "C" + (i + 1));
                    string bitRange = chipCount == 4 ? string.Format("bit {0}-{1}", i * 16, i * 16 + 15) : string.Format("bit {0}-{1}", i * 8, i * 8 + 7);
                    string status = errs > 0 ? (suspect ? string.Format("Nghi: {0}", errs) : string.Format("LỖI: {0}", errs)) : (IsTesting ? "Test..." : "OK");

                    using (var bTxt = new SolidBrush(Theme.TextPrimary))
                    using (var bSub = new SolidBrush(errs > 0 ? Color.FromArgb(254, 240, 138) : Theme.TextMuted))
                    {
                        float h3 = chipH / 3f;
                        g.DrawString(name, fChip, bTxt, new RectangleF(cx, chipY + 1, chipW, h3), sf);
                        g.DrawString(bitRange, fBits, bSub, new RectangleF(cx, chipY + h3, chipW, h3), sf);
                        Brush stBrush = errs > 0 ? (suspect ? Brushes.Gold : Brushes.LightCoral) : (IsTesting ? Brushes.SkyBlue : Brushes.MediumAquamarine);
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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString("Ma trận 64-bit dữ liệu (Xanh = Tốt | Đỏ = Bit bị lỗi)", fTitle, bTitle, 14, 8);
            }

            int startX = 14, startY = 34;
            int cols = 16, rows = 4;
            int gap = 5;
            int cellW = Math.Max(20, (Width - 28 - gap * (cols - 1)) / cols);
            int cellH = Math.Max(18, (Height - 44 - gap * (rows - 1)) / rows);

            using (var fBit = new Font("Consolas", 8f, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int bit = 0; bit < 64; bit++)
                {
                    int r = bit / cols;
                    int c = bit % cols;
                    var rect = new Rectangle(startX + c * (cellW + gap), startY + r * (cellH + gap), cellW, cellH);
                    bool bad = ((FaultMask >> bit) & 1UL) != 0;

                    using (var path = Theme.RoundedRect(rect, 4))
                    using (var fill = new SolidBrush(bad ? Color.FromArgb(185, 28, 28) : Color.FromArgb(20, 83, 45)))
                    using (var pen = new Pen(bad ? Theme.AccentRed : Color.FromArgb(34, 197, 94), 1f))
                    {
                        g.FillPath(fill, path);
                        g.DrawPath(pen, path);
                    }
                    g.DrawString(bit.ToString("00"), fBit, Brushes.White, rect, sf);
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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 10f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString("Biểu đồ bậc thang độ trễ Pointer-Chasing (L1 → L2 → L3 → Main DRAM, đơn vị: ns)", fTitle, bTitle, 14, 8);
            }

            var plot = new Rectangle(52, 38, Math.Max(40, Width - 70), Math.Max(40, Height - 68));
            if (_points == null || _points.Count == 0)
            {
                using (var f = new Font("Segoe UI", 9.5f, FontStyle.Italic))
                using (var b = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Bấm 'Đo độ trễ L1 → RAM (ns)' để đo chính xác độ trễ thật của từng tầng bộ nhớ...", f, b, plot, sf);
                }
                return;
            }

            double maxNs = 10;
            foreach (var p in _points) if (p.LatencyNs > maxNs) maxNs = p.LatencyNs;
            maxNs = Math.Ceiling(maxNs / 10.0) * 10.0;

            using (var gridPen = new Pen(Color.FromArgb(40, 56, 86), 1f))
            using (var fAxis = new Font("Segoe UI", 8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    g.DrawString(string.Format("{0:0}ns", maxNs * (4 - i) / 4.0), fAxis, bAxis, 4, y - 7);
                }
            }

            int count = _points.Count;
            int gap = 14;
            int barW = Math.Max(26, (plot.Width - gap * (count + 1)) / count);

            using (var fLbl = new Font("Segoe UI", 8f, FontStyle.Bold))
            using (var fVal = new Font("Consolas", 8.5f, FontStyle.Bold))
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
                                     (pt.TierHint == "L2 Cache" ? Theme.AccentBlue :
                                     (pt.TierHint == "L3 Cache" ? Theme.AccentAmber : Theme.AccentGreen));

                    using (var path = Theme.RoundedRect(rect, 4))
                    using (var fill = new LinearGradientBrush(rect, barColor, Color.FromArgb(140, barColor), 90f))
                    {
                        g.FillPath(fill, path);
                    }

                    using (var bVal = new SolidBrush(Theme.TextPrimary))
                    using (var bSub = new SolidBrush(Theme.TextMuted))
                    {
                        g.DrawString(string.Format("{0:0.0}ns", pt.LatencyNs), fVal, bVal, new RectangleF(bx - 8, by - 16, barW + 16, 15), sf);
                        g.DrawString(pt.Label, fLbl, bSub, new RectangleF(bx - 8, plot.Bottom + 4, barW + 16, 15), sf);
                        g.DrawString(pt.TierHint.Replace(" Cache", "").Replace("Main ", ""), fLbl, new SolidBrush(barColor), new RectangleF(bx - 8, plot.Bottom + 18, barW + 16, 14), sf);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Dual-axis chart plotting CPU/RAM temperature (°C) alongside cumulative errors over time,
    /// making it immediately obvious whether errors spike with heat or happen from cold boot.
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
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var fTitle = new Font("Segoe UI", 9.8f, FontStyle.Bold))
            using (var bTitle = new SolidBrush(Theme.TextPrimary))
            using (var fLeg = new Font("Segoe UI", 8.2f, FontStyle.Bold))
            {
                g.DrawString("Biểu đồ Nhiệt độ (°C) & Lỗi tích lũy theo thời gian", fTitle, bTitle, 12, 6);
                g.DrawString("● CPU °C", fLeg, new SolidBrush(Theme.AccentAmber), Width - 250, 8);
                g.DrawString("● RAM °C", fLeg, new SolidBrush(Theme.AccentCyan), Width - 180, 8);
                g.DrawString("● Lỗi tích lũy", fLeg, new SolidBrush(Theme.AccentRed), Width - 108, 8);
            }

            var plot = new Rectangle(46, 34, Math.Max(40, Width - 96), Math.Max(40, Height - 58));
            if (_samples == null || _samples.Count < 2)
            {
                using (var f = new Font("Segoe UI", 9.2f, FontStyle.Italic))
                using (var b = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Đang chờ dữ liệu nhiệt độ (tự động ghi khi chạy test hoặc bấm 'Mẫu lỗi do nhiệt')...", f, b, plot, sf);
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

            using (var gridPen = new Pen(Color.FromArgb(40, 56, 86), 1f))
            using (var fAxis = new Font("Segoe UI", 8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            using (var bRed = new SolidBrush(Theme.AccentRed))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Top + (plot.Height * i) / 4;
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    double tv = maxT - ((maxT - minT) * i) / 4.0;
                    g.DrawString(string.Format("{0:0}°C", tv), fAxis, bAxis, 4, y - 7);
                    long ev = (long)Math.Round(maxErr * (4 - i) / 4.0);
                    g.DrawString(ev.ToString(), fAxis, bRed, plot.Right + 6, y - 7);
                }
            }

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

            // Shaded red area for cumulative errors
            if (errPts.Count >= 2 && _samples[_samples.Count - 1].CumulativeErrors > 0)
            {
                var poly = new List<PointF>(errPts);
                poly.Add(new PointF(plot.Right, plot.Bottom));
                poly.Add(new PointF(plot.Left, plot.Bottom));
                using (var br = new SolidBrush(Color.FromArgb(45, Theme.AccentRed)))
                    g.FillPolygon(br, poly.ToArray());
                using (var pen = new Pen(Theme.AccentRed, 2.2f))
                    g.DrawLines(pen, errPts.ToArray());
            }

            if (hasTemp && cpuPts.Count >= 2)
                using (var pen = new Pen(Theme.AccentAmber, 2.2f))
                    g.DrawLines(pen, cpuPts.ToArray());

            if (hasTemp && ramPts.Count >= 2)
                using (var pen = new Pen(Theme.AccentCyan, 2.4f))
                    g.DrawLines(pen, ramPts.ToArray());

            using (var fAxis = new Font("Segoe UI", 8f))
            using (var bAxis = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString("0s", fAxis, bAxis, plot.Left, plot.Bottom + 4);
                g.DrawString(string.Format("{0:0}s", maxSec / 2.0), fAxis, bAxis, plot.Left + plot.Width / 2 - 14, plot.Bottom + 4);
                g.DrawString(string.Format("{0:0}s", maxSec), fAxis, bAxis, plot.Right - 28, plot.Bottom + 4);
            }
        }
    }

    /// <summary>
    /// Crisp GDI+ QR Code viewer for shared report URLs (/r/TP-XXXXXX).
    /// </summary>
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
                using (var pen = new Pen(Theme.CardBorder, 1.4f) { DashStyle = DashStyle.Dash })
                using (var f = new Font("Segoe UI", 8f))
                using (var br = new SolidBrush(Theme.TextMuted))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    var box = new Rectangle(ox, oy, side, side);
                    g.DrawRectangle(pen, box);
                    g.DrawString("QR Phiếu Web\n(Hiện sau khi\nGửi link)", f, br, box, sf);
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
            using (var black = new SolidBrush(Color.FromArgb(15, 23, 42)))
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

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var fc = new Font("Consolas", 8.5f, FontStyle.Bold))
            using (var bc = new SolidBrush(Theme.AccentCyan))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near })
            {
                string label = string.IsNullOrEmpty(_code) ? "Quét QR xem Web" : _code;
                g.DrawString(label, fc, bc, new RectangleF(0, qy + qrDraw + 3, Width, 18), sf);
            }
        }
    }

    /// <summary>
    /// Horizontal sub-tab switcher bar inside each of the 5 technician workspaces.
    /// </summary>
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
                Height = 42,
                BackColor = Theme.SidebarBg,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(6, 5, 6, 5)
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
                MinimumSize = new Size(110, 30),
                Padding = new Padding(12, 0, 12, 0),
                Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Bold),
                BackColor = Theme.SidebarBg,
                ForeColor = Theme.TextMuted,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Theme.CardBorder;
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
                _tabs[i].BackColor = on ? Color.FromArgb(26, 46, 86) : Color.FromArgb(18, 27, 46);
                _tabs[i].ForeColor = on ? Theme.AccentCyan : Theme.TextMuted;
                _tabs[i].FlatAppearance.BorderColor = on ? Theme.AccentBlue : Theme.CardBorder;
            }
        }
    }
}
