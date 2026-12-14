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
        private TestHistoryEntry _previousRun;
        private ShareReportResult _lastCloudReport;
        private bool _lastRunStopped;
        private SpdDecodeResult _currentSpdDump;
        private readonly ThermalMonitor _thermalMonitor = new ThermalMonitor();
        private DimmLocateResult _lastDimmLocate;
        private ThermalAnalysis _lastThermalAnalysis;
        private List<ThermalSample> _lastThermalSamples = new List<ThermalSample>();
        private BsodHistoryReport _bsodReport;
        private readonly StickIsolationWizard _wizard = new StickIsolationWizard();
        private readonly bool _winPeAuto;
        private readonly string _winPeOutDir;
        private Label _lblPeSummary;
        private ComboBox _cmbUsbDisks;
        private Button _btnDownloadIso;
        private Button _btnFlashUsb;
        private DataGridView _gridPeChecks;

        private readonly List<Button> _navButtons = new List<Button>();
        private readonly List<Control> _pages = new List<Control>();
        private readonly Dictionary<int, SubTabHost> _subHosts = new Dictionary<int, SubTabHost>();
        private int _activePageIndex = 0;
        private Panel _contentHost;

        private Label _lblMemSummary;
        private Label _lblStatusBadges;

        // Workspace 0: Kiểm tra & Kết luận
        private RadialGauge _gauge;
        private Label _lblMaxRamInfo;
        private ComboBox _cmbLoopMode;
        private TextBox _txtCaseId;
        private Button _btnStart;
        private Button _btnStop;
        private Button _btnExport;
        private Button _btnShare;
        private Label _lblStatSpeed;
        private Label _lblStatTime;
        private Label _lblStatErrors;
        private Label _lblStatHealth;
        private Label _lblPhase;
        private LiveBandwidthChart _miniChart;
        private TextBox _txtDecisionTree;
        private QrCodePanel _qrPanel;
        private CheckBox _chkSoundAlert;
        private CheckBox _chkEarlyStop;
        private ComboBox _cmbRepairState;
        private TextBox _txtTechNote;
        private Button _btnSaveRepairMeta;

        // Workspace 1: Định vị Phần cứng (PCB, Probe, Wizard)
        private RamStickPcbPanel _pcbPanel;
        private BitMatrixPanel _bitMatrix;
        private ComboBox _cmbLayout;
        private TextBox _txtDiagSummary;
        private ComboBox _cmbWizardMode;
        private Label _lblWizA;
        private Label _lblWizB;
        private TextBox _txtWizVerdict;

        // Page 2: SPD / Firmware Lab
        private DataGridView _gridSpdInfo;
        private TextBox _txtSpdHex;
        private TextBox _txtSpdAlert;
        private Label _lblSpdFileTitle;
        private Button _btnSpdFixCrc;
        private Button _btnSpdSyncPcb;

        // Page 2b: No-POST Dead RAM Rescue & Programmer Bridge
        private ComboBox _cmbProgTarget;
        private ComboBox _cmbProgAddr;
        private ComboBox _cmbProgSize;
        private CheckBox _chkDdr5Adapter;
        private TextBox _txtIcMarking;
        private ComboBox _cmbIcChipCount;
        private ComboBox _cmbIcForm;
        private ComboBox _cmbDonorPreset;
        private TextBox _txtDonorSummary;
        private TextBox _txtRescueConsole;
        private byte[] _generatedDonorSpd;

        // Page 3: Thermal & Voltage Monitor
        private Label _lblThermCpu;
        private Label _lblThermRam;
        private Label _lblThermVolt;
        private Label _lblThermClass;
        private TextBox _txtThermVerdict;
        private ThermalChartPanel _thermalChart;

        // Page 4: Thermal Probe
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

        // Page 5: Hardware, WHEA & BSOD Minidump
        private DataGridView _gridSticks;
        private Label _lblSpdStatus;
        private TextBox _txtWhea;
        private Label _lblBsodSummary;
        private TextBox _txtBsodHistory;

        // Page 6: Logs & Errors
        private TextBox _txtLog;
        private DataGridView _gridErrors;

        public MainForm() : this(false, "") { }

        public MainForm(bool winPeAuto, string winPeOutDir = "")
        {
            _winPeAuto = winPeAuto;
            _winPeOutDir = winPeOutDir ?? "";
            Text = "RamTest Pro v" + Updater.CurrentVersion + " — TRUONGPHAT" + (winPeAuto ? " [WinPE Boot]" : "");
            Size = new Size(1240, 780);
            MinimumSize = new Size(1060, 680);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.BgDark;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            AutoEnsureAwePrivilege();
            _previousRun = FlightRecorder.GetPreviousHistory();
            DiagnosticsReporter.FlushOfflineQueueAsync();
            BuildLayout();
            LoadHardwareInfo();
            BindEngineEvents();
            ShowPage(0);
            if (_machine == null || !_machine.IsWinPe)
                CheckUpdatesInBackground(false);

            var recovery = FlightRecorder.RecoverInterruptedSession();
            if (recovery != null && recovery.HasRecovery)
            {
                if (!string.IsNullOrEmpty(recovery.CaseId) && _txtCaseId != null)
                    _txtCaseId.Text = recovery.CaseId;
                if (recovery.Errors.Count > 0 || recovery.FaultyPfns.Count > 0)
                {
                    _engine.RestoreRecoveredErrors(recovery.Errors, recovery.FaultyPfns, recovery.TestedMB);
                    UpdateVisualDiagnostics(false);
                    var recDiag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
                    try
                    {
                        string dirRec = !string.IsNullOrEmpty(_winPeOutDir) ? _winPeOutDir : AppDomain.CurrentDomain.BaseDirectory;
                        RamTestEngine.ExportHtmlReport(dirRec, _machine, HardwareInfo.GetMemoryStatus(), _sticks, recDiag, _lastWhea,
                            _engine.Errors, _engine.PatternResults, null, null, recovery.TestedMB, TimeSpan.Zero, 0, true,
                            recovery.CaseId, 0, _previousRun, _currentSpdDump, _lastDimmLocate, null, null, _bsodReport);
                    }
                    catch { }
                    DiagnosticsReporter.UploadFullReportAsync(BuildCurrentReportContext(recDiag), true);
                }
                _txtLog.AppendText("[HỘP ĐEN BSOD] " + recovery.SummaryMessage.Replace("\n", " | ") + Environment.NewLine);
                Shown += (s, e) => MessageBox.Show(recovery.SummaryMessage, "Hộp đen phục hồi lỗi sau BSOD / Treo cứng", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            if (_winPeAuto)
            {
                _cmbLoopMode.SelectedIndex = 2; // 1 full comprehensive pass in WinPE (~97-99% RAM)
                Shown += (s, e) =>
                {
                    var t = new System.Windows.Forms.Timer { Interval = 1800 };
                    t.Tick += (ts, te) => { t.Stop(); t.Dispose(); OnStartClick(this, EventArgs.Empty); };
                    t.Start();
                };
            }
            FormClosed += (s, e) => { _thermalMonitor.Dispose(); };
            AutoProvisioner.EnsureEmbeddedExtracted();
            if (!_winPeAuto)
            {
                AutoProvisioner.EnsureDriversAndEnginesBackgroundAsync(
                    msg => SafeUi(() => { if (_txtLog != null) _txtLog.AppendText("[AUTO-SETUP] " + msg + Environment.NewLine); }),
                    () => SafeUi(() => { RefreshThermalSnapshotOnce(); RefreshProgrammerTargets(); RefreshWinPePreflight(); }));
            }
            RefreshThermalSnapshotOnce();
            RefreshBsodScan();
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
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                if (InvokeRequired)
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (!IsDisposed && !Disposing && IsHandleCreated)
                        {
                            try { action(); } catch { }
                        }
                    }));
                }
                else
                {
                    action();
                }
            }
            catch { }
        }

        private void StyleDarkGrid(DataGridView g)
        {
            g.Dock = DockStyle.Fill;
            g.BackgroundColor = Theme.SidebarBg;
            g.BorderStyle = BorderStyle.None;
            g.GridColor = Theme.CardBorder;
            g.EnableHeadersVisualStyles = false;
            g.ReadOnly = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.RowHeadersVisible = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.ColumnHeadersHeight = 30;
            g.RowTemplate.Height = 26;

            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(18, 20, 25);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextMuted;
            g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.6f, FontStyle.Bold);
            g.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;

            g.DefaultCellStyle.BackColor = Color.FromArgb(24, 27, 33);
            g.DefaultCellStyle.ForeColor = Theme.TextPrimary;
            g.DefaultCellStyle.Font = new Font("Consolas", 8.6f);
            g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(31, 61, 117);
            g.DefaultCellStyle.SelectionForeColor = Color.White;
            g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(28, 31, 38);
        }

        private void BuildLayout()
        {
            // Left Sidebar (248px at 96DPI)
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 248, BackColor = Theme.SidebarBg, Padding = new Padding(10, 14, 10, 12) };
            sidebar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.CardBorder, 1f))
                    e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };

            var brandPanel = new Panel { Dock = DockStyle.Top, Height = 54 };
            var lblBrand = new Label { Text = "RAMTEST PRO", Font = new Font("Consolas", 13.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            var lblVer = new Label { Text = "v" + Updater.CurrentVersion + " | Trường Phát Lab", Font = new Font("Consolas", 8.2f), ForeColor = Theme.TextMuted, Dock = DockStyle.Top, Height = 20 };
            brandPanel.Controls.Add(lblVer);
            brandPanel.Controls.Add(lblBrand);

            var navFlow = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 5, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
            navFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            string[] navNames = {
                " Kiểm tra && Kết luận",
                " Định vị Chip && Kênh",
                " Nhiệt độ && Hiệu năng",
                " SPD && Phần cứng",
                " USB Boot && Cứu hộ"
            };

            for (int i = 0; i < navNames.Length; i++)
            {
                int idx = i;
                navFlow.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
                var btn = new Button
                {
                    Text = navNames[i],
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, 2, 0, 2),
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
                    ForeColor = Theme.TextMuted,
                    BackColor = Theme.SidebarBg,
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Paint += (s, e) =>
                {
                    if (_activePageIndex == idx)
                    {
                        using (var br = new SolidBrush(Theme.AccentCyan))
                            e.Graphics.FillRectangle(br, 0, 6, 2, btn.Height - 12);
                    }
                };
                btn.Click += (s, e) => ShowPage(idx);
                navFlow.Controls.Add(btn, 0, i);
                _navButtons.Add(btn);
            }

            var footerPanel = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 1, RowCount = 2, Height = 76 };
            footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footerPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
            footerPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));

            var btnWebHub = new Button
            {
                Text = "Mở trung tâm Web",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 2),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Theme.AccentCyan,
                BackColor = Theme.CardBg,
                Cursor = Cursors.Hand
            };
            btnWebHub.FlatAppearance.BorderColor = Theme.CardBorder;
            btnWebHub.Click += (s, e) => { try { Process.Start(new ProcessStartInfo(DiagnosticsReporter.DashboardUrl) { UseShellExecute = true }); } catch { } };

            var btnUpdate = new Button
            {
                Text = "Kiểm tra cập nhật",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 2),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.8f),
                ForeColor = Theme.TextMuted,
                BackColor = Theme.SidebarBg,
                Cursor = Cursors.Hand
            };
            btnUpdate.FlatAppearance.BorderColor = Theme.CardBorder;
            btnUpdate.Click += (s, e) => CheckUpdatesInBackground(true);

            footerPanel.Controls.Add(btnWebHub, 0, 0);
            footerPanel.Controls.Add(btnUpdate, 0, 1);

            sidebar.Controls.Add(navFlow);
            sidebar.Controls.Add(brandPanel);
            sidebar.Controls.Add(footerPanel);

            // Top Telemetry Strip
            var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 46, BackColor = Theme.SidebarBg, ColumnCount = 2, RowCount = 1, Padding = new Padding(14, 0, 14, 0) };
            header.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.CardBorder, 1f))
                    e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
            _lblMemSummary = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 9.0f, FontStyle.Bold), AutoEllipsis = true };
            _lblStatusBadges = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.AccentCyan, Font = new Font("Consolas", 8.5f), AutoEllipsis = true };
            header.Controls.Add(_lblMemSummary, 0, 0);
            header.Controls.Add(_lblStatusBadges, 1, 0);

            _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, Padding = new Padding(12) };

            // 5 Workspaces
            _pages.Add(BuildDashboardPage());

            var wsLocate = new SubTabHost();
            wsLocate.AddTab("Sơ đồ PCB && Kênh/Rank", BuildPcbPage());
            wsLocate.AddTab("Dò nhiệt 2 mặt Geiger", BuildThermalProbePage());
            wsLocate.AddTab("Tách khe / Tách thanh", BuildIsolationWizardPage());
            _subHosts[1] = wsLocate;
            _pages.Add(wsLocate);

            var wsThermPerf = new SubTabHost();
            wsThermPerf.AddTab("Biểu đồ Nhiệt && Điện áp", BuildThermalMonitorPage());
            wsThermPerf.AddTab("Băng thông AVX2 && Độ trễ DRAM", BuildLatencyBenchmarkPage());
            _subHosts[2] = wsThermPerf;
            _pages.Add(wsThermPerf);

            var wsSpdHw = new SubTabHost();
            wsSpdHw.AddTab("SPD / FW Lab (.bin)", BuildSpdLabPage());
            wsSpdHw.AddTab("Cứu RAM Không Lên (No-POST)", BuildDeadRamRescuePage());
            wsSpdHw.AddTab("SMBIOS, WHEA && BSOD Minidump", BuildHardwarePage());
            wsSpdHw.ActiveChanged += subIdx =>
            {
                if (subIdx == 1) RefreshProgrammerTargets();
            };
            _subHosts[3] = wsSpdHw;
            _pages.Add(wsSpdHw);

            var wsRescue = new SubTabHost();
            wsRescue.AddTab("USB Boot WinPE (97-99% RAM)", BuildWinPeBootPage());
            wsRescue.AddTab("Khóa PFN Onboard", BuildBadMemoryRescuePage());
            wsRescue.AddTab("Nhật ký && Bảng lỗi", BuildLogsPage());
            wsRescue.ActiveChanged += subIdx =>
            {
                if (subIdx == 0) RefreshWinPePreflight();
                else if (subIdx == 1) RefreshBadMemoryView();
            };
            _subHosts[4] = wsRescue;
            _pages.Add(wsRescue);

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
            _activePageIndex = index;
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Visible = (i == index);
                _navButtons[i].BackColor = (i == index) ? Theme.CardBg : Theme.SidebarBg;
                _navButtons[i].ForeColor = (i == index) ? Theme.TextPrimary : Theme.TextMuted;
                _navButtons[i].Invalidate();
            }
            if (index == 4) { RefreshWinPePreflight(); RefreshBadMemoryView(); }
        }

        private void SwitchWorkspace(int workspaceIdx, int subTabIdx)
        {
            ShowPage(workspaceIdx);
            SubTabHost host;
            if (_subHosts.TryGetValue(workspaceIdx, out host))
                host.SelectTab(subTabIdx);
        }

        private Panel BuildDashboardPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 240f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // Row 0: 4 KPI Digital Readout Cells
            var statRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(0) };
            for (int i = 0; i < 4; i++) statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            statRow.Controls.Add(CreateStatCard("Tốc độ thực tế", "0 MB/s", Theme.AccentCyan, out _lblStatSpeed), 0, 0);
            statRow.Controls.Add(CreateStatCard("Thời gian chạy", "00:00:00", Color.FromArgb(90, 146, 232), out _lblStatTime), 1, 0);
            statRow.Controls.Add(CreateStatCard("Lỗi phát hiện", "0", Theme.AccentGreen, out _lblStatErrors), 2, 0);
            statRow.Controls.Add(CreateStatCard("Độ ổn định", "100 / 100", Theme.AccentGreen, out _lblStatHealth), 3, 0);
            root.Controls.Add(statRow, 0, 0);

            // Row 1: Linear Meter + Control Panel
            var midRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            midRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240f));
            midRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var gaugeCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 8, 0), Padding = new Padding(8) };
            var gaugeLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            gaugeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            gaugeLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            gaugeLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
            _gauge = new RadialGauge { Dock = DockStyle.Fill };
            _lblPhase = new Label { Text = "Sẵn sàng (100% RAM)", Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, Font = new Font("Consolas", 8.4f), TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true };
            gaugeLayout.Controls.Add(_gauge, 0, 0);
            gaugeLayout.Controls.Add(_lblPhase, 0, 1);
            gaugeCard.Controls.Add(gaugeLayout);
            midRow.Controls.Add(gaugeCard, 0, 0);

            // Control Card (MAX 100% RAM + Unlimited + Cold-to-Hot Soak)
            var cfgCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0), Padding = new Padding(14, 10, 14, 10) };
            var cfgGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            cfgGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            cfgGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            cfgGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
            cfgGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
            cfgGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _lblMaxRamInfo = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = new Font("Consolas", 9.6f, FontStyle.Bold),
                ForeColor = Theme.AccentGreen,
                Text = "MAX 100% RAM trống | 100% CPU | 23 bài kiểm tra + iGPU DMA"
            };
            cfgGrid.Controls.Add(_lblMaxRamInfo, 0, 0);

            var loopRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Padding = new Padding(0, 4, 0, 4) };
            loopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78f));
            loopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            loopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74f));
            loopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
            var lblLoop = new Label { Text = "Chế độ:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            _cmbLoopMode = new DarkComboBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f) };
            _cmbLoopMode.Items.AddRange(new object[] {
                "Liên tục không giới hạn (Burn-in tới khi Dừng, 23 bài)",
                "Cold-to-Hot + Deep Bit-Fade (Quét nguội và rò điện nhiệt)",
                "1 vòng toàn diện (23 bài + Bench + Độ trễ L1-DRAM)",
                "4 vòng tiêu chuẩn (Kiểm tra sau khi thay chip RAM)",
                "8 vòng ép sâu (Bắt lỗi chập chờn và Thermal Bit Fade)",
                "16 vòng Burn-in dài (Kiểm định ổn định)"
            });
            _cmbLoopMode.SelectedIndex = 0;
            var lblCase = new Label { Text = "Mã ca:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Padding = new Padding(0, 0, 6, 0) };
            _txtCaseId = new TextBox { Dock = DockStyle.Fill, BackColor = Theme.SidebarBg, ForeColor = Theme.AccentCyan, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9.2f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 4) };
            loopRow.Controls.Add(lblLoop, 0, 0);
            loopRow.Controls.Add(_cmbLoopMode, 1, 0);
            loopRow.Controls.Add(lblCase, 2, 0);
            loopRow.Controls.Add(_txtCaseId, 3, 0);
            cfgGrid.Controls.Add(loopRow, 0, 1);

            var optRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0) };
            optRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            optRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            optRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var lblBadges = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = Theme.TextMuted,
                Font = new Font("Consolas", 8.2f),
                Text = "23 thuật toán: March C-/SS/LR/RAW | GALPAT | Rowhammer | iGPU DMA | TM5 | FFT"
            };
            _chkSoundAlert = new CheckBox { Text = "Còi báo lỗi", AutoSize = true, Checked = true, ForeColor = Theme.AccentCyan, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(8, 6, 8, 0) };
            _chkEarlyStop = new CheckBox { Text = "Dừng >=64 lỗi", AutoSize = true, Checked = false, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(0, 6, 0, 0) };
            optRow.Controls.Add(lblBadges, 0, 0);
            optRow.Controls.Add(_chkSoundAlert, 1, 0);
            optRow.Controls.Add(_chkEarlyStop, 2, 0);
            cfgGrid.Controls.Add(optRow, 0, 2);

            var btnBar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
            _btnStart = CreateActionButton("▶ Bắt đầu MAX 100%", new Size(162, 36), Theme.AccentBlue);
            _btnStart.Click += OnStartClick;
            _btnStop = CreateActionButton("■ Dừng", new Size(80, 36), Color.FromArgb(158, 42, 43));
            _btnStop.Enabled = false;
            _btnStop.Click += (s, e) => { if (_cts != null) _cts.Cancel(); };
            _btnExport = CreateActionButton("Xuất HTML / PDF", new Size(124, 36), Color.FromArgb(36, 41, 51));
            _btnExport.Click += OnExportClick;
            _btnShare = CreateActionButton("Gửi phiếu Web && QR", new Size(140, 36), Color.FromArgb(31, 99, 73));
            _btnShare.Click += OnShareClick;
            btnBar.Controls.AddRange(new Control[] { _btnStart, _btnStop, _btnExport, _btnShare });
            cfgGrid.Controls.Add(btnBar, 0, 3);

            cfgCard.Controls.Add(cfgGrid);
            midRow.Controls.Add(cfgCard, 1, 0);
            root.Controls.Add(midRow, 0, 1);

            // Row 2: Live Speed Chart (Left 52%) + Decision Tree & QR Stamp (Right 48%)
            var botRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            botRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
            botRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

            var chartCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 6, 0) };
            _miniChart = new LiveBandwidthChart { Dock = DockStyle.Fill, Title = "Biểu đồ tốc độ bus RAM (MB/s)", EmptyText = "Chưa có phiên đo. Bấm Bắt đầu để chạy." };
            chartCard.Controls.Add(_miniChart);
            botRow.Controls.Add(chartCard, 0, 0);

            var treeCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0), Padding = new Padding(12, 10, 12, 8), AccentBarColor = Theme.AccentGreen };
            var treeGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            treeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            treeGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122f));
            treeGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
            treeGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            treeGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));

            var lblTree = new Label { Text = "Phân tích lỗi && Phiếu QR kỹ thuật viên", Dock = DockStyle.Fill, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            _txtDecisionTree = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SidebarBg,
                ForeColor = Theme.TextPrimary,
                Font = new Font("Segoe UI", 8.8f),
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 4, 8, 4),
                Text = "Sẵn sàng phân tích XMP, đường địa chỉ (CA/RA), Kênh/Rank/Row, nhiệt độ, Serial bảo hành và BSOD Minidump."
            };
            _qrPanel = new QrCodePanel { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };

            var repRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 2, 0, 0) };
            repRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168f));
            repRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            repRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90f));
            _cmbRepairState = new DarkComboBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 8.4f), Margin = new Padding(0, 3, 0, 3) };
            _cmbRepairState.Items.AddRange(new object[] {
                "Chờ kiểm tra / Mới",
                "Đã thay chip nhớ",
                "Đã khóa PFN Onboard",
                "Đã nạp lại SPD",
                "Đã vệ sinh / Hạ XMP",
                "Hoàn tất · Bảo hành OK"
            });
            _cmbRepairState.SelectedIndex = 0;
            _txtTechNote = new TextBox { Dock = DockStyle.Fill, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 8.6f), Margin = new Padding(6, 4, 6, 4), Text = "" };
            _btnSaveRepairMeta = CreateActionButton("Lưu trạng thái", new Size(88, 28), Color.FromArgb(31, 99, 73));
            _btnSaveRepairMeta.Dock = DockStyle.Fill; _btnSaveRepairMeta.Margin = new Padding(0, 2, 0, 2); _btnSaveRepairMeta.Padding = new Padding(4, 0, 4, 0);
            _btnSaveRepairMeta.Click += OnSaveRepairMetaClick;
            repRow.Controls.Add(_cmbRepairState, 0, 0);
            repRow.Controls.Add(_txtTechNote, 1, 0);
            repRow.Controls.Add(_btnSaveRepairMeta, 2, 0);

            treeGrid.Controls.Add(lblTree, 0, 0);
            treeGrid.SetColumnSpan(lblTree, 2);
            treeGrid.Controls.Add(_txtDecisionTree, 0, 1);
            treeGrid.Controls.Add(_qrPanel, 1, 1);
            treeGrid.Controls.Add(repRow, 0, 2);
            treeGrid.SetColumnSpan(repRow, 2);
            treeCard.Controls.Add(treeGrid);
            botRow.Controls.Add(treeCard, 1, 0);

            root.Controls.Add(botRow, 0, 2);
            return root;
        }

        private Panel BuildPcbPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 26f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 24f));

            var barCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(10, 8, 10, 8) };
            var barFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            var lblLayout = new Label { Text = "Kiến trúc:", AutoSize = true, Margin = new Padding(0, 7, 6, 0), ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9.0f, FontStyle.Bold) };
            _cmbLayout = new DarkComboBox { Width = 178, Margin = new Padding(0, 3, 8, 0), Font = new Font("Segoe UI", 8.8f) };
            _cmbLayout.Items.AddRange(new object[] { "x8 — 2 mặt (Rank 0 + 1)", "x8 — 1 mặt (C1–C8)", "x16 / LPDDR (C1–C4)", "DDR5 (Kênh A | B)" });
            _cmbLayout.SelectedIndex = 0;
            _cmbLayout.SelectedIndexChanged += (s, e) =>
            {
                _pcbPanel.LayoutMode = _cmbLayout.SelectedIndex == 0 ? RamLayoutMode.X8DualRank :
                                       (_cmbLayout.SelectedIndex == 1 ? RamLayoutMode.X8SingleRank :
                                       (_cmbLayout.SelectedIndex == 2 ? RamLayoutMode.X16FourChip : RamLayoutMode.Ddr5DualSub));
                _pcbPanel.Invalidate();
            };

            var b1 = CreateActionButton("Mẫu chip C1", new Size(88, 30), Color.FromArgb(122, 79, 24));
            b1.Click += (s, e) => { _engine.InjectDemoScenario(0); UpdateVisualDiagnostics(false); };
            var b2 = CreateActionButton("Mẫu lỗi bit", new Size(86, 30), Color.FromArgb(122, 79, 24));
            b2.Click += (s, e) => { _engine.InjectDemoScenario(1); UpdateVisualDiagnostics(false); };
            var b3 = CreateActionButton("Mẫu XMP", new Size(78, 30), Color.FromArgb(122, 79, 24));
            b3.Click += (s, e) => { _engine.InjectDemoScenario(2); UpdateVisualDiagnostics(false); };
            var b4 = CreateActionButton("Đứt đường Đ/C", new Size(106, 30), Color.FromArgb(148, 42, 43));
            b4.Click += (s, e) => { _engine.InjectDemoScenario(3); UpdateVisualDiagnostics(false); };
            var bRdtsc = CreateActionButton("Đo Bank RDTSC", new Size(118, 30), Theme.AccentBlue);
            bRdtsc.Click += (s, e) =>
            {
                var cal = AddressMapper.ProbeHardwareRowConflict();
                _txtDiagSummary.Text = "[Đo phần cứng RDTSC] " + cal.Summary + Environment.NewLine + Environment.NewLine + _txtDiagSummary.Text;
            };
            foreach (var bb in new[] { b1, b2, b3, b4, bRdtsc })
            {
                bb.Margin = new Padding(0, 0, 5, 0);
                bb.Padding = new Padding(6, 0, 6, 0);
                bb.Font = new Font("Segoe UI", 8.6f, FontStyle.Bold);
            }
            barFlow.Controls.AddRange(new Control[] { lblLayout, _cmbLayout, b1, b2, b3, b4, bRdtsc });
            barCard.Controls.Add(barFlow);
            root.Controls.Add(barCard, 0, 0);

            var pcbCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            _pcbPanel = new RamStickPcbPanel { Dock = DockStyle.Fill };
            pcbCard.Controls.Add(_pcbPanel);
            root.Controls.Add(pcbCard, 0, 1);

            var bitCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            _bitMatrix = new BitMatrixPanel { Dock = DockStyle.Fill };
            bitCard.Controls.Add(_bitMatrix);
            root.Controls.Add(bitCard, 0, 2);

            var diagCard = new RoundedCard { Dock = DockStyle.Fill };
            _txtDiagSummary = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.CardBg, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 9.5f), BorderStyle = BorderStyle.None, Text = "Chưa có dữ liệu chẩn đoán." };
            diagCard.Controls.Add(_txtDiagSummary);
            root.Controls.Add(diagCard, 0, 3);

            return root;
        }

        private Panel BuildSpdLabPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));

            // Row 0: SPD Lab Actions
            var topCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(10, 8, 10, 8), AccentBarColor = Theme.AccentCyan };
            var fTop = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1 };
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.5f));
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.5f));
            fTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19f));

            var smFont = new Font("Segoe UI", 8.4f, FontStyle.Bold);
            var btnOpen = CreateActionButton("Mở file .bin", new Size(100, 32), Theme.AccentBlue);
            btnOpen.Font = smFont; btnOpen.Dock = DockStyle.Fill; btnOpen.Margin = new Padding(0, 1, 4, 1);
            btnOpen.Click += OnSpdOpenClick;
            var btnDiff = CreateActionButton("So 2 file .bin", new Size(100, 32), Color.FromArgb(36, 41, 51));
            btnDiff.Font = smFont; btnDiff.Dock = DockStyle.Fill; btnDiff.Margin = new Padding(0, 1, 4, 1);
            btnDiff.Click += OnSpdDiffClick;
            _btnSpdFixCrc = CreateActionButton("Sửa CRC-16", new Size(100, 32), Color.FromArgb(36, 41, 51));
            _btnSpdFixCrc.Font = smFont; _btnSpdFixCrc.Dock = DockStyle.Fill; _btnSpdFixCrc.Margin = new Padding(0, 1, 4, 1);
            _btnSpdFixCrc.Enabled = false;
            _btnSpdFixCrc.Click += OnSpdFixCrcClick;
            _btnSpdSyncPcb = CreateActionButton("Áp lên PCB", new Size(100, 32), Color.FromArgb(36, 41, 51));
            _btnSpdSyncPcb.Font = smFont; _btnSpdSyncPcb.Dock = DockStyle.Fill; _btnSpdSyncPcb.Margin = new Padding(0, 1, 4, 1);
            _btnSpdSyncPcb.Enabled = false;
            _btnSpdSyncPcb.Click += OnSpdSyncPcbClick;
            var btnDemo = CreateActionButton("Mẫu DDR4 lỗi", new Size(100, 32), Color.FromArgb(122, 79, 24));
            btnDemo.Font = smFont; btnDemo.Dock = DockStyle.Fill; btnDemo.Margin = new Padding(0, 1, 4, 1);
            btnDemo.Click += OnSpdSampleClick;
            var btnRescue = CreateActionButton("Mạch nạp SPD", new Size(100, 32), Color.FromArgb(31, 99, 73));
            btnRescue.Font = smFont; btnRescue.Dock = DockStyle.Fill; btnRescue.Margin = new Padding(0, 1, 0, 1);
            btnRescue.Click += (s, e) => SwitchWorkspace(3, 1);
            fTop.Controls.Add(btnOpen, 0, 0);
            fTop.Controls.Add(btnDiff, 1, 0);
            fTop.Controls.Add(_btnSpdFixCrc, 2, 0);
            fTop.Controls.Add(_btnSpdSyncPcb, 3, 0);
            fTop.Controls.Add(btnDemo, 4, 0);
            fTop.Controls.Add(btnRescue, 5, 0);
            topCard.Controls.Add(fTop);
            root.Controls.Add(topCard, 0, 0);

            // Row 1: Balanced 2-Column Split (Left = Decoded JEDEC Table + Alerts, Right = Hex/Diff Inspector)
            var mid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

            var leftCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            var leftGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            leftGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 72f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 28f));

            _lblSpdFileTitle = new Label
            {
                Text = "Giải mã JEDEC SPD (DDR3 / DDR4 / DDR5)",
                Dock = DockStyle.Fill,
                ForeColor = Theme.AccentCyan,
                Font = new Font("Segoe UI", 9.6f, FontStyle.Bold),
                AutoEllipsis = true
            };
            _gridSpdInfo = new DataGridView();
            StyleDarkGrid(_gridSpdInfo);
            _gridSpdInfo.Columns.Add("Field", "Thông số JEDEC");
            _gridSpdInfo.Columns.Add("Value", "Giá trị giải mã");
            _gridSpdInfo.Columns[0].FillWeight = 30f;
            _gridSpdInfo.Columns[1].FillWeight = 70f;

            _txtSpdAlert = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SidebarBg,
                ForeColor = Theme.AccentGreen,
                Font = new Font("Segoe UI", 9f),
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 8, 0, 0),
                Text = "Sẵn sàng kiểm tra CRC-16, Timing Linter (tRC ≥ tRAS + tRP) và Hãng Die Chip (JEP106).\r\nMở file dump từ SPD-Reader-Writer / RT809H / CH341A / Thaiphoon Burner để phân tích."
            };

            leftGrid.Controls.Add(_lblSpdFileTitle, 0, 0);
            leftGrid.Controls.Add(_gridSpdInfo, 0, 1);
            leftGrid.Controls.Add(_txtSpdAlert, 0, 2);
            leftCard.Controls.Add(leftGrid);
            mid.Controls.Add(leftCard, 0, 0);

            var rightCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 0) };
            var lblHex = new Label { Text = "Hex Inspector / So sánh Byte Diff", Font = new Font("Segoe UI", 9.6f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _txtSpdHex = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                BackColor = Theme.SidebarBg,
                ForeColor = Color.FromArgb(186, 230, 253),
                Font = new Font("Consolas", 8.8f),
                BorderStyle = BorderStyle.None,
                Text = "Chưa nạp file SPD nào.\r\n\r\nQuy trình sửa chữa chuẩn:\r\n1. Đọc file .bin bằng mạch nạp ngoài\r\n   (SPD-Reader-Writer / RT809H / CH341A).\r\n2. Mở vào đây kiểm tra CRC-16, Die, Timing.\r\n3. Bấm 'So sánh 2 file' (Sống vs Lỗi) để\r\n   xem chính xác từng byte bị hỏng.\r\n4. Kết quả tự gắn vào HTML & Web /r/CODE."
            };
            rightCard.Controls.Add(_txtSpdHex);
            rightCard.Controls.Add(lblHex);
            mid.Controls.Add(rightCard, 1, 0);
            root.Controls.Add(mid, 0, 1);

            // Row 2: Open-Source & Pro External Tool Bridge
            var bridgeCard = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 8) };
            var fBridge = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            var lblBridge = new Label { Text = "Công cụ ngoài:", AutoSize = true, Margin = new Padding(0, 8, 10, 0), ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };

            var bSpdRw = CreateActionButton("SPD-Reader-Writer", new Size(146, 32), Theme.AccentBlue);
            bSpdRw.Click += async (s, e) => { string r = await AutoProvisioner.LaunchOrInstallToolAsync("spdrwgui", null); if (_txtSpdAlert != null) _txtSpdAlert.Text = r; };

            var bDdr5 = CreateActionButton("DDR5 XMP Editor", new Size(134, 32), Color.FromArgb(36, 41, 51));
            bDdr5.Click += (s, e) => SpdAnalyzer.LaunchExternalOrUrl("https://github.com/ec-/DDR5XMPEditor", "DDR5XMPEditor.exe");

            var bThp = CreateActionButton("Thaiphoon / HWiNFO", new Size(144, 32), Color.FromArgb(36, 41, 51));
            bThp.Click += (s, e) => SpdAnalyzer.LaunchExternalOrUrl("https://www.hwinfo.com/download/", "Thaiphoon.exe", "HWiNFO64.exe");

            var bRec = CreateActionButton("DDR5 SPD Recovery", new Size(138, 32), Color.FromArgb(36, 41, 51));
            bRec.Click += (s, e) => SpdAnalyzer.LaunchExternalOrUrl("https://github.com/ubihazard/ddr5-spd-recovery", "ddr5-spd-recovery.exe");

            fBridge.Controls.AddRange(new Control[] { lblBridge, bSpdRw, bDdr5, bThp, bRec });
            bridgeCard.Controls.Add(fBridge);
            root.Controls.Add(bridgeCard, 0, 2);

            return root;
        }

        private void RenderSpdDecodeResult(SpdDecodeResult r)
        {
            _currentSpdDump = r;
            _gridSpdInfo.Rows.Clear();
            if (r == null || !r.ValidFile)
            {
                _lblSpdFileTitle.Text = "Không đọc được file SPD";
                _txtSpdAlert.ForeColor = Theme.AccentRed;
                _txtSpdAlert.Text = r != null ? r.ErrorMessage : "Lỗi không xác định.";
                _btnSpdFixCrc.Enabled = false;
                _btnSpdSyncPcb.Enabled = false;
                return;
            }

            _lblSpdFileTitle.Text = string.Format("SPD: {0} ({1} byte · {2} {3})", r.FileName, r.FileSize, r.DramGeneration, r.ModuleType);
            _gridSpdInfo.Rows.Add("Thế hệ / Dạng", r.DramGeneration + " — " + r.ModuleType + " (" + r.VoltageText + ")");
            _gridSpdInfo.Rows.Add("Hãng Module", r.ModuleManufacturer);
            _gridSpdInfo.Rows.Add("Hãng Die Chip", r.DieManufacturer);
            _gridSpdInfo.Rows.Add("Part Number", r.PartNumber);
            _gridSpdInfo.Rows.Add("Serial / SX", r.SerialNumber + "  •  " + r.ManufacturingDate);
            _gridSpdInfo.Rows.Add("Cấu trúc chip", r.GeometrySummary);
            _gridSpdInfo.Rows.Add("Timing JEDEC", r.TimingSummary);
            _gridSpdInfo.Rows.Add("Profile OC", r.ProfileSummary);
            _gridSpdInfo.Rows.Add("CRC-16", r.CrcSummaryText);

            var alertLines = new List<string>();
            if (r.AllCrcValid && r.LinterWarnings.Count == 0)
            {
                _txtSpdAlert.ForeColor = Theme.AccentGreen;
                alertLines.Add("[OK] SPD / Firmware HỢP LỆ: Toàn bộ CRC-16 khớp chuẩn JEDEC và vượt qua kiểm tra Timing Linter.");
            }
            else
            {
                _txtSpdAlert.ForeColor = r.AllCrcValid ? Theme.AccentAmber : Theme.AccentRed;
                for (int i = 0; i < r.LinterWarnings.Count; i++)
                    alertLines.Add("[WARN] " + r.LinterWarnings[i]);
            }
            _txtSpdAlert.Text = string.Join(Environment.NewLine, alertLines);
            _txtSpdHex.Text = SpdAnalyzer.FormatHexDump(r.RawBytes, r.RawBytes.Length);
            bool canFix = !r.AllCrcValid && r.CrcBlocks.Count > 0;
            _btnSpdFixCrc.Enabled = canFix;
            _btnSpdFixCrc.BackColor = canFix ? Color.FromArgb(31, 99, 73) : Color.FromArgb(36, 41, 51);
            _btnSpdSyncPcb.Enabled = true;
            _btnSpdSyncPcb.BackColor = Theme.AccentBlue;
        }

        private void OnSpdOpenClick(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog { Title = "Chọn file dump SPD (.bin / .thp / .spd)", Filter = "SPD Dump (*.bin;*.thp;*.spd;*.dmp)|*.bin;*.thp;*.spd;*.dmp|Tất cả (*.*)|*.*" })
            {
                if (dlg.ShowDialog() == DialogResult.OK)
                    RenderSpdDecodeResult(SpdAnalyzer.DecodeFile(dlg.FileName));
            }
        }

        private void OnSpdSampleClick(object sender, EventArgs e)
        {
            byte[] sample = SpdAnalyzer.CreateSampleDdr4Spd(true);
            RenderSpdDecodeResult(SpdAnalyzer.DecodeBytes(sample, "Mau_DDR4_3200_16GB_LoiCRC.bin"));
        }

        private void OnSpdFixCrcClick(object sender, EventArgs e)
        {
            if (_currentSpdDump == null || !_currentSpdDump.ValidFile) return;
            int fixedCnt;
            byte[] repaired = SpdAnalyzer.BuildCrcRepairedBytes(_currentSpdDump, out fixedCnt);
            if (repaired == null || fixedCnt == 0)
            {
                MessageBox.Show("Tất cả CRC-16 đã hợp lệ, không cần sửa.", "SPD Lab", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var sfd = new SaveFileDialog
            {
                Title = "Lưu file SPD đã sửa chuẩn CRC-16",
                Filter = "SPD Binary (*.bin)|*.bin",
                FileName = Path.GetFileNameWithoutExtension(_currentSpdDump.FileName) + "_CRC_FIXED.bin"
            })
            {
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    File.WriteAllBytes(sfd.FileName, repaired);
                    RenderSpdDecodeResult(SpdAnalyzer.DecodeFile(sfd.FileName));
                    MessageBox.Show(string.Format("Đã tính lại và sửa chuẩn {0} khối CRC-16!\nFile sạch đã lưu tại:\n{1}\n\nMang file này nạp bằng mạch nạp SPD ngoài (SPD-Reader-Writer / RT809H / CH341A).", fixedCnt, sfd.FileName),
                        "Sửa CRC-16 thành công", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void OnSpdSyncPcbClick(object sender, EventArgs e)
        {
            if (_currentSpdDump == null || !_currentSpdDump.ValidFile) return;
            var mode = _currentSpdDump.SuggestedPcbLayout;
            _cmbLayout.SelectedIndex = mode == RamLayoutMode.X8DualRank ? 0 : (mode == RamLayoutMode.X8SingleRank ? 1 : (mode == RamLayoutMode.X16FourChip ? 2 : 3));
            SwitchWorkspace(1, 0);
        }

        private void OnSpdDiffClick(object sender, EventArgs e)
        {
            using (var d1 = new OpenFileDialog { Title = "Bước 1/2: Chọn file SPD THANH MẪU CÒN SỐNG (.bin)", Filter = "SPD Dump (*.bin;*.thp;*.spd)|*.bin;*.thp;*.spd|Tất cả (*.*)|*.*" })
            {
                if (d1.ShowDialog() != DialogResult.OK) return;
                using (var d2 = new OpenFileDialog { Title = "Bước 2/2: Chọn file SPD THANH LỖI cần đối chiếu (.bin)", Filter = "SPD Dump (*.bin;*.thp;*.spd)|*.bin;*.thp;*.spd|Tất cả (*.*)|*.*" })
                {
                    if (d2.ShowDialog() != DialogResult.OK) return;
                    byte[] b1 = File.ReadAllBytes(d1.FileName);
                    byte[] b2 = File.ReadAllBytes(d2.FileName);
                    RenderSpdDecodeResult(SpdAnalyzer.DecodeBytes(b2, Path.GetFileName(d2.FileName)));
                    var diffs = SpdAnalyzer.DiffSpdBytes(b1, b2);
                    var sb = new System.Text.StringBuilder();
                    sb.AppendFormat("SO SÁNH SPD DIFF: [{0}] vs [{1}]\r\n", Path.GetFileName(d1.FileName), Path.GetFileName(d2.FileName));
                    sb.AppendFormat("Tổng số byte khác nhau: {0} / {1} byte\r\n", diffs.Count, Math.Min(b1.Length, b2.Length));
                    sb.AppendLine("------------------------------------------------------------------");
                    sb.AppendLine("Offset  Mẫu sống -> Thanh lỗi  XOR   Vùng JEDEC");
                    sb.AppendLine("------------------------------------------------------------------");
                    for (int i = 0; i < Math.Min(200, diffs.Count); i++)
                    {
                        var df = diffs[i];
                        sb.AppendFormat("0x{0:X3}     0x{1:X2}   ->   0x{2:X2}    0x{3:X2}  {4}\r\n",
                            df.Offset, df.ExpectedByte, df.ActualByte, df.ExpectedByte ^ df.ActualByte, df.Section);
                    }
                    if (diffs.Count == 0) sb.AppendLine("✓ HAI FILE GIỐNG NHAU HOÀN TOÀN 100% (0 byte lệch).");
                    _txtSpdHex.Text = sb.ToString();
                }
            }
        }

        private Panel BuildThermalMonitorPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 4 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 106f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 68f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 32f));

            var kpiRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 8), Padding = new Padding(0) };
            for (int i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            kpiRow.Controls.Add(CreateStatCard("Nhiệt độ CPU", "--", Theme.AccentAmber, out _lblThermCpu), 0, 0);
            kpiRow.Controls.Add(CreateStatCard("Nhiệt độ RAM", "--", Theme.AccentCyan, out _lblThermRam), 1, 0);
            kpiRow.Controls.Add(CreateStatCard("Vcore / VDIMM", "--", Color.FromArgb(90, 146, 232), out _lblThermVolt), 2, 0);
            kpiRow.Controls.Add(CreateStatCard("Phân loại nhiệt", "Chưa test", Theme.AccentGreen, out _lblThermClass), 3, 0);
            root.Controls.Add(kpiRow, 0, 0);

            var barCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 8), Padding = new Padding(12, 8, 12, 8) };
            var f = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            var btnRead = CreateActionButton("Đọc cảm biến", new Size(126, 34), Theme.AccentBlue);
            btnRead.Click += (s, e) => RefreshThermalSnapshotOnce();
            var btnDemoHeat = CreateActionButton("Mẫu lỗi nhiệt", new Size(126, 34), Color.FromArgb(122, 79, 24));
            btnDemoHeat.Click += (s, e) =>
            {
                _lastThermalSamples = ThermalMonitor.CreateDemoHeatFault();
                _lastThermalAnalysis = ThermalMonitor.Analyze(_lastThermalSamples, "Demo (LibreHardwareMonitor)");
                RenderThermalUi(_lastThermalSamples[_lastThermalSamples.Count - 1], _lastThermalAnalysis);
            };
            var btnAutoSensor = CreateActionButton("Bật cảm biến RAM && VDIMM", new Size(214, 34), Color.FromArgb(31, 99, 73));
            btnAutoSensor.Click += async (s, e) =>
            {
                btnAutoSensor.Enabled = false;
                string msg = await ThermalMonitor.InstallAndEnableSensorEngineAsync(p => SafeUi(() => { _txtThermVerdict.Text = p; }));
                btnAutoSensor.Enabled = true;
                RefreshThermalSnapshotOnce();
                MessageBox.Show(msg, "Cảm biến nhiệt RAM & Điện áp", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            var btnLhm = CreateActionButton("LibreHardwareMonitor", new Size(166, 34), Color.FromArgb(36, 41, 51));
            btnLhm.Click += async (s, e) => { string r = await AutoProvisioner.LaunchOrInstallToolAsync("lhm", p => SafeUi(() => { _txtThermVerdict.Text = p; })); _txtThermVerdict.Text = r; RefreshThermalSnapshotOnce(); };
            f.Controls.AddRange(new Control[] { btnRead, btnAutoSensor, btnDemoHeat, btnLhm });
            barCard.Controls.Add(f);
            root.Controls.Add(barCard, 0, 1);

            var chartCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 8) };
            _thermalChart = new ThermalChartPanel { Dock = DockStyle.Fill };
            chartCard.Controls.Add(_thermalChart);
            root.Controls.Add(chartCard, 0, 2);

            var verdCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 4, 0) };
            var lblV = new Label { Text = "Phân tích tương quan Nhiệt độ ↔ Lỗi (Phân biệt Lỗi do Nóng vs Chip Chết)", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Theme.AccentCyan, Dock = DockStyle.Top, Height = 24 };
            _txtThermVerdict = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.CardBg, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 9.3f), BorderStyle = BorderStyle.None,
                Text = "Nhiệt độ & điện áp được ghi tự động trong suốt quá trình test RAM.\r\n• Nếu lỗi chỉ xuất hiện khi nhiệt tăng cao -> Lỗi do NHIỆT (marginal / tRFC / tản nhiệt).\r\n• Nếu lỗi xuất hiện ngay từ đầu khi RAM còn nguội -> Lỗi CỨNG (hỏng chip/cell vật lý)."
            };
            verdCard.Controls.Add(_txtThermVerdict);
            verdCard.Controls.Add(lblV);
            root.Controls.Add(verdCard, 0, 3);

            return root;
        }

        private void RefreshThermalSnapshotOnce()
        {
            string src;
            var s = ThermalMonitor.ReadOnce(out src);
            var a = new ThermalAnalysis { Source = string.IsNullOrEmpty(src) ? "Không có cảm biến" : src, Classification = "Sẵn sàng", ClassColor = "muted" };
            a.Verdict = string.IsNullOrEmpty(src)
                ? "WMI chưa trả cảm biến nhiệt (laptop/mainboard ẩn ACPI). Hãy mở LibreHardwareMonitor (bật WMI) để đọc nhiệt từng thanh RAM & điện áp Vcore/VDIMM."
                : ("Đang đọc cảm biến từ: " + src + ". Khi bấm Bắt đầu test, biểu đồ nhiệt độ & lỗi sẽ tự động vẽ theo thời gian thực.");
            RenderThermalUi(s, a);
        }

        private void RenderThermalUi(ThermalSample s, ThermalAnalysis a)
        {
            if (s != null)
            {
                _lblThermCpu.Text = double.IsNaN(s.CpuTempC) ? "N/A" : string.Format("{0:0.0} °C", s.CpuTempC);
                _lblThermRam.Text = double.IsNaN(s.RamTempC) ? "N/A" : string.Format("{0:0.0} °C", s.RamTempC);
                string vc = double.IsNaN(s.VcoreV) ? "--" : string.Format("{0:0.00}V", s.VcoreV);
                string vd = double.IsNaN(s.VdimmV) ? "--" : string.Format("{0:0.00}V", s.VdimmV);
                _lblThermVolt.Text = vc + " / " + vd;
            }
            if (a != null)
            {
                _lblThermClass.Text = a.Classification;
                _lblThermClass.ForeColor = a.ClassColor == "ok" ? Theme.AccentGreen : (a.ClassColor == "err" ? Theme.AccentRed : (a.ClassColor == "warn" ? Theme.AccentAmber : Theme.TextMuted));
                _txtThermVerdict.Text = "Nguồn: " + a.Source + Environment.NewLine + a.Verdict;
            }
            _thermalChart.SetSamples(_lastThermalSamples);
        }

        private Panel BuildThermalProbePage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var topCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(16, 12, 16, 12) };
            var topGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var f1 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            _btnProbeStart = CreateActionButton("▶ Bắt đầu dò nhiệt", new Size(156, 36), Color.FromArgb(122, 79, 24));
            _btnProbeStart.Click += OnProbeStartClick;
            _btnProbeStop = CreateActionButton("■ Dừng", new Size(92, 36), Color.FromArgb(158, 42, 43));
            _btnProbeStop.Enabled = false;
            _btnProbeStop.Click += (s, e) => { if (_probeCts != null) _probeCts.Cancel(); };
            _chkGeiger = new CheckBox { Text = "Âm thanh Geiger", AutoSize = true, ForeColor = Theme.TextPrimary, Checked = true, Margin = new Padding(14, 10, 0, 0) };
            f1.Controls.AddRange(new Control[] { _btnProbeStart, _btnProbeStop, _chkGeiger });

            var f2 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            _lblProbeRate = new Label { Text = "0.0 lỗi/giây", Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Theme.AccentGreen, AutoSize = true, Margin = new Padding(0, 6, 28, 0) };
            _lblProbeTotal = new Label { Text = "Tổng: 0", Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = Theme.TextMuted, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            f2.Controls.AddRange(new Control[] { _lblProbeRate, _lblProbeTotal });

            topGrid.Controls.Add(f1, 0, 0);
            topGrid.Controls.Add(f2, 0, 1);
            topCard.Controls.Add(topGrid);
            root.Controls.Add(topCard, 0, 0);

            var chartCard = new RoundedCard { Dock = DockStyle.Fill };
            _probeChart = new LiveBandwidthChart { Dock = DockStyle.Fill, Title = "Lỗi / giây (CLFLUSH Thermal Probe)", Unit = "lỗi/s", LineColor = Theme.AccentRed, EmptyText = "Bấm Bắt đầu dò..." };
            chartCard.Controls.Add(_probeChart);
            root.Controls.Add(chartCard, 0, 1);

            return root;
        }

        private Panel BuildLatencyBenchmarkPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 128f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var benchCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(16, 12, 16, 12) };
            var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, 50f));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var f1 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            _btnRunLatency = CreateActionButton("Đo độ trễ (ns)", new Size(150, 36), Theme.AccentBlue);
            _btnRunLatency.Click += OnLatencyClick;
            _btnRunBench = CreateActionButton("Đo băng thông AVX2", new Size(168, 36), Color.FromArgb(31, 99, 73));
            _btnRunBench.Click += OnBenchmarkClick;
            _lblBenchWrite = new Label { Text = "Write: --", Font = new Font("Consolas", 10.5f, FontStyle.Bold), ForeColor = Theme.AccentCyan, AutoSize = true, Margin = new Padding(14, 9, 14, 0) };
            _lblBenchRead = new Label { Text = "Read: --", Font = new Font("Consolas", 10.5f, FontStyle.Bold), ForeColor = Theme.AccentGreen, AutoSize = true, Margin = new Padding(0, 9, 14, 0) };
            _lblBenchCopy = new Label { Text = "Copy: --", Font = new Font("Consolas", 10.5f, FontStyle.Bold), ForeColor = Theme.AccentAmber, AutoSize = true, Margin = new Padding(0, 9, 0, 0) };
            f1.Controls.AddRange(new Control[] { _btnRunLatency, _btnRunBench, _lblBenchWrite, _lblBenchRead, _lblBenchCopy });

            _lblBenchTheory = new Label { Text = "Lý thuyết SMBIOS: --", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9.5f), ForeColor = Theme.TextMuted };
            g.Controls.Add(f1, 0, 0);
            g.Controls.Add(_lblBenchTheory, 0, 1);
            benchCard.Controls.Add(g);
            root.Controls.Add(benchCard, 0, 0);

            var latCard = new RoundedCard { Dock = DockStyle.Fill };
            _latencyChart = new LatencyLadderChart { Dock = DockStyle.Fill };
            latCard.Controls.Add(_latencyChart);
            root.Controls.Add(latCard, 0, 1);

            return root;
        }

        private Panel BuildIsolationWizardPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 3 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 102f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 134f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var topCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(12, 8, 12, 8), AccentBarColor = Theme.AccentCyan };
            var topGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var rMode = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            rMode.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118f));
            rMode.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var lblM = new Label { Text = "Kiểu tách lỗi:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold) };
            _cmbWizardMode = new DarkComboBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.2f) };
            _cmbWizardMode.Items.AddRange(new object[] {
                "Chế độ 1: Đảo chéo vị trí 2 thanh RAM (Thanh A <-> Thanh B) để phân biệt Thanh vs Khe Mainboard",
                "Chế độ 2: Tháo bớt, cắm LẺ từng thanh vào CÙNG 1 khe chuẩn (Lượt A = Thanh #1, Lượt B = Thanh #2)"
            });
            _cmbWizardMode.SelectedIndex = 0;
            _cmbWizardMode.SelectedIndexChanged += (s, e) => { _wizard.Mode = _cmbWizardMode.SelectedIndex; RenderWizardState(); };
            rMode.Controls.Add(lblM, 0, 0);
            rMode.Controls.Add(_cmbWizardMode, 1, 0);

            var fBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            var btnCapA = CreateActionButton("Ghi Lượt A (Hiện tại)", new Size(160, 34), Theme.AccentBlue);
            btnCapA.Click += (s, e) => CaptureWizardRun(true);
            var btnCapB = CreateActionButton("Ghi Lượt B (Sau đảo)", new Size(160, 34), Color.FromArgb(31, 99, 73));
            btnCapB.Click += (s, e) => CaptureWizardRun(false);
            var btnDemoWiz = CreateActionButton("Mẫu đảo khe", new Size(124, 34), Color.FromArgb(122, 79, 24));
            btnDemoWiz.Click += (s, e) =>
            {
                _wizard.Mode = 0;
                _cmbWizardMode.SelectedIndex = 0;
                _wizard.RunA = new WizardRunSnapshot { Recorded = true, TotalErrors = 14, DominantChannel = 0, LanesSummary = "C1 (Kênh A)", TimestampText = DateTime.Now.AddMinutes(-3).ToString("HH:mm:ss") };
                _wizard.RunB = new WizardRunSnapshot { Recorded = true, TotalErrors = 12, DominantChannel = 1, LanesSummary = "C1 (Kênh B)", TimestampText = DateTime.Now.ToString("HH:mm:ss") };
                RenderWizardState();
            };
            var btnResetWiz = CreateActionButton("Làm lại", new Size(92, 34), Color.FromArgb(36, 41, 51));
            btnResetWiz.Click += (s, e) => { _wizard.Reset(); RenderWizardState(); };
            fBtns.Controls.AddRange(new Control[] { btnCapA, btnCapB, btnDemoWiz, btnResetWiz });

            topGrid.Controls.Add(rMode, 0, 0);
            topGrid.Controls.Add(fBtns, 0, 1);
            topCard.Controls.Add(topGrid);
            root.Controls.Add(topCard, 0, 0);

            var pairRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10) };
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            pairRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            pairRow.Controls.Add(CreateStatCard("Lượt A (cấu hình ban đầu)", "Chưa ghi dữ liệu", Theme.AccentBlue, out _lblWizA), 0, 0);
            pairRow.Controls.Add(CreateStatCard("Lượt B (sau khi đảo khe/thanh)", "Chưa ghi dữ liệu", Theme.AccentCyan, out _lblWizB), 1, 0);
            root.Controls.Add(pairRow, 0, 1);

            var verdCard = new RoundedCard { Dock = DockStyle.Fill, AccentBarColor = Theme.AccentGreen };
            var lblV = new Label { Text = "Kết luận tách lỗi Thanh RAM vs Khe Mainboard", Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Theme.AccentCyan, Dock = DockStyle.Top, Height = 26 };
            _txtWizVerdict = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.CardBg, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 10f), BorderStyle = BorderStyle.None
            };
            verdCard.Controls.Add(_txtWizVerdict);
            verdCard.Controls.Add(lblV);
            root.Controls.Add(verdCard, 0, 2);

            RenderWizardState();
            return root;
        }

        private void CaptureWizardRun(bool isRunA)
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
            var loc = AddressMapper.Locate(_engine.Errors, _sticks, _machine != null ? _machine.CpuName : "");
            var lanes = new List<string>();
            for (int i = 0; i < 8; i++) if (diag.LaneErrorCounts[i] > 0) lanes.Add("C" + (i + 1));
            var snap = new WizardRunSnapshot
            {
                Recorded = true,
                TotalErrors = diag.TotalErrors,
                DominantChannel = (loc != null && loc.Confidence != "Thấp") ? loc.DominantChannel : -1,
                LanesSummary = lanes.Count > 0 ? string.Join(",", lanes) : "0 lane lỗi",
                TimestampText = DateTime.Now.ToString("HH:mm:ss")
            };
            if (isRunA) _wizard.RunA = snap;
            else _wizard.RunB = snap;
            RenderWizardState();
        }

        private void RenderWizardState()
        {
            if (_wizard.RunA.Recorded)
                _lblWizA.Text = string.Format("{0} lỗi • {1} • Ch.{2} ({3})", _wizard.RunA.TotalErrors, _wizard.RunA.LanesSummary,
                    _wizard.RunA.DominantChannel >= 0 ? ((char)('A' + _wizard.RunA.DominantChannel)).ToString() : "?", _wizard.RunA.TimestampText);
            else
                _lblWizA.Text = "Chưa ghi dữ liệu";

            if (_wizard.RunB.Recorded)
                _lblWizB.Text = string.Format("{0} lỗi • {1} • Ch.{2} ({3})", _wizard.RunB.TotalErrors, _wizard.RunB.LanesSummary,
                    _wizard.RunB.DominantChannel >= 0 ? ((char)('A' + _wizard.RunB.DominantChannel)).ToString() : "?", _wizard.RunB.TimestampText);
            else
                _lblWizB.Text = "Chưa ghi dữ liệu";

            _txtWizVerdict.Text = _wizard.Evaluate();
        }

        private Panel BuildWinPeBootPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 1 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var peCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(14, 12, 14, 12), AccentBarColor = Theme.AccentCyan };
            var peGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            peGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            peGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            peGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
            peGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
            peGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _lblPeSummary = new SingleLineLabel
            {
                Text = "Tải file .ISO chuẩn UEFI/Legacy hoặc chọn USB để ghi trực tiếp 1 chạm.",
                Dock = DockStyle.Fill, BackColor = Theme.CardBg, ForeColor = Theme.AccentCyan, Font = new Font("Segoe UI", 9.4f, FontStyle.Bold)
            };

            var usbRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Padding = new Padding(0, 2, 0, 2) };
            usbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50f));
            usbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            usbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72f));
            usbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148f));
            usbRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148f));

            var lblUsb = new Label { Text = "USB:", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            _cmbUsbDisks = new DarkComboBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 8.8f), Margin = new Padding(0, 4, 6, 4) };
            var btnRefUsb = CreateActionButton("Quét", new Size(64, 30), Color.FromArgb(36, 41, 51));
            btnRefUsb.Dock = DockStyle.Fill; btnRefUsb.Margin = new Padding(0, 2, 6, 2); btnRefUsb.Padding = new Padding(2, 0, 2, 0);
            btnRefUsb.Click += (s, e) => RefreshWinPePreflight();

            _btnDownloadIso = CreateActionButton("Tải file .ISO", new Size(140, 30), Theme.AccentBlue);
            _btnDownloadIso.Dock = DockStyle.Fill; _btnDownloadIso.Margin = new Padding(0, 2, 6, 2); _btnDownloadIso.Padding = new Padding(4, 0, 4, 0);
            _btnDownloadIso.Click += OnDownloadWinPeIsoClick;

            _btnFlashUsb = CreateActionButton("Ghi thẳng USB", new Size(140, 30), Color.FromArgb(31, 99, 73));
            _btnFlashUsb.Dock = DockStyle.Fill; _btnFlashUsb.Margin = new Padding(0, 2, 0, 2); _btnFlashUsb.Padding = new Padding(4, 0, 4, 0);
            _btnFlashUsb.Click += OnFlashIsoToUsbClick;

            usbRow.Controls.Add(lblUsb, 0, 0);
            usbRow.Controls.Add(_cmbUsbDisks, 1, 0);
            usbRow.Controls.Add(btnRefUsb, 2, 0);
            usbRow.Controls.Add(_btnDownloadIso, 3, 0);
            usbRow.Controls.Add(_btnFlashUsb, 4, 0);

            var fPe = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
            var btnVerify = CreateActionButton("Kiểm định USB", new Size(106, 30), Color.FromArgb(36, 41, 51));
            btnVerify.Click += OnVerifyWinPeMediaClick;
            var btnSyncUsb = CreateActionButton("Đồng bộ USB", new Size(106, 30), Theme.AccentBlue);
            btnSyncUsb.Click += OnSyncUsbReportsClick;
            var btnMakeKit = CreateActionButton("Dựng từ ADK", new Size(100, 30), Color.FromArgb(36, 41, 51));
            btnMakeKit.Click += OnCreateWinPeKitClick;
            var btnRufus = CreateActionButton("Mở Rufus", new Size(82, 30), Color.FromArgb(36, 41, 51));
            btnRufus.Click += async (s, e) => { string r = await AutoProvisioner.LaunchOrInstallToolAsync("rufus", p => SafeUi(() => { _lblPeSummary.Text = p; _lblPeSummary.ForeColor = Theme.AccentCyan; })); _lblPeSummary.Text = r; };
            var btnMt86 = CreateActionButton("Nạp Memtest86+", new Size(122, 30), Color.FromArgb(122, 79, 24));
            btnMt86.Click += OnInstallMemtest86PlusClick;
            var btnSchedMem = CreateActionButton("Hẹn quét 99.9%", new Size(118, 30), Color.FromArgb(36, 41, 51));
            btnSchedMem.Click += (s, e) =>
            {
                string outMsg;
                bool ok = AweMemoryManager.ScheduleNextBootBareMetalMemDiag(out outMsg);
                MessageBox.Show(outMsg, ok ? "Hẹn quét Bare-Metal 99.9%" : "Không thể đặt lịch", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            };
            foreach (var b in new[] { btnVerify, btnSyncUsb, btnMakeKit, btnRufus, btnMt86, btnSchedMem })
            {
                b.Margin = new Padding(0, 0, 4, 0);
                b.Padding = new Padding(5, 0, 5, 0);
                b.Font = new Font("Segoe UI", 8.7f, FontStyle.Bold);
            }
            fPe.Controls.AddRange(new Control[] { btnVerify, btnSyncUsb, btnMakeKit, btnRufus, btnMt86, btnSchedMem });

            _gridPeChecks = new DataGridView();
            StyleDarkGrid(_gridPeChecks);
            _gridPeChecks.Columns.Add("St", "TT");
            _gridPeChecks.Columns.Add("Item", "Hạng mục WinPE / USB");
            _gridPeChecks.Columns.Add("Detail", "Trạng thái & Chi tiết");
            _gridPeChecks.Columns[0].FillWeight = 7f;
            _gridPeChecks.Columns[1].FillWeight = 31f;
            _gridPeChecks.Columns[2].FillWeight = 62f;

            peGrid.Controls.Add(_lblPeSummary, 0, 0);
            peGrid.Controls.Add(usbRow, 0, 1);
            peGrid.Controls.Add(fPe, 0, 2);
            peGrid.Controls.Add(_gridPeChecks, 0, 3);
            peCard.Controls.Add(peGrid);
            root.Controls.Add(peCard, 0, 0);
            return root;
        }

        private Panel BuildBadMemoryRescuePage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var topCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(12, 10, 12, 8), AccentBarColor = Theme.AccentAmber };
            var f = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            _lblBadMemCount = new Label { Text = "Trang PFN lỗi: 0", Font = new Font("Consolas", 9.4f, FontStyle.Bold), ForeColor = Theme.AccentAmber, AutoSize = true, Margin = new Padding(0, 8, 10, 0) };
            var btnApplyLive = CreateActionButton("Khóa PFN ngay", new Size(126, 34), Color.FromArgb(31, 99, 73));
            btnApplyLive.Click += OnApplyBadMemLiveClick;
            var btnClearLive = CreateActionButton("Mở khóa PFN", new Size(114, 34), Color.FromArgb(148, 42, 43));
            btnClearLive.Click += OnClearBadMemLiveClick;
            var btnSaveBat = CreateActionButton("Xuất script .bat", new Size(116, 34), Theme.AccentBlue);
            btnSaveBat.Click += OnSaveBadMemBat;
            var btnRefreshCur = CreateActionButton("Đọc lại", new Size(88, 34), Color.FromArgb(36, 41, 51));
            btnRefreshCur.Click += (s, e) => { _txtBadMemCurrent.Text = AweMemoryManager.QueryCurrentBadMemoryList(); };
            foreach (var b in new[] { btnApplyLive, btnClearLive, btnSaveBat, btnRefreshCur })
            {
                b.Margin = new Padding(0, 0, 6, 0);
                b.Padding = new Padding(8, 0, 8, 0);
            }
            f.Controls.AddRange(new Control[] { _lblBadMemCount, btnApplyLive, btnClearLive, btnSaveBat, btnRefreshCur });
            topCard.Controls.Add(f);
            root.Controls.Add(topCard, 0, 0);

            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));

            var scriptCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            var lblS = new Label { Text = "Script bcdedit {badmemory} (Cách ly RAM Onboard)", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 24 };
            _txtBadMemScript = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.AccentGreen, Font = new Font("Consolas", 9.2f), BorderStyle = BorderStyle.None };
            scriptCard.Controls.Add(_txtBadMemScript);
            scriptCard.Controls.Add(lblS);
            split.Controls.Add(scriptCard, 0, 0);

            var curCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 0) };
            var lblC = new Label { Text = "Trạng thái {badmemory} hiện tại trên Windows", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 24 };
            _txtBadMemCurrent = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 9.2f), BorderStyle = BorderStyle.None };
            curCard.Controls.Add(_txtBadMemCurrent);
            curCard.Controls.Add(lblC);
            split.Controls.Add(curCard, 1, 0);

            root.Controls.Add(split, 0, 1);
            return root;
        }

        private void OnApplyBadMemLiveClick(object sender, EventArgs e)
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
            if (diag.FaultyPhysicalPages.Count == 0)
            {
                MessageBox.Show("Chưa có trang vật lý PFN lỗi nào (AWE Physical) được ghi nhận trong phiên này.", "Khóa PFN Onboard", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var ans = MessageBox.Show(
                string.Format("XÁC NHẬN KHÓA TRỰC TIẾP {0} TRANG PFN HỎNG VÀO WINDOWS {{badmemory}}?\n\nHệ điều hành sẽ né hoàn toàn các ô nhớ vật lý bị lỗi này sau khi khởi động lại.\n(Có thể bấm 'Mở khóa {{badmemory}}' bất kỳ lúc nào để hoàn tác).", diag.FaultyPhysicalPages.Count),
                "Khóa PFN Onboard 1 chạm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ans != DialogResult.Yes) return;

            string resOut;
            bool ok = AweMemoryManager.ApplyBadMemoryListLive(diag.FaultyPhysicalPages, out resOut);
            _txtBadMemCurrent.Text = resOut;
            MessageBox.Show(resOut, ok ? "Khóa PFN thành công" : "Không thể áp dụng", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private void OnClearBadMemLiveClick(object sender, EventArgs e)
        {
            var ans = MessageBox.Show("Xác nhận xóa toàn bộ danh sách cách ly RAM {badmemory} để khôi phục mặc định Windows?", "Hoàn tác {badmemory}", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (ans != DialogResult.Yes) return;

            string resOut;
            bool ok = AweMemoryManager.ClearBadMemoryListLive(out resOut);
            _txtBadMemCurrent.Text = resOut;
            MessageBox.Show(resOut, ok ? "Đã hoàn tác {badmemory}" : "Lỗi", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private async void RefreshWinPePreflight()
        {
            _lblPeSummary.Text = "[...] Đang quét ổ USB gắn ngoài & kiểm tra môi trường WinPE...";
            _lblPeSummary.ForeColor = Theme.AccentCyan;
            var usbs = await System.Threading.Tasks.Task.Run(() => WinPeBuilder.ListUsbDisks());
            var r = await System.Threading.Tasks.Task.Run(() => WinPeBuilder.RunPreflight());
            if (IsDisposed) return;

            _cmbUsbDisks.Items.Clear();
            if (usbs.Count == 0)
                _cmbUsbDisks.Items.Add("(Chưa cắm USB gắn ngoài — vẫn tải được file .ISO để burn bằng Rufus/Ventoy)");
            else
                foreach (var u in usbs) _cmbUsbDisks.Items.Add(u);
            _cmbUsbDisks.SelectedIndex = 0;

            string localIso = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RamTestPro_WinPE.iso");
            bool hasLocalIso = File.Exists(localIso);
            _lblPeSummary.Text = hasLocalIso
                ? string.Format("Sẵn sàng: RamTestPro_WinPE.iso ({0:0.0} MB) | Dùng Rufus hoặc ghi USB", new FileInfo(localIso).Length / (1024.0 * 1024.0))
                : "Bấm 'Tải file .ISO' hoặc 'Ghi thẳng USB' (hỗ trợ cả máy chưa cài ADK).";
            _lblPeSummary.ForeColor = hasLocalIso ? Theme.AccentGreen : Theme.AccentCyan;
            _gridPeChecks.Rows.Clear();
            if (hasLocalIso)
            {
                int i0 = _gridPeChecks.Rows.Add("OK", "File ISO dựng sẵn trên máy", string.Format("{0} ({1:0.0} MB) — sẵn sàng burn Rufus / ghi USB", localIso, new FileInfo(localIso).Length / (1024.0 * 1024.0)));
                _gridPeChecks.Rows[i0].Cells[0].Style.ForeColor = Theme.AccentGreen;
            }
            foreach (var c in r.Checks)
            {
                string icon = c.Passed ? "OK" : (c.IsOptional ? "INFO" : (c.IsWarningOnly ? "WARN" : "ERR"));
                System.Drawing.Color col = c.Passed ? Theme.AccentGreen : (c.IsOptional ? Theme.AccentCyan : (c.IsWarningOnly ? Theme.AccentAmber : Theme.AccentRed));
                int idx = _gridPeChecks.Rows.Add(icon, c.Name, c.Detail);
                _gridPeChecks.Rows[idx].Cells[0].Style.ForeColor = col;
            }
        }

        private async void OnDownloadWinPeIsoClick(object sender, EventArgs e)
        {
            string destIso = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RamTestPro_WinPE.iso");
            using (var sfd = new SaveFileDialog { Title = "Lưu file RamTestPro_WinPE.iso (dùng cho Rufus / Ventoy / Ghi USB)", Filter = "ISO Image (*.iso)|*.iso", FileName = "RamTestPro_WinPE.iso", InitialDirectory = AppDomain.CurrentDomain.BaseDirectory })
            {
                if (sfd.ShowDialog() != DialogResult.OK) return;
                destIso = sfd.FileName;
            }
            _btnDownloadIso.Enabled = false;
            _btnFlashUsb.Enabled = false;
            try
            {
                await WinPeBuilder.DownloadPrebuiltIsoAsync(destIso, (pct, msg) => SafeUi(() =>
                {
                    _lblPeSummary.Text = msg;
                    _lblPeSummary.ForeColor = Theme.AccentCyan;
                }), CancellationToken.None);
                RefreshWinPePreflight();
                MessageBox.Show("Đã tải xong và xác thực SHA-256 file ISO:\n" + destIso + "\n\nBạn có thể kéo vào Rufus/Ventoy hoặc bấm 'Ghi thẳng USB' ngay trên màn hình này!", "Tải WinPE ISO thành công", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _lblPeSummary.Text = "✗ Lỗi tải ISO: " + ex.Message;
                _lblPeSummary.ForeColor = Theme.AccentRed;
                MessageBox.Show("Không tải được ISO: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _btnDownloadIso.Enabled = true;
                _btnFlashUsb.Enabled = true;
            }
        }

        private async void OnFlashIsoToUsbClick(object sender, EventArgs e)
        {
            var usb = _cmbUsbDisks.SelectedItem as UsbDiskChoice;
            if (usb == null)
            {
                MessageBox.Show("Chưa phát hiện ổ USB gắn ngoài nào! Hãy cắm USB rồi bấm nút Quét lại.", "Chọn USB", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string isoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RamTestPro_WinPE.iso");
            if (!File.Exists(isoPath))
            {
                var pick = MessageBox.Show(
                    "Chưa thấy file 'RamTestPro_WinPE.iso' cùng thư mục.\n\n• Chọn YES để tự động TẢI bản ISO chuẩn từ GitHub Release rồi ghi luôn ra USB.\n• Chọn NO để chọn file .ISO đã có sẵn trên máy.",
                    "Chưa có file ISO", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (pick == DialogResult.Cancel) return;
                if (pick == DialogResult.No)
                {
                    using (var ofd = new OpenFileDialog { Title = "Chọn file RamTestPro_WinPE.iso", Filter = "ISO Image (*.iso)|*.iso" })
                    {
                        if (ofd.ShowDialog() != DialogResult.OK) return;
                        isoPath = ofd.FileName;
                    }
                }
                else
                {
                    _btnDownloadIso.Enabled = false;
                    _btnFlashUsb.Enabled = false;
                    try
                    {
                        await WinPeBuilder.DownloadPrebuiltIsoAsync(isoPath, (pct, msg) => SafeUi(() =>
                        {
                            _lblPeSummary.Text = msg;
                            _lblPeSummary.ForeColor = Theme.AccentCyan;
                        }), CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _btnDownloadIso.Enabled = true; _btnFlashUsb.Enabled = true;
                        MessageBox.Show("Lỗi tải ISO: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                }
            }

            var confirm = MessageBox.Show(
                string.Format("XÁC NHẬN GHI TRỰC TIẾP RA USB:\n\n• Ổ đích: {0}\n• File nguồn: {1}\n• Kiểu phân vùng: {2}\n\n⚠ TOÀN BỘ DỮ LIỆU TRÊN USB NÀY SẼ BỊ XÓA SẠCH!\nTiếp tục?",
                    usb.DisplayText, Path.GetFileName(isoPath), usb.SizeGB > 32.5 ? "2 phân vùng (4GB FAT32 Boot + NTFS Data)" : "1 phân vùng FAT32 Boot UEFI + Legacy"),
                "Xác nhận tạo USB Boot RamTest Pro", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes) { _btnDownloadIso.Enabled = true; _btnFlashUsb.Enabled = true; return; }

            _btnDownloadIso.Enabled = false;
            _btnFlashUsb.Enabled = false;
            try
            {
                string bootRoot = await WinPeBuilder.WriteIsoToUsbAsync(isoPath, usb, line => SafeUi(() =>
                {
                    _lblPeSummary.Text = line.Replace("STEP: ", "⏳ ");
                    _lblPeSummary.ForeColor = Theme.AccentCyan;
                }));
                var ver = WinPeBuilder.VerifyMedia(bootRoot);
                _lblPeSummary.Text = (ver.AllPassed ? "[OK] TẠO USB BOOT THÀNH CÔNG: " : "[WARN] ĐÃ GHI USB (xem kiểm định): ") + bootRoot;
                _lblPeSummary.ForeColor = ver.AllPassed ? Theme.AccentGreen : Theme.AccentAmber;
                _gridPeChecks.Rows.Clear();
                foreach (var c in ver.Checks)
                {
                    int idx = _gridPeChecks.Rows.Add(c.Passed ? "OK" : (c.IsWarningOnly ? "WARN" : "ERR"), c.Name, c.Detail);
                    _gridPeChecks.Rows[idx].Cells[0].Style.ForeColor = c.Passed ? Theme.AccentGreen : (c.IsWarningOnly ? Theme.AccentAmber : Theme.AccentRed);
                }
                MessageBox.Show("Đã tạo xong USB Boot WinPE tại " + bootRoot + "!\nCắm vào máy cần test RAM -> Boot Menu (F12/F11/F8/ESC) -> chọn USB là tự chạy MAX RAM!", "Tạo USB Boot thành công", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _lblPeSummary.Text = "[ERR] Lỗi ghi USB: " + ex.Message;
                _lblPeSummary.ForeColor = Theme.AccentRed;
                MessageBox.Show("Lỗi ghi USB: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnDownloadIso.Enabled = true;
                _btnFlashUsb.Enabled = true;
            }
        }

        private async void OnCreateWinPeKitClick(object sender, EventArgs e)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (_machine == null || !_machine.IsWinPe)
            {
                using (var fbd = new FolderBrowserDialog { Description = "Chọn thư mục xuất bộ tạo USB Boot WinPE RamTest Pro" })
                {
                    fbd.SelectedPath = baseDir;
                    if (fbd.ShowDialog() != DialogResult.OK) return;
                    baseDir = fbd.SelectedPath;
                }
            }
            try
            {
                string outDir = Path.Combine(baseDir, "RamTestPro_WinPE_Kit");
                WinPeBuilder.CreateKit(outDir);
                var pre = WinPeBuilder.RunPreflight();
                if (!pre.ReadyToBuild)
                {
                    _lblPeSummary.Text = "[...] Đang tự động cài Windows ADK Deployment Tools + WinPE Add-on...";
                    _lblPeSummary.ForeColor = Theme.AccentCyan;
                    string adkRes = await AutoProvisioner.EnsureWindowsAdkInstalledAsync(p => SafeUi(() =>
                    {
                        _lblPeSummary.Text = p;
                        _lblPeSummary.ForeColor = Theme.AccentCyan;
                    }));
                    _lblPeSummary.Text = adkRes;
                    pre = WinPeBuilder.RunPreflight();
                }
                RefreshWinPePreflight();
                if (pre.ReadyToBuild)
                {
                    var ans = MessageBox.Show(
                        "Đã chuẩn bị xong bộ dựng WinPE tại:\n" + outDir + "\n\nWindows ADK + WinPE Add-on đã sẵn sàng. Chạy 'Tao_USB_WinPE_RamTestPro.cmd' ngay không?",
                        "Bộ tạo USB Boot WinPE", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (ans == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo(Path.Combine(outDir, "Tao_USB_WinPE_RamTestPro.cmd")) { UseShellExecute = true, WorkingDirectory = outDir });
                    else
                        try { Process.Start("explorer.exe", outDir); } catch { }
                }
                else
                {
                    MessageBox.Show(
                        "Đã xuất bộ tạo USB Boot WinPE tại:\n" + outDir + "\n\nLưu ý: Bạn vẫn có thể bấm 'Tải .ISO (Rufus)' hoặc 'Ghi thẳng USB' trực tiếp mà KHÔNG cần ADK!",
                        "Bộ tạo USB Boot WinPE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    try { Process.Start("explorer.exe", outDir); } catch { }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Lỗi xuất bộ WinPE: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnVerifyWinPeMediaClick(object sender, EventArgs e)
        {
            using (var fbd = new FolderBrowserDialog { Description = "Chọn ổ USB Boot (VD: F:\\) hoặc thư mục WinPE để kiểm định" })
            {
                if (fbd.ShowDialog() != DialogResult.OK) return;
                var rep = WinPeBuilder.VerifyMedia(fbd.SelectedPath);
                _lblPeSummary.Text = (rep.AllPassed ? "[OK] KIỂM ĐỊNH ĐẠT: " : "[ERR] KIỂM ĐỊNH CHƯA ĐẠT: ") + rep.TargetPath;
                _lblPeSummary.ForeColor = rep.AllPassed ? Theme.AccentGreen : Theme.AccentRed;
                _gridPeChecks.Rows.Clear();
                foreach (var c in rep.Checks)
                {
                    int idx = _gridPeChecks.Rows.Add(c.Passed ? "OK" : (c.IsWarningOnly ? "WARN" : "ERR"), c.Name, c.Detail);
                    _gridPeChecks.Rows[idx].Cells[0].Style.ForeColor = c.Passed ? Theme.AccentGreen : (c.IsWarningOnly ? Theme.AccentAmber : Theme.AccentRed);
                }
            }
        }

        private async void OnSyncUsbReportsClick(object sender, EventArgs e)
        {
            var btn = sender as Button;
            if (btn != null) btn.Enabled = false;
            try
            {
                int up = 0, fail = 0;
                List<string> urls = null;
                await System.Threading.Tasks.Task.Run(() => { urls = DiagnosticsReporter.SyncUsbPendingReports(out up, out fail); });
                if (up == 0 && fail == 0)
                {
                    MessageBox.Show("Không tìm thấy báo cáo WinPE đang chờ đồng bộ (pending_reports.jsonl) trên các ổ USB gắn vào máy.", "Đồng bộ USB → Web", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    string detail = string.Format("Đã đồng bộ thành công {0} báo cáo WinPE lên Cloudflare Web Hub (thất bại: {1}).", up, fail);
                    if (urls != null && urls.Count > 0) detail += "\n\nLink vừa tạo:\n" + string.Join("\n", urls);
                    MessageBox.Show(detail, "Đồng bộ USB → Web", MessageBoxButtons.OK, fail == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (btn != null) btn.Enabled = true;
            }
        }

        private Panel BuildHardwarePage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

            var stickCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
            var lblSticks = new Label { Text = "SMBIOS Type 17 (Thanh RAM && XMP/JEDEC)", Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _gridSticks = new DataGridView();
            StyleDarkGrid(_gridSticks);
            _gridSticks.Columns.Add("Slot", "Khe");
            _gridSticks.Columns.Add("Cap", "Dung lượng");
            _gridSticks.Columns.Add("Type", "Loại / Rank");
            _gridSticks.Columns.Add("Speed", "Tốc độ");
            _gridSticks.Columns.Add("Mfg", "Hãng / Mã");
            _gridSticks.Columns.Add("Serial", "Serial BH");
            _gridSticks.Columns.Add("Volt", "Áp / ECC");
            _lblSpdStatus = new Label
            {
                Text = "Đang kiểm tra SPD / SMBIOS...",
                Font = new Font("Segoe UI", 9.0f, FontStyle.Bold),
                ForeColor = Theme.AccentGreen,
                Dock = DockStyle.Bottom,
                Height = 30,
                TextAlign = ContentAlignment.MiddleLeft
            };
            stickCard.Controls.Add(_gridSticks);
            stickCard.Controls.Add(lblSticks);
            stickCard.Controls.Add(_lblSpdStatus);
            root.Controls.Add(stickCard, 0, 0);

            var botSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            botSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
            botSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));

            var wheaCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            var wheaHeader = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 2, RowCount = 1 };
            wheaHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            wheaHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var lblWhea = new Label { Text = "WHEA-Logger / ECC (24 giờ)", Font = new Font("Segoe UI", 9.6f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            var btnCheckWhea = CreateActionButton("Quét lại", new Size(84, 28), Color.FromArgb(36, 41, 51));
            btnCheckWhea.Margin = new Padding(6, 2, 0, 2);
            btnCheckWhea.Padding = new Padding(8, 0, 8, 0);
            btnCheckWhea.Click += (s, e) => RefreshWhea24h();
            wheaHeader.Controls.Add(lblWhea, 0, 0);
            wheaHeader.Controls.Add(btnCheckWhea, 1, 0);
            _txtWhea = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 9.0f), BorderStyle = BorderStyle.None };
            wheaCard.Controls.Add(_txtWhea);
            wheaCard.Controls.Add(wheaHeader);
            botSplit.Controls.Add(wheaCard, 0, 0);

            var bsodCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 0), AccentBarColor = Theme.AccentAmber };
            var bsodHead = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 3, RowCount = 1 };
            bsodHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bsodHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bsodHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _lblBsodSummary = new Label { Text = "BSOD Minidump (30 ngày)", Font = new Font("Segoe UI", 9.4f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            var btnDemoBsod = CreateActionButton("Mẫu 0x1A", new Size(84, 28), Color.FromArgb(122, 79, 24));
            btnDemoBsod.Margin = new Padding(6, 2, 0, 2);
            btnDemoBsod.Padding = new Padding(8, 0, 8, 0);
            btnDemoBsod.Click += (s, e) =>
            {
                byte[] fake = MinidumpAnalyzer.CreateSyntheticKernelDump64(0x1A, 0x41792UL);
                var ent = MinidumpAnalyzer.ParseRawDumpHeaderBytes(fake, "Mini_Demo_0x1A.dmp", DateTime.Now.AddHours(-2));
                var demoRep = new BsodHistoryReport { ScannedDays = 30, MinidumpFilesFound = 1, RamRelatedCount = 1, Summary = "[MẪU] Phát hiện 1 BSOD 0x0000001A (MEMORY_MANAGEMENT) nghi RAM." };
                if (ent != null) demoRep.Entries.Add(ent);
                RenderBsodReport(demoRep);
            };
            var btnScanBsod = CreateActionButton("Quét lại", new Size(76, 28), Color.FromArgb(36, 41, 51));
            btnScanBsod.Margin = new Padding(6, 2, 0, 2);
            btnScanBsod.Padding = new Padding(8, 0, 8, 0);
            btnScanBsod.Click += (s, e) => RefreshBsodScan();
            bsodHead.Controls.Add(_lblBsodSummary, 0, 0);
            bsodHead.Controls.Add(btnDemoBsod, 1, 0);
            bsodHead.Controls.Add(btnScanBsod, 2, 0);
            _txtBsodHistory = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, Font = new Font("Consolas", 8.9f), BorderStyle = BorderStyle.None };
            bsodCard.Controls.Add(_txtBsodHistory);
            bsodCard.Controls.Add(bsodHead);
            botSplit.Controls.Add(bsodCard, 1, 0);

            root.Controls.Add(botSplit, 0, 1);
            return root;
        }

        private async void RefreshBsodScan()
        {
            var rep = await System.Threading.Tasks.Task.Run(() => MinidumpAnalyzer.ScanSystem(30));
            if (IsDisposed) return;
            _bsodReport = rep;
            RenderBsodReport(rep);
        }

        private void RenderBsodReport(BsodHistoryReport rep)
        {
            if (rep == null || _lblBsodSummary == null || _txtBsodHistory == null) return;
            _lblBsodSummary.Text = rep.RamRelatedCount > 0
                ? string.Format("BSOD 30 ngày: {0} sự cố ({1} nghi RAM!)", rep.Entries.Count, rep.RamRelatedCount)
                : string.Format("BSOD Minidump 30 ngày: {0} sự cố", rep.Entries.Count);
            _lblBsodSummary.ForeColor = rep.RamRelatedCount > 0 ? Theme.AccentRed : (rep.Entries.Count > 0 ? Theme.AccentAmber : Theme.AccentGreen);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(rep.Summary);
            if (rep.Entries != null && rep.Entries.Count > 0)
            {
                sb.AppendLine("----------------------------------------------------------------");
                foreach (var be in rep.Entries)
                {
                    sb.AppendFormat("[{0:dd/MM HH:mm}] {1} ({2}) | Nghi RAM: {3} | {4}\r\n  -> {5}\r\n",
                        be.Time, be.CodeHex, be.Name, be.IsRamLikely ? "CAO" : "Thấp", be.Source, be.Hint);
                }
            }
            _txtBsodHistory.Text = sb.ToString();
        }

        private Panel BuildLogsPage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 45f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 55f));

            var logCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
            var lblLog = new Label { Text = "Nhật ký", Font = new Font("Segoe UI", 10.2f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _txtLog = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.SidebarBg, ForeColor = Color.FromArgb(203, 213, 225), Font = new Font("Consolas", 9.5f), BorderStyle = BorderStyle.None };
            logCard.Controls.Add(_txtLog);
            logCard.Controls.Add(lblLog);
            root.Controls.Add(logCard, 0, 0);

            var errCard = new RoundedCard { Dock = DockStyle.Fill };
            var lblErr = new Label { Text = "Danh sách lỗi", Font = new Font("Segoe UI", 10.2f, FontStyle.Bold), ForeColor = Theme.TextPrimary, Dock = DockStyle.Top, Height = 26 };
            _gridErrors = new DataGridView();
            StyleDarkGrid(_gridErrors);
            _gridErrors.Columns.Add("Time", "Giờ");
            _gridErrors.Columns.Add("Pattern", "Bài test");
            _gridErrors.Columns.Add("VAddr", "Địa chỉ ảo");
            _gridErrors.Columns.Add("PAddr", "Vật lý (AWE)");
            _gridErrors.Columns.Add("Coord", "Kênh / Rank / Row");
            _gridErrors.Columns.Add("Xor", "XOR");
            _gridErrors.Columns.Add("Flip", "Lật bit");
            _gridErrors.Columns.Add("Bits", "Bit");
            _gridErrors.Columns.Add("Lane", "Chip");
            errCard.Controls.Add(_gridErrors);
            errCard.Controls.Add(lblErr);
            root.Controls.Add(errCard, 0, 1);

            return root;
        }

        private RoundedCard CreateStatCard(string title, string value, Color accent, out Label valueLabel)
        {
            var card = new RoundedCard
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(3, 2, 3, 2),
                Padding = new Padding(12, 8, 10, 8),
                FillColor = Theme.SidebarBg,
                BorderColor = Color.FromArgb(44, 49, 59),
                AccentBarColor = accent
            };
            var g = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            g.RowStyles.Add(new RowStyle(SizeType.Absolute, 20f));
            g.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            var lblT = new Label { Text = title, Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8.4f, FontStyle.Regular), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            valueLabel = new Label { Text = value, Dock = DockStyle.Fill, ForeColor = accent, Font = new Font("Consolas", 15.0f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            g.Controls.Add(lblT, 0, 0);
            g.Controls.Add(valueLabel, 0, 1);
            card.Controls.Add(g);
            return card;
        }

        private Button CreateActionButton(string text, Size size, Color bg)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = size,
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 6, 0),
                BackColor = bg,
                ForeColor = Theme.TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Color.FromArgb(62, 69, 82);
            return btn;
        }

        private void LoadHardwareInfo()
        {
            _machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            _lblMemSummary.Text = string.Format("RAM {0:0.##} GB | Trống {1:0.##} GB ({2}% dùng)", mem.TotalGB, mem.AvailableGB, mem.MemoryLoadPercent);
            _lblMaxRamInfo.Text = string.Format("MAX 100% RAM trống (~{0} MB) | {1} luồng CPU | 23 bài kiểm tra",
                mem.AvailableMB > 384 ? mem.AvailableMB - 384 : mem.AvailableMB, _machine.LogicalProcessors);

            string nativeTag = NativeMemoryOps.HasAvx2 ? "AVX2" : (NativeMemoryOps.IsNativeAvailable ? "MOVNTI" : "Managed");
            string gpuTag = GpuSharedRamStressor.Probe().HasOpenClGpu ? "iGPU DMA" : "WC DMA";
            string aweTag = AweMemoryManager.HasLockMemoryPrivilege ? "AWE Physical" : "AWE (Restart 1x)";
            string pwrTag = _machine.IsOnBattery ? ("PIN " + _machine.BatteryPercent + "% (Cắm sạc)") : (_machine.IsWinPe ? "WinPE" : "AC | Admin");
            _lblStatusBadges.Text = string.Format("{0} | {1} | {2} | {3}", nativeTag, gpuTag, aweTag, pwrTag);
            _lblStatusBadges.ForeColor = _machine.IsOnBattery ? Theme.AccentAmber : Theme.AccentCyan;

            _sticks = HardwareInfo.GetSmbiosRamSticks();
            _gridSticks.Rows.Clear();
            int maxSpeed = 0;
            bool anyDdr5 = false, anyOnboard = false, any2R = false;
            var serials = new List<string>();
            foreach (var s in _sticks)
            {
                if (s.SpeedMHz > maxSpeed) maxSpeed = s.SpeedMHz;
                if ((s.MemoryType ?? "").Contains("DDR5")) anyDdr5 = true;
                if (s.IsSolderedOnboard) anyOnboard = true;
                if (s.RankCount >= 2) any2R = true;
                if (s.ConfiguredVoltageMv > 0 && double.IsNaN(ThermalMonitor.FallbackBiosVdimmV))
                    ThermalMonitor.FallbackBiosVdimmV = s.ConfiguredVoltageMv / 1000.0;
                if (!string.IsNullOrEmpty(s.SerialNumber)) serials.Add(s.SerialNumber);

                string rankTxt = s.RankCount > 0 ? (s.MemoryType + " (" + s.RankCount + "R)") : s.MemoryType;
                string mfgPart = (s.Manufacturer + " " + s.PartNumber).Trim();
                string voltEcc = (s.ConfiguredVoltageMv > 0 ? string.Format("{0:0.00}V", s.ConfiguredVoltageMv / 1000.0) : "--") + (s.HasEcc ? " · ECC" : "");
                _gridSticks.Rows.Add(s.DeviceLocator, s.CapacityMB + " MB", rankTxt, s.SpeedMHz + " MT/s", mfgPart, string.IsNullOrEmpty(s.SerialNumber) ? "--" : s.SerialNumber, voltEcc);
            }
            if (_cmbLayout != null)
            {
                if (anyOnboard) _cmbLayout.SelectedIndex = 2;
                else if (anyDdr5) _cmbLayout.SelectedIndex = 3;
                else _cmbLayout.SelectedIndex = any2R ? 0 : 1;
            }
            if (maxSpeed > 0)
            {
                int ch = _sticks.Count >= 2 ? 2 : 1;
                double theory = (maxSpeed * 8.0 * ch) / 1000.0;
                _lblBenchTheory.Text = string.Format("Lý thuyết SMBIOS ({0} MT/s × {1} kênh): ~{2:0.0} GB/s", maxSpeed, ch, theory);
            }
            var spdWarns = HardwareInfo.CheckSmbiosSpdIntegrity(mem, _sticks);
            string memDiagHist = HardwareInfo.CheckWindowsMemoryDiagnosticHistory(90);
            if (spdWarns.Count == 0)
            {
                _lblSpdStatus.Text = "[OK] SPD / Firmware RAM bình thường" + (string.IsNullOrEmpty(memDiagHist) ? "." : (" | " + memDiagHist));
                _lblSpdStatus.ForeColor = Theme.AccentGreen;
            }
            else
            {
                _lblSpdStatus.Text = "[WARN] Cảnh báo SPD/FW: " + string.Join(" | ", spdWarns);
                _lblSpdStatus.ForeColor = Theme.AccentAmber;
            }
            RefreshWhea24h();
            CheckSerialHistoryAsync(serials);
        }

        private async void CheckSerialHistoryAsync(List<string> serials)
        {
            if (serials == null || serials.Count == 0 || (_machine != null && _machine.IsWinPe)) return;
            var matches = await DiagnosticsReporter.QuerySerialHistoryAsync(serials);
            if (IsDisposed || matches == null || matches.Count == 0) return;
            var latest = matches[0];
            _txtLog.AppendText(string.Format("[LỊCH SỬ SERIAL BH] Serial {0} từng kiểm tra ở {1} (Phiếu {2} | {3} lỗi | Chip {4}).{5}",
                latest.Serial, latest.Model, latest.ShareCode, latest.TotalErrors, string.IsNullOrEmpty(latest.BadChips) ? "OK" : latest.BadChips, Environment.NewLine));
            _lblSpdStatus.Text = string.Format("[Serial] {0} từng test: Phiếu {1} ({2} lỗi{3})",
                latest.Serial, latest.ShareCode, latest.TotalErrors, string.IsNullOrEmpty(latest.BadChips) ? "" : (" | " + latest.BadChips));
            _lblSpdStatus.ForeColor = latest.TotalErrors > 0 ? Theme.AccentRed : Theme.AccentCyan;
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
                string coordTxt = "--";
                if (err.HasPhysicalAddress)
                {
                    bool ddr5 = _sticks != null && _sticks.Exists(st => (st.MemoryType ?? "").ToUpperInvariant().Contains("DDR5"));
                    var c = AddressMapper.Decode(err.PhysicalAddress, AddressMapper.DetectFamily(_machine != null ? _machine.CpuName : ""), ddr5);
                    coordTxt = c.ShortText;
                }
                _gridErrors.Rows.Add(
                    err.Timestamp.ToString("HH:mm:ss"),
                    err.PatternName,
                    string.Format("0x{0:X16}", err.VirtualAddress),
                    err.HasPhysicalAddress ? string.Format("0x{0:X12}", err.PhysicalAddress) : "N/A",
                    coordTxt,
                    string.Format("0x{0:X16}", err.XorMask),
                    err.FlipDirection,
                    err.FaultyBitsText,
                    err.FaultyLanesText
                );
                UpdateVisualDiagnostics(true);
            });

            _thermalMonitor.OnSample += smp => SafeUi(() =>
            {
                _lastThermalSamples = _thermalMonitor.Snapshot();
                _lastThermalAnalysis = ThermalMonitor.Analyze(_lastThermalSamples, _thermalMonitor.SourceName);
                RenderThermalUi(smp, _lastThermalAnalysis);
            });
        }

        private void UpdateVisualDiagnostics(bool testing)
        {
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
            _lastDimmLocate = AddressMapper.Locate(_engine.Errors, _sticks, _machine != null ? _machine.CpuName : "");
            diag.DecisionTreeSteps = FaultDecisionTreeBuilder.Build(diag, _lastWhea, _sticks, _lastDimmLocate, _lastThermalAnalysis, diag.AddressLineCheck, diag.XmpCheck, _bsodReport);
            _pcbPanel.UpdateLanes(diag.LaneErrorCounts, testing, _sticks.Count > 1);
            _bitMatrix.SetMask(diag.CombinedXorMask);

            var lines = new List<string> { diag.Verdict };
            if (_lastDimmLocate != null && _lastDimmLocate.ErrorsWithPhysical > 0)
            {
                lines.Add(string.Format("[Giải mã Kênh/Rank/Row · {0}] {1}", _lastDimmLocate.Confidence, _lastDimmLocate.Verdict));
                lines.Add(string.Format("  • Hồ sơ IMC: {0}  |  Kênh A: {1} · Kênh B: {2}  |  Rank 0: {3} · Rank 1: {4}",
                    _lastDimmLocate.ProfileName, _lastDimmLocate.ChannelCounts[0], _lastDimmLocate.ChannelCounts[1],
                    _lastDimmLocate.RankCounts[0], _lastDimmLocate.RankCounts[1]));
            }
            lines.AddRange(diag.Details);
            if (diag.Recommendations.Count > 0)
            {
                lines.Add("");
                lines.AddRange(diag.Recommendations);
            }
            _txtDiagSummary.Text = string.Join(Environment.NewLine, lines);

            if (_txtDecisionTree != null)
            {
                var treeLines = new List<string>();
                treeLines.Add(diag.Verdict);
                if (diag.AddressLineCheck != null && diag.AddressLineCheck.IsSuspect)
                    treeLines.Add(diag.AddressLineCheck.Summary);
                if (diag.XmpCheck != null && diag.XmpCheck.IsOverclocked)
                    treeLines.Add(diag.XmpCheck.Summary);
                if (diag.DecisionTreeSteps != null && diag.DecisionTreeSteps.Count > 0)
                {
                    treeLines.Add("");
                    treeLines.AddRange(diag.DecisionTreeSteps);
                }
                _txtDecisionTree.Text = string.Join(Environment.NewLine, treeLines);
            }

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
            _lastCloudReport = null;
            _lastRunStopped = false;
            var memNow = HardwareInfo.GetMemoryStatus();
            _lastTestedMB = memNow.AvailableMB > 384 ? memNow.AvailableMB - 384 : memNow.AvailableMB;
            int threads = Math.Max(1, Environment.ProcessorCount);

            int sel = _cmbLoopMode.SelectedIndex;
            TestMode mode = sel == 0 ? TestMode.Extreme : (sel == 1 ? TestMode.ColdToHotSoak : TestMode.Deep);
            int passes = sel == 0 ? 0 : ((sel == 1 || sel == 2) ? 1 : (sel == 3 ? 4 : (sel == 4 ? 8 : 16)));

            _cts = new CancellationTokenSource();
            _engine.EnableSoundAlerts = _chkSoundAlert == null || _chkSoundAlert.Checked;
            _engine.EarlyStopErrorLimit = (_chkEarlyStop != null && _chkEarlyStop.Checked) ? 64 : 0;
            string caseId = _txtCaseId != null ? _txtCaseId.Text.Trim() : "";
            _lastThermalSamples = new List<ThermalSample>();
            _thermalMonitor.Start(() => _engine.Errors.Count, 2000);
            try
            {
                // totalMB = 0 purges Windows Standby Cache & claims MAX 100% free physical RAM!
                await _engine.RunTestAsync(0, threads, passes, mode, true, _cts.Token, caseId);
                _lastTestedMB = _engine.LastActualTestedMB;
                _lblMaxRamInfo.Text = string.Format("Đã quét {0} MB ({1:0.0}% tổng RAM{2}) | {3} luồng CPU",
                    _engine.LastActualTestedMB, _engine.LastCoveragePercent,
                    _engine.LastReclaimedMB > 0 ? (", thu hồi +" + _engine.LastReclaimedMB + " MB") : "",
                    threads);

                if (!_cts.IsCancellationRequested)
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

                _lastWhea = _machine.IsWinPe ? new WheaErrorSummary() : HardwareInfo.CheckWheaErrorsSince(_testStartTime);
                _lastRunStopped = _cts.IsCancellationRequested;
                _lblPhase.Text = _lastRunStopped ? "Đã dừng" : "Hoàn tất";
                UpdateVisualDiagnostics(false);
                var finalDiag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
                FlightRecorder.AppendHistory(caseId, _lastTestedMB, _engine.LastCoveragePercent, finalDiag, _lastWhea);
                DiagnosticsReporter.ReportRamDiagnosisAsync(finalDiag, _lastWhea, _engine.LastRunUsedAwe);

                // Auto-export full HTML + BadMemoryList directly to USB when running in WinPE or --out specified!
                if (_winPeAuto || (_machine != null && _machine.IsWinPe) || !string.IsNullOrEmpty(_winPeOutDir))
                {
                    try
                    {
                        string saveDir = !string.IsNullOrEmpty(_winPeOutDir) ? _winPeOutDir : AppDomain.CurrentDomain.BaseDirectory;
                        Directory.CreateDirectory(saveDir);
                        var memSave = HardwareInfo.GetMemoryStatus();
                        string autoHtml = RamTestEngine.ExportHtmlReport(
                            saveDir, _machine, memSave, _sticks, finalDiag, _lastWhea,
                            _engine.Errors, _engine.PatternResults, _engine.LastBenchmark, _engine.LastLatencyLadder,
                            _lastTestedMB, _lastElapsed, _engine.LastAverageSpeedMBps, _engine.LastRunUsedAwe,
                            caseId, _engine.LastReclaimedMB, _previousRun, _currentSpdDump,
                            _lastDimmLocate, _lastThermalAnalysis, _lastThermalSamples, _bsodReport);
                        _txtLog.AppendText("[WinPE Auto-Save] Đã tự lưu báo cáo HTML ra USB: " + autoHtml + Environment.NewLine);
                        if (finalDiag.FaultyPhysicalPages.Count > 0)
                        {
                            string bat = Path.Combine(saveDir, "CachLy_RAM_Hong.bat");
                            File.WriteAllText(bat, AweMemoryManager.BuildBadMemoryScript(finalDiag.FaultyPhysicalPages));
                            _txtLog.AppendText("[WinPE Auto-Save] Đã tự lưu script cách ly PFN: " + bat + Environment.NewLine);
                        }
                    }
                    catch (Exception exSave)
                    {
                        _txtLog.AppendText("[WinPE Auto-Save] Lỗi ghi USB: " + exSave.Message + Environment.NewLine);
                    }
                }

                // Auto-upload EVERY test session to Cloudflare Web Hub (queued offline onto USB if no network)
                var reportCtx = BuildCurrentReportContext(finalDiag);
                _lastCloudReport = await DiagnosticsReporter.UploadFullReportAsync(reportCtx, true);
                if (_lastCloudReport != null && _lastCloudReport.Success)
                {
                    if (_qrPanel != null) _qrPanel.SetUrl(_lastCloudReport.Url, _lastCloudReport.Code);
                    _txtLog.AppendText(string.Format("[Cloudflare] Đã đồng bộ báo cáo lên Web: {0} ({1})" + Environment.NewLine, _lastCloudReport.Url, _lastCloudReport.Code));
                }
                DiagnosticsReporter.FlushOfflineQueueAsync();
            }
            catch (Exception ex)
            {
                DiagnosticsReporter.ReportAsync("engine_error", "Test error: " + ex.Message);
                MessageBox.Show("Lỗi khi chạy kiểm tra: " + ex.Message, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _thermalMonitor.Stop();
                _lastThermalSamples = _thermalMonitor.Snapshot();
                _lastThermalAnalysis = ThermalMonitor.Analyze(_lastThermalSamples, _thermalMonitor.SourceName);
                if (_lastThermalSamples.Count > 0)
                    RenderThermalUi(_lastThermalSamples[_lastThermalSamples.Count - 1], _lastThermalAnalysis);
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
                string.Format("Đã có phiên bản mới {0} (hiện tại v{1}).\nTự động tải và cập nhật ngay?", rel.TagName, Updater.CurrentVersion),
                "Cập nhật RamTest Pro",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (ans == DialogResult.Yes)
            {
                _lblPhase.Text = "Đang tải " + rel.TagName + "...";
                string err = await Updater.DownloadAndApplyUpdateAsync(rel);
                if (err != null)
                    MessageBox.Show("Cập nhật thất bại: " + err, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else
                    Application.Exit();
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
                _btnRunLatency.Text = "Đo độ trễ (ns)";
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
                _btnRunBench.Text = "Đo băng thông AVX2";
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

        private string SelectedRepairStateKey()
        {
            string[] keys = { "open", "chip_replaced", "pfn_locked", "spd_flashed", "cleaned_xmp", "warranty_done" };
            int idx = _cmbRepairState != null ? _cmbRepairState.SelectedIndex : 0;
            return (idx >= 0 && idx < keys.Length) ? keys[idx] : "open";
        }

        private async void OnSaveRepairMetaClick(object sender, EventArgs e)
        {
            if (_lastCloudReport == null || !_lastCloudReport.Success || string.IsNullOrEmpty(_lastCloudReport.EditToken))
            {
                MessageBox.Show("Hãy bấm 'Gửi phiếu Web & QR' trước để tạo mã phiếu, sau đó lưu trạng thái sửa chữa.", "Lưu trạng thái phiếu", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _btnSaveRepairMeta.Enabled = false;
            bool ok = await DiagnosticsReporter.UpdateReportMetaAsync(_lastCloudReport.Code, _lastCloudReport.EditToken, SelectedRepairStateKey(), _txtTechNote.Text.Trim());
            _btnSaveRepairMeta.Enabled = true;
            MessageBox.Show(ok ? ("✓ Đã cập nhật trạng thái lên Phiếu " + _lastCloudReport.Code + "!") : "Không cập nhật được trạng thái.", "Phiếu Kỹ Thuật Viên", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private async void OnInstallMemtest86PlusClick(object sender, EventArgs e)
        {
            var usb = _cmbUsbDisks.SelectedItem as UsbDiskChoice;
            if (usb == null || string.IsNullOrEmpty(usb.DriveLetter))
            {
                MessageBox.Show("Hãy chọn ổ USB đã định dạng (có ký tự ổ đĩa) từ danh sách USB trước!", "Nhúng Memtest86+ UEFI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string root = usb.DriveLetter.Split(',')[0].Trim().TrimEnd(':') + @":\";
            _lblPeSummary.Text = "⏳ Đang tải & nhúng Memtest86+ v7 UEFI (99.9% RAM) vào " + root + "...";
            try
            {
                string msg = await WinPeBuilder.InstallMemtest86PlusUefiToUsbAsync(root, st => SafeUi(() => { _lblPeSummary.Text = st; }));
                _lblPeSummary.Text = msg;
                _lblPeSummary.ForeColor = Theme.AccentGreen;
                MessageBox.Show(msg, "Memtest86+ UEFI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _lblPeSummary.Text = "✗ Lỗi tải Memtest86+: " + ex.Message;
                _lblPeSummary.ForeColor = Theme.AccentRed;
                MessageBox.Show("Không tải được Memtest86+: " + ex.Message, "Memtest86+ UEFI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private FullReportContext BuildCurrentReportContext(FaultDiagnosis diag)
        {
            var mem = HardwareInfo.GetMemoryStatus();
            string runSt = diag.TotalErrors > 0 ? "FAIL" : ((_lastWhea != null && _lastWhea.TotalEvents > 0) ? "WHEA" : (_lastRunStopped ? "STOPPED" : "PASS"));
            return new FullReportContext
            {
                CaseId = _txtCaseId != null ? _txtCaseId.Text.Trim() : "",
                RunStatus = runSt,
                ModeName = _cmbLoopMode != null && _cmbLoopMode.SelectedItem != null ? _cmbLoopMode.SelectedItem.ToString() : "MAX 100%",
                Machine = _machine,
                Memory = mem,
                Sticks = _sticks,
                Diagnosis = diag,
                Whea = _lastWhea,
                Errors = _engine.Errors,
                Patterns = _engine.PatternResults,
                Benchmark = _engine.LastBenchmark,
                Latency = _engine.LastLatencyLadder,
                TestedMB = _lastTestedMB,
                CoveragePct = _engine.LastCoveragePercent,
                ReclaimedMB = _engine.LastReclaimedMB,
                AvgSpeedMBps = _engine.LastAverageSpeedMBps,
                DurationSeconds = _lastElapsed.TotalSeconds,
                UsedAwe = _engine.LastRunUsedAwe,
                SpdDump = _currentSpdDump,
                DimmLocate = _lastDimmLocate,
                ThermalSummary = _lastThermalAnalysis,
                ThermalSamples = _lastThermalSamples,
                BsodReport = _bsodReport,
                GpuStress = _engine.LastGpuStress,
                RepairState = SelectedRepairStateKey(),
                TechNote = _txtTechNote != null ? _txtTechNote.Text.Trim() : ""
            };
        }

        private async void OnShareClick(object sender, EventArgs e)
        {
            _btnShare.Enabled = false;
            _btnShare.Text = "Đang gửi...";
            try
            {
                var diag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
                var res = (_lastCloudReport != null && _lastCloudReport.Success)
                    ? _lastCloudReport
                    : await DiagnosticsReporter.UploadFullReportAsync(BuildCurrentReportContext(diag), true);
                _lastCloudReport = res;

                if (!res.Success)
                {
                    MessageBox.Show("Chưa gửi được lúc này (đã tự lưu hàng đợi gửi bù khi có mạng): " + res.Error, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (_qrPanel != null) _qrPanel.SetUrl(res.Url, res.Code);
                string techUrl = string.IsNullOrEmpty(res.EditToken) ? res.Url : (res.Url + "#k=" + res.EditToken);
                try { Clipboard.SetText(res.Url); } catch { }
                MessageBox.Show(
                    string.Format("Đã tạo & lưu báo cáo đầy đủ lên Web (đã copy sẵn link & tạo mã QR):\n\nMã tra cứu: {0}\nLink: {1}", res.Code, res.Url),
                    "Báo cáo trực tuyến RamTest Pro",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                try { Process.Start(techUrl); } catch { }
            }
            finally
            {
                _btnShare.Enabled = true;
                _btnShare.Text = "Gửi phiếu Web && QR";
            }
        }

        private void OnExportClick(object sender, EventArgs e)
        {
            var mem = HardwareInfo.GetMemoryStatus();
            var diag = _engine.AnalyzeErrors(_lastWhea, _sticks, _currentSpdDump, _lastDimmLocate, _lastThermalAnalysis, _bsodReport);
            string dir = !string.IsNullOrEmpty(_winPeOutDir) ? _winPeOutDir : AppDomain.CurrentDomain.BaseDirectory;
            string caseId = _txtCaseId != null ? _txtCaseId.Text.Trim() : "";
            string shareUrl = (_lastCloudReport != null && _lastCloudReport.Success) ? _lastCloudReport.Url : "";
            string path = RamTestEngine.ExportHtmlReport(
                dir, _machine, mem, _sticks, diag, _lastWhea,
                _engine.Errors, _engine.PatternResults,
                _engine.LastBenchmark, _engine.LastLatencyLadder,
                _lastTestedMB, _lastElapsed, _engine.LastAverageSpeedMBps, _engine.LastRunUsedAwe,
                caseId, _engine.LastReclaimedMB, _previousRun, _currentSpdDump,
                _lastDimmLocate, _lastThermalAnalysis, _lastThermalSamples, _bsodReport, shareUrl);
            MessageBox.Show("Đã xuất báo cáo đầy đủ:\n" + path, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (_machine == null || !_machine.IsWinPe)
                try { Process.Start(path); } catch { }
        }

        private Panel BuildDeadRamRescuePage()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.BgDark, ColumnCount = 1, RowCount = 2 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // Top Card: Direct Hardware Programmer & SMBus Control
            var topCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(10, 6, 10, 6), AccentBarColor = Theme.AccentAmber };
            var topRows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            topRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topRows.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            topRows.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));

            var r0 = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            r0.Controls.Add(new Label { Text = "Mạch nạp:", AutoSize = true, Margin = new Padding(0, 6, 4, 0), ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8.6f, FontStyle.Bold) });
            _cmbProgTarget = new ComboBox { Width = 232, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.6f), Margin = new Padding(0, 2, 8, 0) };
            r0.Controls.Add(_cmbProgTarget);

            r0.Controls.Add(new Label { Text = "I2C:", AutoSize = true, Margin = new Padding(0, 6, 4, 0), ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8.6f, FontStyle.Bold) });
            _cmbProgAddr = new ComboBox { Width = 88, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.6f), Margin = new Padding(0, 2, 8, 0) };
            for (int a = 0x50; a <= 0x57; a++)
                _cmbProgAddr.Items.Add(string.Format("0x{0:X2} ({1})", a, a));
            _cmbProgAddr.SelectedIndex = 0;
            r0.Controls.Add(_cmbProgAddr);

            r0.Controls.Add(new Label { Text = "Đời:", AutoSize = true, Margin = new Padding(0, 6, 4, 0), ForeColor = Theme.TextMuted, Font = new Font("Segoe UI", 8.6f, FontStyle.Bold) });
            _cmbProgSize = new ComboBox { Width = 118, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.6f), Margin = new Padding(0, 2, 8, 0) };
            _cmbProgSize.Items.AddRange(new object[] { "DDR4 (512B)", "DDR3 (256B)", "DDR5 (1024B)" });
            _cmbProgSize.SelectedIndex = 0;
            r0.Controls.Add(_cmbProgSize);

            _chkDdr5Adapter = new CheckBox { Text = "Adapter DDR5 1.8V", AutoSize = true, ForeColor = Theme.AccentAmber, Font = new Font("Segoe UI", 8.4f, FontStyle.Bold), Margin = new Padding(0, 6, 0, 0) };
            r0.Controls.Add(_chkDdr5Adapter);

            var r1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = new Padding(0, 2, 0, 0) };
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 13.0f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.5f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.5f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.5f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 15.0f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.5f));
            r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 14.0f));

            var smBtn = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            var btnScanProg = CreateActionButton("Quét", new Size(80, 32), Color.FromArgb(36, 41, 51));
            btnScanProg.Font = smBtn; btnScanProg.Dock = DockStyle.Fill; btnScanProg.Margin = new Padding(0, 2, 4, 2);
            btnScanProg.Click += OnProgScanClick;
            var btnReadProg = CreateActionButton("Đọc SPD", new Size(80, 32), Theme.AccentBlue);
            btnReadProg.Font = smBtn; btnReadProg.Dock = DockStyle.Fill; btnReadProg.Margin = new Padding(0, 2, 4, 2);
            btnReadProg.Click += OnProgReadClick;
            var btnClearRswp = CreateActionButton("Xóa RSWP", new Size(80, 32), Color.FromArgb(122, 79, 24));
            btnClearRswp.Font = smBtn; btnClearRswp.Dock = DockStyle.Fill; btnClearRswp.Margin = new Padding(0, 2, 4, 2);
            btnClearRswp.Click += OnProgClearRswpClick;
            var btnWriteProg = CreateActionButton("Nạp FW", new Size(80, 32), Color.FromArgb(158, 42, 43));
            btnWriteProg.Font = smBtn; btnWriteProg.Dock = DockStyle.Fill; btnWriteProg.Margin = new Padding(0, 2, 4, 2);
            btnWriteProg.Click += OnProgWriteClick;
            var btnInstallRw = CreateActionButton("Cài đủ bộ", new Size(80, 32), Color.FromArgb(31, 99, 73));
            btnInstallRw.Font = smBtn; btnInstallRw.Dock = DockStyle.Fill; btnInstallRw.Margin = new Padding(0, 2, 4, 2);
            btnInstallRw.Click += OnInstallSpdRwClick;
            var btnExportIno = CreateActionButton("Code .INO", new Size(80, 32), Color.FromArgb(36, 41, 51));
            btnExportIno.Font = smBtn; btnExportIno.Dock = DockStyle.Fill; btnExportIno.Margin = new Padding(0, 2, 4, 2);
            btnExportIno.Click += OnExportArduinoInoClick;
            var btnCh341Drv = CreateActionButton("SPD GUI", new Size(80, 32), Color.FromArgb(36, 41, 51));
            btnCh341Drv.Font = smBtn; btnCh341Drv.Dock = DockStyle.Fill; btnCh341Drv.Margin = new Padding(0, 2, 0, 2);
            btnCh341Drv.Click += async (s, e) => { string r = await AutoProvisioner.LaunchOrInstallToolAsync("spdrwgui", AppendRescueLog); AppendRescueLog(r); };
            r1.Controls.Add(btnScanProg, 0, 0);
            r1.Controls.Add(btnReadProg, 1, 0);
            r1.Controls.Add(btnClearRswp, 2, 0);
            r1.Controls.Add(btnWriteProg, 3, 0);
            r1.Controls.Add(btnInstallRw, 4, 0);
            r1.Controls.Add(btnExportIno, 5, 0);
            r1.Controls.Add(btnCh341Drv, 6, 0);

            topRows.Controls.Add(r0, 0, 0);
            topRows.Controls.Add(r1, 0, 1);
            topCard.Controls.Add(topRows);
            root.Controls.Add(topCard, 0, 0);

            // Bottom Split: Left = IC Decoder & Donor SPD Synthesizer | Right = VOM Pinout Guide & Flash Console
            var mid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 51f));
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49f));

            var leftCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0), AccentBarColor = Theme.AccentCyan };
            var leftGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
            leftGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
            leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var lblDonor = new Label { Text = "Giải mã chữ chip IC && Sinh Firmware SPD JEDEC chuẩn", Dock = DockStyle.Fill, ForeColor = Theme.AccentCyan, Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), AutoEllipsis = true };

            var icRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
            icRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37f));
            icRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19f));
            icRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21f));
            icRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            _txtIcMarking = new TextBox { Dock = DockStyle.Fill, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9.0f), Text = "K4A8G085WC-BCTD", Margin = new Padding(0, 3, 4, 3) };
            _cmbIcChipCount = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.4f), Margin = new Padding(0, 3, 4, 3) };
            _cmbIcChipCount.Items.AddRange(new object[] { "8 chip", "16 chip", "4 chip" });
            _cmbIcChipCount.SelectedIndex = 0;
            _cmbIcForm = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.4f), Margin = new Padding(0, 3, 4, 3) };
            _cmbIcForm.Items.AddRange(new object[] { "PC", "Laptop" });
            _cmbIcForm.SelectedIndex = 0;
            var btnDecodeIc = CreateActionButton("Giải mã", new Size(80, 28), Theme.AccentBlue);
            btnDecodeIc.Font = smBtn;
            btnDecodeIc.Dock = DockStyle.Fill;
            btnDecodeIc.Margin = new Padding(0, 2, 0, 2);
            btnDecodeIc.Click += OnDecodeIcMarkingClick;
            icRow.Controls.Add(_txtIcMarking, 0, 0);
            icRow.Controls.Add(_cmbIcChipCount, 1, 0);
            icRow.Controls.Add(_cmbIcForm, 2, 0);
            icRow.Controls.Add(btnDecodeIc, 3, 0);

            _cmbDonorPreset = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.SidebarBg, ForeColor = Theme.TextPrimary, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.6f), Margin = new Padding(0, 3, 0, 3) };
            var presets = DonorSpdGenerator.GetPresets();
            for (int i = 0; i < presets.Count; i++) _cmbDonorPreset.Items.Add(presets[i]);
            if (_cmbDonorPreset.Items.Count > 5) _cmbDonorPreset.SelectedIndex = 5; // DDR4-3200 8GB 1Rx8

            var fSynth = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 2, 0, 2) };
            fSynth.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
            fSynth.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
            fSynth.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
            var btnGenPreset = CreateActionButton("Sinh Preset", new Size(80, 32), Color.FromArgb(31, 99, 73));
            btnGenPreset.Dock = DockStyle.Fill; btnGenPreset.Margin = new Padding(0, 1, 4, 1);
            btnGenPreset.Click += OnGenerateDonorPresetClick;
            var btnSaveDonor = CreateActionButton("Lưu file .bin", new Size(80, 32), Color.FromArgb(36, 41, 51));
            btnSaveDonor.Dock = DockStyle.Fill; btnSaveDonor.Margin = new Padding(0, 1, 4, 1);
            btnSaveDonor.Click += OnSaveDonorBinClick;
            var btnOpenInLab = CreateActionButton("Xem SPD Lab", new Size(80, 32), Theme.AccentBlue);
            btnOpenInLab.Dock = DockStyle.Fill; btnOpenInLab.Margin = new Padding(0, 1, 0, 1);
            btnOpenInLab.Click += (s, e) => SwitchWorkspace(3, 0);
            fSynth.Controls.Add(btnGenPreset, 0, 0);
            fSynth.Controls.Add(btnSaveDonor, 1, 0);
            fSynth.Controls.Add(btnOpenInLab, 2, 0);

            _txtDonorSummary = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SidebarBg,
                ForeColor = Theme.TextPrimary,
                Font = new Font("Consolas", 8.8f),
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 6, 0, 0),
                Text = "QUY TRÌNH CỨU RAM KHÔNG LÊN HÌNH (NO-POST):\r\n1. Mất nguồn / chạm tụ -> bấm VOM DDR3 / DDR4 / DDR5 bên phải.\r\n2. Hỏng bảng SPD (lỗi RGB / trắng FF / sai CRC):\r\n   - Cắm kèm thanh sống A2 + thanh lỗi B2 -> chọn SMBus -> Quét & Đọc.\r\n   - Dùng mạch rời: CH341A (24C02/EE1004) hoặc Arduino SPD-RW -> Đọc / Nạp.\r\n   - Mất trắng file gốc: gõ chữ trên chip DRAM -> Giải mã hoặc Sinh Preset."
            };

            leftGrid.Controls.Add(lblDonor, 0, 0);
            leftGrid.Controls.Add(icRow, 0, 1);
            leftGrid.Controls.Add(_cmbDonorPreset, 0, 2);
            leftGrid.Controls.Add(fSynth, 0, 3);
            leftGrid.Controls.Add(_txtDonorSummary, 0, 4);
            leftCard.Controls.Add(leftGrid);
            mid.Controls.Add(leftCard, 0, 0);

            var rightCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 0) };
            var rightGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            rightGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            rightGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
            rightGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var fGuide = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
            fGuide.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            fGuide.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            fGuide.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));
            var btnVomD3 = CreateActionButton("VOM DDR3", new Size(80, 30), Color.FromArgb(36, 41, 51));
            btnVomD3.Font = smBtn; btnVomD3.Dock = DockStyle.Fill; btnVomD3.Margin = new Padding(0, 1, 4, 1);
            btnVomD3.Click += (s, e) => { _txtRescueConsole.Text = DonorSpdGenerator.GetNoPostDiagnosticGuide("DDR3"); };
            var btnVomD4 = CreateActionButton("VOM DDR4", new Size(80, 30), Theme.AccentBlue);
            btnVomD4.Font = smBtn; btnVomD4.Dock = DockStyle.Fill; btnVomD4.Margin = new Padding(0, 1, 4, 1);
            btnVomD4.Click += (s, e) => { _txtRescueConsole.Text = DonorSpdGenerator.GetNoPostDiagnosticGuide("DDR4"); };
            var btnVomD5 = CreateActionButton("VOM DDR5", new Size(80, 30), Color.FromArgb(122, 79, 24));
            btnVomD5.Font = smBtn; btnVomD5.Dock = DockStyle.Fill; btnVomD5.Margin = new Padding(0, 1, 0, 1);
            btnVomD5.Click += (s, e) => { _txtRescueConsole.Text = DonorSpdGenerator.GetNoPostDiagnosticGuide("DDR5"); };
            fGuide.Controls.Add(btnVomD3, 0, 0);
            fGuide.Controls.Add(btnVomD4, 1, 0);
            fGuide.Controls.Add(btnVomD5, 2, 0);

            _txtRescueConsole = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SidebarBg,
                ForeColor = Color.FromArgb(186, 230, 253),
                Font = new Font("Consolas", 8.7f),
                BorderStyle = BorderStyle.FixedSingle,
                Text = DonorSpdGenerator.GetNoPostDiagnosticGuide("DDR4") + "\r\n\r\n" + SpdHardwareBridge.GetStatusSummary()
            };

            rightGrid.Controls.Add(fGuide, 0, 0);
            rightGrid.Controls.Add(_txtRescueConsole, 0, 1);
            rightCard.Controls.Add(rightGrid);
            mid.Controls.Add(rightCard, 1, 0);
            root.Controls.Add(mid, 0, 1);

            RefreshProgrammerTargets();
            return root;
        }

        private void RefreshProgrammerTargets()
        {
            if (_cmbProgTarget == null) return;
            var targets = SpdHardwareBridge.DiscoverTargets();
            _cmbProgTarget.Items.Clear();
            int bestIdx = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                _cmbProgTarget.Items.Add(targets[i]);
                if (targets[i].IsAvailable && bestIdx == 0) bestIdx = i;
            }
            if (_cmbProgTarget.Items.Count > 0)
                _cmbProgTarget.SelectedIndex = bestIdx;
        }

        private byte GetSelectedProgAddress()
        {
            int idx = _cmbProgAddr != null && _cmbProgAddr.SelectedIndex >= 0 ? _cmbProgAddr.SelectedIndex : 0;
            return (byte)(0x50 + Math.Min(7, idx));
        }

        private int GetSelectedProgSizeBytes()
        {
            if (_cmbProgSize == null) return 512;
            if (_cmbProgSize.SelectedIndex == 1) return 256;
            if (_cmbProgSize.SelectedIndex == 2) return 1024;
            return 512;
        }

        private void AppendRescueLog(string text)
        {
            if (_txtRescueConsole == null) return;
            SafeUi(() =>
            {
                _txtRescueConsole.Text = string.Format("[{0:HH:mm:ss}] {1}\r\n\r\n{2}", DateTime.Now, text, _txtRescueConsole.Text);
            });
        }

        private void OnProgScanClick(object sender, EventArgs e)
        {
            RefreshProgrammerTargets();
            var target = _cmbProgTarget.SelectedItem as SpdBridgeTarget;
            var res = SpdHardwareBridge.ScanAddresses(target);
            if (res.FoundAddresses.Count > 0)
            {
                int idx = res.FoundAddresses[0] - 0x50;
                if (idx >= 0 && idx < _cmbProgAddr.Items.Count) _cmbProgAddr.SelectedIndex = idx;
            }
            AppendRescueLog(res.Message + "\r\nTrạng thái công cụ: " + SpdHardwareBridge.GetStatusSummary());
        }

        private void OnProgReadClick(object sender, EventArgs e)
        {
            var target = _cmbProgTarget.SelectedItem as SpdBridgeTarget;
            byte addr = GetSelectedProgAddress();
            int sizeHint = GetSelectedProgSizeBytes();
            bool ddr5Safe = _chkDdr5Adapter != null && _chkDdr5Adapter.Checked;

            var res = SpdHardwareBridge.ReadSpd(target, addr, sizeHint, ddr5Safe);
            AppendRescueLog(res.Message);
            if (res.Success && res.Data != null)
            {
                _generatedDonorSpd = res.Data;
                var dec = SpdAnalyzer.DecodeBytes(res.Data, string.Format("Doc_{0}_0x{1:X2}.bin", target != null ? target.CliArg : "HW", addr));
                RenderSpdDecodeResult(dec);
                _txtDonorSummary.Text = string.Format(
                    "ĐÃ ĐỌC TỪ MẠCH NẠP @ 0x{0:X2} ({1} byte):\r\nĐời: {2} ({3}) | Hãng: {4} | Die: {5}\r\nCấu trúc: {6}\r\nTiming: {7}\r\nCRC-16: {8}\r\nBackup: {9}",
                    addr, res.Data.Length, dec.DramGeneration, dec.ModuleType, dec.ModuleManufacturer, dec.DieManufacturer,
                    dec.GeometrySummary, dec.TimingSummary, dec.CrcSummaryText, res.BackupPath);
            }
            else
            {
                MessageBox.Show(res.Message, "Đọc SPD phần cứng", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnProgClearRswpClick(object sender, EventArgs e)
        {
            var target = _cmbProgTarget.SelectedItem as SpdBridgeTarget;
            byte addr = GetSelectedProgAddress();
            var res = SpdHardwareBridge.ClearRswp(target, addr);
            AppendRescueLog("Xóa RSWP @ 0x" + addr.ToString("X2") + ": " + res.Message);
            MessageBox.Show(res.Message, "Xóa khóa ghi RSWP", MessageBoxButtons.OK, res.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private void OnProgWriteClick(object sender, EventArgs e)
        {
            byte[] payload = _generatedDonorSpd;
            if ((payload == null || payload.Length < 128) && _currentSpdDump != null && _currentSpdDump.RawBytes != null)
                payload = _currentSpdDump.RawBytes;
            if (payload == null || payload.Length < 128)
            {
                MessageBox.Show("Chưa có file Firmware SPD nào để nạp! Hãy mở file .bin bên SPD Lab hoặc bấm 'Giải mã' / 'Sinh FW Preset' trước.", "Nạp Firmware SPD", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var target = _cmbProgTarget.SelectedItem as SpdBridgeTarget;
            byte addr = GetSelectedProgAddress();
            var dec = SpdAnalyzer.DecodeBytes(payload, "Payload_To_Flash.bin");
            if (MessageBox.Show(string.Format(
                "Xác nhận nạp {0} byte SPD ({1} · {2}) vào {3} @ 0x{4:X2}?\r\n\r\nApp sẽ tự động sao lưu EEPROM cũ vào thư mục spd_backups trước khi ghi và kiểm tra khớp từng byte sau khi nạp.",
                payload.Length, dec.DramGeneration, dec.GeometrySummary, target != null ? target.DisplayName : "?", addr),
                "Xác nhận nạp SPD", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            bool ddr5Safe = _chkDdr5Adapter != null && _chkDdr5Adapter.Checked;
            var res = SpdHardwareBridge.WriteSpd(target, addr, payload, ddr5Safe, AppendRescueLog);
            AppendRescueLog(res.Message);
            MessageBox.Show(res.Message, "Kết quả nạp Firmware SPD", MessageBoxButtons.OK, res.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private async void OnInstallSpdRwClick(object sender, EventArgs e)
        {
            string msg = await AutoProvisioner.VerifyOrInstallAllAsync(p => AppendRescueLog(p));
            RefreshProgrammerTargets();
            RefreshThermalSnapshotOnce();
            AppendRescueLog(msg);
            MessageBox.Show(msg, "Tự cài đặt trọn bộ Driver & Công cụ", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnExportArduinoInoClick(object sender, EventArgs e)
        {
            using (var fbd = new FolderBrowserDialog { Description = "Chọn thư mục lưu code nạp Arduino (.ino) cho mạch SPD-Reader-Writer" })
            {
                if (fbd.ShowDialog() != DialogResult.OK) return;
                string msg = SpdHardwareBridge.ExportArduinoFirmware(fbd.SelectedPath);
                AppendRescueLog(msg);
                MessageBox.Show(msg, "Mã nguồn Arduino SPD-Reader-Writer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void OnDecodeIcMarkingClick(object sender, EventArgs e)
        {
            int chips = _cmbIcChipCount.SelectedIndex == 1 ? 16 : (_cmbIcChipCount.SelectedIndex == 2 ? 4 : 8);
            bool isSo = _cmbIcForm.SelectedIndex == 1;
            var ic = DonorSpdGenerator.DecodeIcMarking(_txtIcMarking.Text, chips, isSo);
            if (!ic.Recognized)
            {
                _txtDonorSummary.ForeColor = Theme.AccentAmber;
                _txtDonorSummary.Text = ic.SummaryText;
                return;
            }

            var spec = DonorSpdGenerator.ToDonorSpec(ic, ic.DieManufacturer);
            ApplyGeneratedDonorSpec(spec, "IC_" + ic.RawMarking + ".bin", ic.SummaryText);
        }

        private void OnGenerateDonorPresetClick(object sender, EventArgs e)
        {
            var spec = _cmbDonorPreset.SelectedItem as DonorSpdSpec;
            if (spec == null) return;
            ApplyGeneratedDonorSpec(spec, spec.PresetId + ".bin", "Preset: " + spec.DisplayName);
        }

        private void ApplyGeneratedDonorSpec(DonorSpdSpec spec, string fileName, string headerNote)
        {
            byte[] spd = DonorSpdGenerator.BuildJedecSpd(spec);
            _generatedDonorSpd = spd;
            var dec = SpdAnalyzer.DecodeBytes(spd, fileName);
            RenderSpdDecodeResult(dec);
            if (_cmbProgSize != null)
                _cmbProgSize.SelectedIndex = dec.DramGeneration == "DDR3" ? 1 : (dec.DramGeneration == "DDR5" ? 2 : 0);

            _txtDonorSummary.ForeColor = dec.AllCrcValid ? Theme.AccentGreen : Theme.AccentAmber;
            _txtDonorSummary.Text = string.Format(
                "[OK] ĐÃ TỔNG HỢP DONOR FW CHUẨN JEDEC ({0} byte)\r\n{1}\r\n- Cấu trúc: {2}\r\n- Timing: {3}\r\n- Điện áp: {4} | Die: {5}\r\n- CRC-16: {6}\r\n-> Đã đồng bộ sang tab 'SPD / FW Lab (.bin)' & sẵn sàng bấm 'Nạp FW' hoặc 'Lưu .bin'.",
                spd.Length, headerNote, dec.GeometrySummary, dec.TimingSummary, dec.VoltageText, dec.DieManufacturer, dec.CrcSummaryText);
        }

        private void OnSaveDonorBinClick(object sender, EventArgs e)
        {
            if (_generatedDonorSpd == null || _generatedDonorSpd.Length < 128)
            {
                MessageBox.Show("Hãy bấm 'Giải mã' hoặc 'Sinh FW Preset' trước khi lưu file.", "Donor SPD", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var sfd = new SaveFileDialog
            {
                Title = "Lưu file Firmware SPD cứu hộ (.bin)",
                Filter = "SPD Binary (*.bin)|*.bin",
                FileName = (_currentSpdDump != null && !string.IsNullOrEmpty(_currentSpdDump.FileName)) ? _currentSpdDump.FileName : "Donor_SPD_JEDEC.bin"
            })
            {
                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    File.WriteAllBytes(sfd.FileName, _generatedDonorSpd);
                    AppendRescueLog("Đã xuất Donor SPD (.bin) tại: " + sfd.FileName);
                    MessageBox.Show("Đã lưu file SPD chuẩn CRC-16 tại:\n" + sfd.FileName, "Donor SPD Generator", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        public void CaptureWs3Screenshots(string outDir)
        {
            Directory.CreateDirectory(outDir);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-3200, 0);
            Show();
            OnDecodeIcMarkingClick(this, EventArgs.Empty);

            SwitchWorkspace(0, 0);
            _gauge.Value = 68; _gauge.CenterText = "68%"; _gauge.SubText = "Vòng 1/1 (AVX2)";
            _lblStatSpeed.Text = "15,420 MB/s"; _lblStatTime.Text = "00:01:42";
            Application.DoEvents();
            using (var b0 = new Bitmap(Width, Height)) { DrawToBitmap(b0, new Rectangle(0, 0, Width, Height)); b0.Save(Path.Combine(outDir, "v29_ws0_bench.png"), System.Drawing.Imaging.ImageFormat.Png); }

            SwitchWorkspace(1, 0);
            _engine.InjectDemoScenario(0);
            UpdateVisualDiagnostics(false);
            Application.DoEvents();
            using (var b1 = new Bitmap(Width, Height)) { DrawToBitmap(b1, new Rectangle(0, 0, Width, Height)); b1.Save(Path.Combine(outDir, "v29_ws1_pcb.png"), System.Drawing.Imaging.ImageFormat.Png); }

            SwitchWorkspace(2, 0);
            _lastThermalSamples = ThermalMonitor.CreateDemoHeatFault();
            _lastThermalAnalysis = ThermalMonitor.Analyze(_lastThermalSamples, "LibreHardwareMonitorLib");
            RenderThermalUi(_lastThermalSamples[_lastThermalSamples.Count - 1], _lastThermalAnalysis);
            Application.DoEvents();
            using (var b2 = new Bitmap(Width, Height)) { DrawToBitmap(b2, new Rectangle(0, 0, Width, Height)); b2.Save(Path.Combine(outDir, "v29_ws2_thermal.png"), System.Drawing.Imaging.ImageFormat.Png); }

            SwitchWorkspace(3, 0);
            Application.DoEvents();
            using (var bmp0 = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp0, new Rectangle(0, 0, Width, Height));
                bmp0.Save(Path.Combine(outDir, "v27_ws3_spd_lab.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            SwitchWorkspace(3, 1);
            Application.DoEvents();
            using (var bmp1 = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp1, new Rectangle(0, 0, Width, Height));
                bmp1.Save(Path.Combine(outDir, "v27_ws3_dead_ram.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            SwitchWorkspace(4, 0);
            for (int w = 0; w < 50 && (_gridPeChecks == null || _gridPeChecks.Rows.Count < 4 || _lblPeSummary.Text.StartsWith("[...]")); w++)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(40);
            }
            Application.DoEvents();
            using (var bmp2 = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp2, new Rectangle(0, 0, Width, Height));
                bmp2.Save(Path.Combine(outDir, "v28_ws4_usb.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            Close();
        }
    }
}
