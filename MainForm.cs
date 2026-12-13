using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace RamTestPro
{
    public class MainForm : Form
    {
        private readonly RamTestEngine _engine = new RamTestEngine();
        private CancellationTokenSource _cts;
        private CancellationTokenSource _probeCts;
        private DateTime _testStartTime;
        private TimeSpan _lastElapsed = TimeSpan.Zero;
        private ulong _lastTestedMB = 0;
        private SystemMachineInfo _machine;
        private List<RamStickInfo> _sticks = new List<RamStickInfo>();
        private WheaErrorSummary _lastWhea;

        private readonly List<Button> _navButtons = new List<Button>();
        private readonly List<Panel> _pages = new List<Panel>();
        private Panel _contentHost;

        private Label _lblMemSummary;
        private Label _lblStatusBadges;

        // Page 0: Dashboard
        private RadialGauge _gauge;
        private NumericUpDown _numMB;
        private NumericUpDown _numThreads;
        private NumericUpDown _numPasses;
        private ComboBox _cmbMode;
        private Button _btnStart;
        private Button _btnStop;
        private Button _btnExport;
        private Label _lblStatSpeed;
        private Label _lblStatTime;
        private Label _lblStatErrors;
        private Label _lblStatHealth;
        private Label _lblPhase;
        private LiveBandwidthChart _miniChart;

        // Page 1: PCB & Chip
        private RamStickPcbPanel _pcbPanel;
        private BitMatrixPanel _bitMatrix;
        private ComboBox _cmbLayout;
        private TextBox _txtDiagSummary;

        // Page 2: Thermal Probe
        private Button _btnProbeStart;
        private Button _btnProbeStop;
        private CheckBox _chkGeiger;
        private Label _lblProbeRate;
        private Label _lblProbeTotal;
        private LiveBandwidthChart _probeChart;

        // Page 3: Latency & Benchmark
        private Button _btnRunBench;
        private Button _btnRunLatency;
        private Label _lblBenchWrite;
        private Label _lblBenchRead;
        private Label _lblBenchCopy;
        private Label _lblBenchTheory;
        private LatencyLadderChart _latencyChart;

        // Page 4: Onboard Rescue
        private TextBox _txtBadMemScript;
        private TextBox _txtBadMemCurrent;
        private Label _lblBadMemCount;

        // Page 5: Hardware & WHEA
        private DataGridView _gridSticks;
        private TextBox _txtWhea;
        private Button _btnCheckWhea;

        // Page 6: Logs & Errors
        private TextBox _txtLog;
        private DataGridView _gridErrors;

        public MainForm()
        {
            Text = "RamTest Pro v" + Updater.CurrentVersion;
            Size = new Size(1180, 740);
            MinimumSize = new Size(1040, 660);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgDark;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);
            DoubleBuffered = true;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            AutoEnsureAwePrivilege();
            BuildLayout();
            LoadHardwareInfo();
            BindEngineEvents();
            ShowPage(0);
            CheckUpdatesInBackground(false);
        }

        private void AutoEnsureAwePrivilege()
        {
            if (!AweMemoryManager.TryEnableLockMemoryPrivilege() && HardwareInfo.IsAdministrator())
            {
                string dummyMsg;
                AweMemoryManager.GrantLockMemoryRightToCurrentUser(out dummyMsg);
                AweMemoryManager.TryEnableLockMemoryPrivilege();
            }
        }

        private void SafeUi(Action action)
        {
            if (IsDisposed) return;
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }

        private void BuildLayout()
        {
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 216, BackColor = Theme.SidebarBg, Padding = new Padding(10, 16, 10, 16) };
            var lblBrand = new Label { Text = "RAMTEST PRO", Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Theme.AccentCyan, Location = new Point(14, 14), AutoSize = true };
            var lblVer = new Label { Text = "v" + Updater.CurrentVersion + " • TRUONGPHAT", Font = new Font("Segoe UI", 8.5f), ForeColor = Theme.TextMuted, Location = new Point(16, 40), AutoSize = true };
            sidebar.Controls.Add(lblBrand);
            sidebar.Controls.Add(lblVer);

            string[] navNames = {
                "  ⚡  Tổng quan",
                "  🧩  Sơ đồ RAM",
                "  🔥  Dò mặt lỗi",
                "  📊  Hiệu năng",
                "  🛡️  Cứu Onboard",
                "  🖥️  Phần cứng",
                "  📋  Nhật ký"
            };

            for (int i = 0; i < navNames.Length; i++)
            {
                int idx = i;
                var btn = new Button
                {
                    Text = navNames[i],
                    Location = new Point(10, 78 + i * 44),
                    Size = new Size(196, 38),
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                    ForeColor = Theme.TextMuted,
                    BackColor = Theme.SidebarBg,
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += (s, e) => ShowPage(idx);
                sidebar.Controls.Add(btn);
                _navButtons.Add(btn);
            }

            var btnUpdate = new Button
            {
                Text = "↻ Kiểm tra cập nhật",
                Dock = DockStyle.Bottom,
                Height = 34,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Theme.TextMuted,
                BackColor = Color.FromArgb(20, 30, 52),
                Cursor = Cursors.Hand
            };
            btnUpdate.FlatAppearance.BorderColor = Theme.CardBorder;
            btnUpdate.Click += (s, e) => CheckUpdatesInBackground(true);
            sidebar.Controls.Add(btnUpdate);

            var header = new Panel { Dock = DockStyle.Top, Height = 50, BackColor = Theme.SidebarBg, Padding = new Padding(16, 10, 16, 10) };
            _lblMemSummary = new Label { Text = "", ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 9.8f, FontStyle.Bold), AutoSize = true, Location = new Point(16, 15) };
            _lblStatusBadges = new Label { AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(560, 15), Font = new Font("Segoe UI", 8.8f, FontStyle.Bold), ForeColor = Theme.AccentCyan };
            header.Controls.AddRange(new Control[] { _lblMemSummary, _lblStatusBadges });

            _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, Padding = new Padding(14) };

            _pages.Add(BuildDashboardPage());
            _pages.Add(BuildPcbPage());
            _pages.Add(BuildThermalProbePage());
            _pages.Add(BuildLatencyBenchmarkPage());
            _pages.Add(BuildOnboardRescuePage());
            _pages.Add(BuildHardwarePage());
            _pages.Add(BuildLogsPage());

            foreach (var p in _pages)
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                _contentHost.Controls.Add(p);
            }

            Controls.Add(_contentHost);
            Controls.Add(header);
            Controls.Add(sidebar);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Visible = (i == index);
                _navButtons[i].BackColor = (i == index) ? Color.FromArgb(30, 58, 138) : Theme.SidebarBg;
                _navButtons[i].ForeColor = (i == index) ? Theme.TextPrimary : Theme.TextMuted;
            }
            if (index == 4) RefreshBadMemoryView();
        }

        private Panel BuildDashboardPage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var statRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 84, ColumnCount = 4, RowCount = 1 };
            for (int i = 0; i < 4; i++) statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            statRow.Controls.Add(CreateStatCard("TỐC ĐỘ", "0 MB/s", Theme.AccentCyan, out _lblStatSpeed), 0, 0);
            statRow.Controls.Add(CreateStatCard("THỜI GIAN", "00:00:00", Theme.AccentBlue, out _lblStatTime), 1, 0);
            statRow.Controls.Add(CreateStatCard("SỐ LỖI", "0", Theme.AccentGreen, out _lblStatErrors), 2, 0);
            statRow.Controls.Add(CreateStatCard("SỨC KHỎE", "100 / 100", Theme.AccentGreen, out _lblStatHealth), 3, 0);

            var midPanel = new Panel { Dock = DockStyle.Top, Height = 240, Padding = new Padding(0, 10, 0, 10) };

            var gaugeCard = new RoundedCard { Location = new Point(4, 10), Size = new Size(240, 220) };
            _gauge = new RadialGauge { Location = new Point(25, 8), Size = new Size(190, 175) };
            _lblPhase = new Label { Text = "Sẵn sàng", ForeColor = Theme.TextMuted, Location = new Point(8, 184), Size = new Size(224, 26), TextAlign = ContentAlignment.MiddleCenter };
            gaugeCard.Controls.Add(_gauge);
            gaugeCard.Controls.Add(_lblPhase);

            var cfgCard = new RoundedCard { Location = new Point(258, 10), Size = new Size(660, 220), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            var lblMB = new Label { Text = "Dung lượng (MB):", Location = new Point(16, 22), AutoSize = true, ForeColor = Theme.TextMuted };
            _numMB = new NumericUpDown { Location = new Point(135, 19), Width = 96, Minimum = 64, Maximum = 524288, Value = 1024, Increment = 256, BackColor = Theme.SidebarBg, ForeColor = Color.White };

            int[] pcts = { 50, 75, 85, 95 };
            for (int i = 0; i < pcts.Length; i++)
            {
                int pct = pcts[i];
                var b = new Button { Text = pct + "%", Location = new Point(242 + i * 50, 18), Size = new Size(44, 26), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(30, 41, 59), ForeColor = Theme.AccentCyan, Font = new Font("Segoe UI", 8f, FontStyle.Bold) };
                b.FlatAppearance.BorderColor = Theme.CardBorder;
                b.Click += (s, e) => SetRamPercent(pct);
                cfgCard.Controls.Add(b);
            }

            var lblThreads = new Label { Text = "Luồng CPU:", Location = new Point(16, 62), AutoSize = true, ForeColor = Theme.TextMuted };
            _numThreads = new NumericUpDown { Location = new Point(135, 59), Width = 72, Minimum = 1, Maximum = 128, Value = Math.Max(1, Environment.ProcessorCount), BackColor = Theme.SidebarBg, ForeColor = Color.White };

            var lblPasses = new Label { Text = "Số vòng:", Location = new Point(242, 62), AutoSize = true, ForeColor = Theme.TextMuted };
            _numPasses = new NumericUpDown { Location = new Point(312, 59), Width = 68, Minimum = 1, Maximum = 100, Value = 1, BackColor = Theme.SidebarBg, ForeColor = Color.White };

            var lblMode = new Label { Text = "Chế độ:", Location = new Point(16, 102), AutoSize = true, ForeColor = Theme.TextMuted };
            _cmbMode = new ComboBox { Location = new Point(135, 99), Width = 335, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Color.White };
            _cmbMode.Items.AddRange(new object[] {
                "Nhanh (4 bài)",
                "Chuẩn (7 bài)",
                "Toàn diện — Đủ 12 bài + Bench + Độ trễ",
                "Cực hạn — Liên tục ∞"
            });
            _cmbMode.SelectedIndex = 2; // Default highest comprehensive mode!

            _btnStart = CreateActionButton("▶ Bắt đầu", new Point(16, 152), new Size(155, 42), Theme.AccentBlue);
            _btnStart.Click += OnStartClick;

            _btnStop = CreateActionButton("■ Dừng", new Point(182, 152), new Size(98, 42), Theme.AccentRed);
            _btnStop.Enabled = false;
            _btnStop.Click += (s, e) => { if (_cts != null) _cts.Cancel(); };

            _btnExport = CreateActionButton("📄 Xuất HTML / PDF", new Point(292, 152), new Size(178, 42), Color.FromArgb(51, 65, 85));
            _btnExport.Click += OnExportClick;

            cfgCard.Controls.AddRange(new Control[] { lblMB, _numMB, lblThreads, _numThreads, lblPasses, _numPasses, lblMode, _cmbMode, _btnStart, _btnStop, _btnExport });
            midPanel.Controls.Add(gaugeCard);
            midPanel.Controls.Add(cfgCard);

            var chartCard = new RoundedCard { Dock = DockStyle.Fill };
            _miniChart = new LiveBandwidthChart { Dock = DockStyle.Fill, Title = "Tốc độ kiểm tra (MB/s)", EmptyText = "Bấm Bắt đầu để chạy..." };
            chartCard.Controls.Add(_miniChart);

            page.Controls.Add(chartCard);
            page.Controls.Add(midPanel);
            page.Controls.Add(statRow);
            return page;
        }

        private Panel BuildPcbPage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var bar = new RoundedCard { Dock = DockStyle.Top, Height = 54 };
            var lblLayout = new Label { Text = "Kiến trúc:", Location = new Point(14, 17), AutoSize = true, ForeColor = Theme.TextMuted };
            _cmbLayout = new ComboBox { Location = new Point(90, 13), Width = 225, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Color.White };
            _cmbLayout.Items.AddRange(new object[] { "x8 — 2 mặt (Rank 0 + 1)", "x8 — 1 mặt (C1–C8)", "x16 / LPDDR (C1–C4)", "DDR5 (Kênh A | B)" });
            _cmbLayout.SelectedIndex = 0;
            _cmbLayout.SelectedIndexChanged += (s, e) =>
            {
                _pcbPanel.LayoutMode = _cmbLayout.SelectedIndex == 0 ? RamLayoutMode.X8DualRank :
                                       (_cmbLayout.SelectedIndex == 1 ? RamLayoutMode.X8SingleRank :
                                       (_cmbLayout.SelectedIndex == 2 ? RamLayoutMode.X16FourChip : RamLayoutMode.Ddr5DualSub));
                _pcbPanel.Invalidate();
            };

            var bDemo1 = CreateActionButton("Demo C1", new Point(335, 11), new Size(95, 30), Color.FromArgb(124, 45, 18));
            bDemo1.Click += (s, e) => { _engine.InjectDemoScenario(0); UpdateVisualDiagnostics(false); };
            var bDemo2 = CreateActionButton("Demo Bit", new Point(438, 11), new Size(95, 30), Color.FromArgb(124, 45, 18));
            bDemo2.Click += (s, e) => { _engine.InjectDemoScenario(1); UpdateVisualDiagnostics(false); };
            var bDemo3 = CreateActionButton("Demo XMP", new Point(541, 11), new Size(95, 30), Color.FromArgb(124, 45, 18));
            bDemo3.Click += (s, e) => { _engine.InjectDemoScenario(2); UpdateVisualDiagnostics(false); };
            bar.Controls.AddRange(new Control[] { lblLayout, _cmbLayout, bDemo1, bDemo2, bDemo3 });

            var sp1 = new Panel { Dock = DockStyle.Top, Height = 10 };
            var pcbCard = new RoundedCard { Dock = DockStyle.Top, Height = 260 };
            _pcbPanel = new RamStickPcbPanel { Dock = DockStyle.Fill };
            pcbCard.Controls.Add(_pcbPanel);

            var sp2 = new Panel { Dock = DockStyle.Top, Height = 10 };
            var bitCard = new RoundedCard { Dock = DockStyle.Top, Height = 155 };
            _bitMatrix = new BitMatrixPanel { Dock = DockStyle.Fill };
            bitCard.Controls.Add(_bitMatrix);

            var sp3 = new Panel { Dock = DockStyle.Top, Height = 10 };
            var diagCard = new RoundedCard { Dock = DockStyle.Fill };
            _txtDiagSummary = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.CardBg,
                ForeColor = Theme.TextPrimary,
                Font = new Font("Segoe UI", 9.5f),
                BorderStyle = BorderStyle.None,
                Text = "Chưa có dữ liệu chẩn đoán."
            };
            diagCard.Controls.Add(_txtDiagSummary);

            page.Controls.Add(diagCard);
            page.Controls.Add(sp3);
            page.Controls.Add(bitCard);
            page.Controls.Add(sp2);
            page.Controls.Add(pcbCard);
            page.Controls.Add(sp1);
            page.Controls.Add(bar);
            return page;
        }

        private Panel BuildThermalProbePage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var topCard = new RoundedCard { Dock = DockStyle.Top, Height = 128 };
            _btnProbeStart = CreateActionButton("🔥 Bắt đầu dò", new Point(16, 18), new Size(155, 38), Color.FromArgb(217, 119, 6));
            _btnProbeStart.Click += OnProbeStartClick;

            _btnProbeStop = CreateActionButton("■ Dừng", new Point(182, 18), new Size(92, 38), Theme.AccentRed);
            _btnProbeStop.Enabled = false;
            _btnProbeStop.Click += (s, e) => { if (_probeCts != null) _probeCts.Cancel(); };

            _chkGeiger = new CheckBox { Text = "Âm thanh Geiger", Location = new Point(292, 27), AutoSize = true, ForeColor = Theme.TextPrimary, Checked = true };

            _lblProbeRate = new Label { Text = "0.0 lỗi/giây", Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Theme.AccentGreen, Location = new Point(16, 74), AutoSize = true };
            _lblProbeTotal = new Label { Text = "Tổng: 0", Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = Theme.TextMuted, Location = new Point(292, 78), AutoSize = true };

            topCard.Controls.AddRange(new Control[] { _btnProbeStart, _btnProbeStop, _chkGeiger, _lblProbeRate, _lblProbeTotal });

            var sp = new Panel { Dock = DockStyle.Top, Height = 12 };
            var chartCard = new RoundedCard { Dock = DockStyle.Fill };
            _probeChart = new LiveBandwidthChart { Dock = DockStyle.Fill, Title = "Lỗi / giây (CLFLUSH Thermal Probe)", Unit = "lỗi/s", LineColor = Theme.AccentRed, EmptyText = "Bấm Bắt đầu dò..." };
            chartCard.Controls.Add(_probeChart);

            page.Controls.Add(chartCard);
            page.Controls.Add(sp);
            page.Controls.Add(topCard);
            return page;
        }

        private Panel BuildLatencyBenchmarkPage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var benchCard = new RoundedCard { Dock = DockStyle.Top, Height = 132 };
            _btnRunLatency = CreateActionButton("⚡ Đo độ trễ (ns)", new Point(16, 18), new Size(165, 38), Theme.AccentBlue);
            _btnRunLatency.Click += OnLatencyClick;

            _btnRunBench = CreateActionButton("🚀 Đo băng thông", new Point(192, 18), new Size(165, 38), Theme.AccentCyan);
            _btnRunBench.ForeColor = Color.FromArgb(15, 23, 42);
            _btnRunBench.Click += OnBenchmarkClick;

            _lblBenchWrite = new Label { Text = "Write: --", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), ForeColor = Theme.AccentCyan, Location = new Point(380, 23), AutoSize = true };
            _lblBenchRead = new Label { Text = "Read: --", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), ForeColor = Theme.AccentGreen, Location = new Point(540, 23), AutoSize = true };
            _lblBenchCopy = new Label { Text = "Copy: --", Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), ForeColor = Theme.AccentAmber, Location = new Point(695, 23), AutoSize = true };
            _lblBenchTheory = new Label { Text = "Lý thuyết SMBIOS: --", Font = new Font("Segoe UI", 9.5f), ForeColor = Theme.TextMuted, Location = new Point(16, 76), AutoSize = true };

            benchCard.Controls.AddRange(new Control[] { _btnRunLatency, _btnRunBench, _lblBenchWrite, _lblBenchRead, _lblBenchCopy, _lblBenchTheory });

            var spacer = new Panel { Dock = DockStyle.Top, Height = 12 };
            var latCard = new RoundedCard { Dock = DockStyle.Fill };
            _latencyChart = new LatencyLadderChart { Dock = DockStyle.Fill };
            latCard.Controls.Add(_latencyChart);

            page.Controls.Add(latCard);
            page.Controls.Add(spacer);
            page.Controls.Add(benchCard);
            return page;
        }

        private Panel BuildOnboardRescuePage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var topCard = new RoundedCard { Dock = DockStyle.Top, Height = 92 };
            _lblBadMemCount = new Label { Text = "Trang PFN lỗi: 0", Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = Theme.AccentAmber, Location = new Point(16, 14), AutoSize = true };

            var btnSaveBat = CreateActionButton("💾 Xuất CachLy_RAM_Hong.bat", new Point(16, 46), new Size(225, 34), Theme.AccentBlue);
            btnSaveBat.Click += OnSaveBadMemBat;

            var btnRefreshCur = CreateActionButton("🔍 Quét {badmemory}", new Point(252, 46), new Size(175, 34), Color.FromArgb(51, 65, 85));
            btnRefreshCur.Click += (s, e) => { _txtBadMemCurrent.Text = AweMemoryManager.QueryCurrentBadMemoryList(); };

            topCard.Controls.AddRange(new Control[] { _lblBadMemCount, btnSaveBat, btnRefreshCur });

            var sp1 = new Panel { Dock = DockStyle.Top, Height = 12 };
            var scriptCard = new RoundedCard { Dock = DockStyle.Top, Height = 240 };
            var lblS = new Label { Text = "Script bcdedit {badmemory}", Font = new Font("Segoe UI", 9.8f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _txtBadMemScript = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.AccentGreen, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
            scriptCard.Controls.Add(_txtBadMemScript);
            scriptCard.Controls.Add(lblS);

            var sp2 = new Panel { Dock = DockStyle.Top, Height = 12 };
            var curCard = new RoundedCard { Dock = DockStyle.Fill };
            var lblC = new Label { Text = "Trạng thái {badmemory} hiện tại", Font = new Font("Segoe UI", 9.8f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _txtBadMemCurrent = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
            curCard.Controls.Add(_txtBadMemCurrent);
            curCard.Controls.Add(lblC);

            page.Controls.Add(curCard);
            page.Controls.Add(sp2);
            page.Controls.Add(scriptCard);
            page.Controls.Add(sp1);
            page.Controls.Add(topCard);
            return page;
        }

        private Panel BuildHardwarePage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var stickCard = new RoundedCard { Dock = DockStyle.Top, Height = 300 };
            var lblSticks = new Label { Text = "SMBIOS Type 17", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 28 };
            _gridSticks = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Theme.SidebarBg,
                ForeColor = Color.Black,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
            _gridSticks.Columns.Add("Slot", "Khe");
            _gridSticks.Columns.Add("Cap", "Dung lượng");
            _gridSticks.Columns.Add("Type", "Loại");
            _gridSticks.Columns.Add("Speed", "Tốc độ");
            _gridSticks.Columns.Add("Mfg", "Hãng");
            _gridSticks.Columns.Add("Part", "Mã");
            _gridSticks.Columns.Add("Ecc", "ECC");
            stickCard.Controls.Add(_gridSticks);
            stickCard.Controls.Add(lblSticks);

            var spacer = new Panel { Dock = DockStyle.Top, Height = 12 };
            var wheaCard = new RoundedCard { Dock = DockStyle.Fill };
            var wheaHeader = new Panel { Dock = DockStyle.Top, Height = 38 };
            var lblWhea = new Label { Text = "WHEA-Logger / ECC", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Location = new Point(0, 7), AutoSize = true };
            _btnCheckWhea = CreateActionButton("Quét 24h", new Point(190, 2), new Size(105, 30), Color.FromArgb(51, 65, 85));
            _btnCheckWhea.Click += (s, e) => RefreshWhea24h();
            wheaHeader.Controls.AddRange(new Control[] { lblWhea, _btnCheckWhea });

            _txtWhea = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
            wheaCard.Controls.Add(_txtWhea);
            wheaCard.Controls.Add(wheaHeader);

            page.Controls.Add(wheaCard);
            page.Controls.Add(spacer);
            page.Controls.Add(stickCard);
            return page;
        }

        private Panel BuildLogsPage()
        {
            var page = new Panel { BackColor = Theme.BgDark };

            var logCard = new RoundedCard { Dock = DockStyle.Top, Height = 230 };
            var lblLog = new Label { Text = "Nhật ký", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Color.FromArgb(203, 213, 225), Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
            logCard.Controls.Add(_txtLog);
            logCard.Controls.Add(lblLog);

            var spacer = new Panel { Dock = DockStyle.Top, Height = 12 };
            var errCard = new RoundedCard { Dock = DockStyle.Fill };
            var lblErr = new Label { Text = "Danh sách lỗi", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _gridErrors = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Theme.SidebarBg,
                ForeColor = Color.Black,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false
            };
            _gridErrors.Columns.Add("Time", "Giờ");
            _gridErrors.Columns.Add("Pattern", "Bài test");
            _gridErrors.Columns.Add("VAddr", "Địa chỉ ảo");
            _gridErrors.Columns.Add("PAddr", "Vật lý (AWE)");
            _gridErrors.Columns.Add("Flip", "Lật bit");
            _gridErrors.Columns.Add("Bits", "Bit");
            _gridErrors.Columns.Add("Lane", "Chip");
            errCard.Controls.Add(_gridErrors);
            errCard.Controls.Add(lblErr);

            page.Controls.Add(errCard);
            page.Controls.Add(spacer);
            page.Controls.Add(logCard);
            return page;
        }

        private RoundedCard CreateStatCard(string title, string value, Color accent, out Label valueLabel)
        {
            var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4) };
            var lblT = new Label { Text = title, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8f, FontStyle.Bold), Location = new Point(14, 10), AutoSize = true };
            valueLabel = new Label { Text = value, ForeColor = accent, Font = new Font("Segoe UI", 15.5f, FontStyle.Bold), Location = new Point(12, 32), AutoSize = true };
            card.Controls.Add(lblT);
            card.Controls.Add(valueLabel);
            return card;
        }

        private Button CreateActionButton(string text, Point loc, Size size, Color bg)
        {
            var btn = new Button
            {
                Text = text,
                Location = loc,
                Size = size,
                BackColor = bg,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.3f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private void SetRamPercent(int pct)
        {
            var mem = HardwareInfo.GetMemoryStatus();
            ulong mb = (ulong)(mem.AvailableMB * (pct / 100.0));
            if (mb < 64) mb = 64;
            if (mb > (ulong)_numMB.Maximum) mb = (ulong)_numMB.Maximum;
            _numMB.Value = mb;
        }

        private void LoadHardwareInfo()
        {
            _machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            _lblMemSummary.Text = string.Format("RAM: {0:0.##} GB  •  Trống: {1:0.##} GB ({2}% dùng)", mem.TotalGB, mem.AvailableGB, mem.MemoryLoadPercent);

            string nativeTag = NativeMemoryOps.IsNativeAvailable ? "⚡ MOVNTI+CLFLUSH" : "Managed";
            string aweTag = AweMemoryManager.HasLockMemoryPrivilege ? "AWE ON" : "AWE (Cần Restart)";
            string admTag = _machine.IsAdmin ? "Admin" : "User";
            _lblStatusBadges.Text = string.Format("{0}  •  {1}  •  {2}", nativeTag, aweTag, admTag);

            SetRamPercent(85); // Default high coverage (85% free RAM, Auto-Safe guarded)

            _sticks = HardwareInfo.GetSmbiosRamSticks();
            _gridSticks.Rows.Clear();
            int maxSpeed = 0;
            foreach (var s in _sticks)
            {
                if (s.SpeedMHz > maxSpeed) maxSpeed = s.SpeedMHz;
                _gridSticks.Rows.Add(s.DeviceLocator, s.CapacityMB + " MB", s.MemoryType, s.SpeedMHz + " MT/s", s.Manufacturer, s.PartNumber, s.HasEcc ? "Có" : "Không");
            }
            if (maxSpeed > 0)
            {
                int ch = _sticks.Count >= 2 ? 2 : 1;
                double theory = (maxSpeed * 8.0 * ch) / 1000.0;
                _lblBenchTheory.Text = string.Format("Lý thuyết SMBIOS ({0} MT/s × {1} kênh): ~{2:0.0} GB/s", maxSpeed, ch, theory);
            }
            RefreshWhea24h();
        }

        private void RefreshWhea24h()
        {
            var whea = HardwareInfo.CheckWheaErrorsSince(DateTime.Now.AddHours(-24));
            if (!string.IsNullOrEmpty(whea.ReadError)) { _txtWhea.Text = whea.ReadError; return; }
            _txtWhea.Text = whea.TotalEvents == 0
                ? "0 lỗi WHEA/ECC trong 24h qua."
                : string.Format("{0} sự kiện WHEA ({1} không sửa được):\r\n{2}", whea.TotalEvents, whea.UncorrectedEvents, string.Join("\r\n", whea.RecentMessages));
        }

        private void RefreshBadMemoryView()
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks.Count);
            _lblBadMemCount.Text = string.Format("Trang PFN lỗi: {0}", diag.FaultyPhysicalPages.Count);
            _txtBadMemScript.Text = AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages);
            if (string.IsNullOrEmpty(_txtBadMemCurrent.Text))
                _txtBadMemCurrent.Text = AweMemoryManager.QueryCurrentBadMemoryList();
        }

        private void BindEngineEvents()
        {
            _engine.OnLog += msg => SafeUi(() => _txtLog.AppendText(msg + Environment.NewLine));

            _engine.OnProgress += snap => SafeUi(() =>
            {
                _lastElapsed = snap.Elapsed;
                _gauge.Value = snap.ProgressPercent;
                _gauge.CenterText = string.Format("{0:0}%", snap.ProgressPercent);
                _gauge.SubText = snap.TotalPasses == 0 ? string.Format("Vòng {0} (∞)", snap.CurrentPass) : string.Format("Vòng {0}/{1}", snap.CurrentPass, snap.TotalPasses);
                _gauge.RingColor = snap.TotalErrors > 0 ? Theme.AccentRed : Theme.AccentCyan;

                _lblPhase.Text = snap.CurrentPattern;
                _lblStatSpeed.Text = string.Format("{0:0.0} MB/s", snap.SpeedMBps);
                _lblStatTime.Text = string.Format("{0:hh\\:mm\\:ss}", snap.Elapsed);
                _lblStatErrors.Text = snap.TotalErrors.ToString();
                _lblStatErrors.ForeColor = snap.TotalErrors > 0 ? Theme.AccentRed : Theme.AccentGreen;

                _miniChart.AddPoint(snap.SpeedMBps);
            });

            _engine.OnErrorFound += err => SafeUi(() =>
            {
                _gridErrors.Rows.Add(
                    err.Timestamp.ToString("HH:mm:ss"),
                    err.PatternName,
                    string.Format("0x{0:X16}", err.VirtualAddress),
                    err.HasPhysicalAddress ? string.Format("0x{0:X12}", err.PhysicalAddress) : "N/A",
                    err.FlipDirection,
                    err.FaultyBitsText,
                    err.FaultyLanesText
                );
                UpdateVisualDiagnostics(true);
            });
        }

        private void UpdateVisualDiagnostics(bool testing)
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks.Count);
            _pcbPanel.UpdateLanes(diag.LaneErrorCounts, testing, _sticks.Count > 1);
            _bitMatrix.SetMask(diag.CombinedXorMask);

            var lines = new List<string> { diag.Verdict };
            lines.AddRange(diag.Details);
            if (diag.Recommendations.Count > 0)
            {
                lines.Add("");
                lines.AddRange(diag.Recommendations);
            }
            _txtDiagSummary.Text = string.Join(Environment.NewLine, lines);

            _lblStatErrors.Text = diag.TotalErrors.ToString();
            _lblStatErrors.ForeColor = diag.TotalErrors > 0 ? Theme.AccentRed : Theme.AccentGreen;
            _lblStatHealth.Text = diag.HealthScore + " / 100";
            _lblStatHealth.ForeColor = diag.HealthScore >= 90 ? Theme.AccentGreen : (diag.HealthScore >= 60 ? Theme.AccentAmber : Theme.AccentRed);
        }

        private async void OnStartClick(object sender, EventArgs e)
        {
            _btnStart.Enabled = false;
            _btnStop.Enabled = true;
            _gridErrors.Rows.Clear();
            _txtLog.Clear();
            _miniChart.Clear();
            _pcbPanel.UpdateLanes(new long[8], true, _sticks.Count > 1);
            _bitMatrix.SetMask(0);

            _testStartTime = DateTime.Now;
            _lastTestedMB = (ulong)_numMB.Value;
            int threads = (int)_numThreads.Value;
            int passes = (int)_numPasses.Value;
            TestMode mode = _cmbMode.SelectedIndex == 0 ? TestMode.Quick :
                            (_cmbMode.SelectedIndex == 1 ? TestMode.Standard :
                            (_cmbMode.SelectedIndex == 2 ? TestMode.Deep : TestMode.Extreme));

            _cts = new CancellationTokenSource();
            try
            {
                await _engine.RunTestAsync(_lastTestedMB, threads, passes, mode, true, _cts.Token);

                // In full mode, automatically run Bandwidth & Latency Ladder so all metrics & HTML report are 100% complete
                if (!_cts.IsCancellationRequested && mode == TestMode.Deep)
                {
                    _lblPhase.Text = "Đo băng thông (GB/s)...";
                    var bench = await _engine.RunBandwidthBenchmarkAsync(_sticks, _cts.Token);
                    _engine.LastBenchmark = bench;
                    _lblBenchWrite.Text = string.Format("Write: {0:0.00} GB/s", bench.WriteGBps);
                    _lblBenchRead.Text = string.Format("Read: {0:0.00} GB/s", bench.ReadGBps);
                    _lblBenchCopy.Text = string.Format("Copy: {0:0.00} GB/s", bench.CopyGBps);

                    _lblPhase.Text = "Đo độ trễ L1 → DRAM...";
                    var lat = await _engine.RunLatencyLadderAsync(_cts.Token);
                    _engine.LastLatencyLadder = lat;
                    _latencyChart.SetData(lat);
                }

                _lastWhea = HardwareInfo.CheckWheaErrorsSince(_testStartTime);
                _lblPhase.Text = "Hoàn tất";
                UpdateVisualDiagnostics(false);
            }
            catch (Exception ex)
            {
                DiagnosticsReporter.ReportAsync("engine_exit", "Test error: " + ex.Message);
                MessageBox.Show("Lỗi khi chạy kiểm tra: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
            }
        }

        private async void CheckUpdatesInBackground(bool manual)
        {
            var rel = await Updater.CheckForUpdateAsync();
            if (rel == null)
            {
                if (manual)
                    MessageBox.Show("Bạn đang dùng bản mới nhất (v" + Updater.CurrentVersion + ").", "Cập nhật RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var ans = MessageBox.Show(
                string.Format("Đã có phiên bản mới {0} (hiện tại v{1}).\nBạn có muốn tự động tải và cập nhật ngay không?", rel.TagName, Updater.CurrentVersion),
                "Cập nhật RamTest Pro",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (ans == DialogResult.Yes)
            {
                _lblPhase.Text = "Đang tải bản " + rel.TagName + "...";
                string err = await Updater.DownloadAndApplyUpdateAsync(rel);
                if (err != null)
                {
                    MessageBox.Show("Cập nhật thất bại: " + err, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    Application.Exit();
                }
            }
        }

        private async void OnProbeStartClick(object sender, EventArgs e)
        {
            _btnProbeStart.Enabled = false;
            _btnProbeStop.Enabled = true;
            _probeChart.Clear();
            _probeCts = new CancellationTokenSource();
            try
            {
                await _engine.RunLiveFaultProbeAsync(_chkGeiger.Checked, (rate, total) => SafeUi(() =>
                {
                    _lblProbeRate.Text = string.Format("{0:0.0} lỗi/giây", rate);
                    _lblProbeRate.ForeColor = rate > 0 ? Theme.AccentRed : Theme.AccentGreen;
                    _lblProbeTotal.Text = string.Format("Tổng: {0}", total);
                    _probeChart.AddPoint(rate);
                }), _probeCts.Token);
            }
            finally
            {
                _btnProbeStart.Enabled = true;
                _btnProbeStop.Enabled = false;
            }
        }

        private async void OnLatencyClick(object sender, EventArgs e)
        {
            _btnRunLatency.Enabled = false;
            _btnRunLatency.Text = "Đang đo...";
            try
            {
                var pts = await _engine.RunLatencyLadderAsync(CancellationToken.None);
                _engine.LastLatencyLadder = pts;
                _latencyChart.SetData(pts);
            }
            finally
            {
                _btnRunLatency.Enabled = true;
                _btnRunLatency.Text = "⚡ Đo độ trễ (ns)";
            }
        }

        private async void OnBenchmarkClick(object sender, EventArgs e)
        {
            _btnRunBench.Enabled = false;
            _btnRunBench.Text = "Đang đo...";
            try
            {
                var res = await _engine.RunBandwidthBenchmarkAsync(_sticks, CancellationToken.None);
                _engine.LastBenchmark = res;
                _lblBenchWrite.Text = string.Format("Write: {0:0.00} GB/s", res.WriteGBps);
                _lblBenchRead.Text = string.Format("Read: {0:0.00} GB/s", res.ReadGBps);
                _lblBenchCopy.Text = string.Format("Copy: {0:0.00} GB/s", res.CopyGBps);
            }
            finally
            {
                _btnRunBench.Enabled = true;
                _btnRunBench.Text = "🚀 Đo băng thông";
            }
        }

        private void OnSaveBadMemBat(object sender, EventArgs e)
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks.Count);
            if (diag.FaultyPhysicalPages.Count == 0)
            {
                MessageBox.Show("Chưa có trang PFN lỗi nào.", "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CachLy_RAM_Hong.bat");
            File.WriteAllText(path, AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages));
            MessageBox.Show("Đã lưu: " + path, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnExportClick(object sender, EventArgs e)
        {
            var mem = HardwareInfo.GetMemoryStatus();
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks.Count);
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string path = RamTestEngine.ExportHtmlReport(
                dir, _machine, mem, _sticks, diag, _lastWhea,
                _engine.Errors, _engine.PatternResults,
                _engine.LastBenchmark, _engine.LastLatencyLadder,
                _lastTestedMB, _lastElapsed, _engine.LastAverageSpeedMBps, _engine.LastRunUsedAwe);
            MessageBox.Show("Đã xuất: " + path, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Information);
            try { Process.Start(path); } catch { }
        }
    }
}
