using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiapPrintServer;

public class MainForm : Form
{
    private readonly HttpPrintServer _server = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly System.Windows.Forms.Timer _statusTimer;

    // Controls
    private Label _lblStatusBadge = null!;
    private Button _btnCheckUpdate = null!;
    private UpdateCheckResult? _cachedUpdateCheck;
    private TextBox _txtPort = null!;
    private Button _btnRestartServer = null!;
    private TextBox _txtLanIp = null!;
    private TextBox _txtTailscaleIp = null!;
    private TextBox _txtFunnelUrl = null!;
    private ComboBox _cmbPrinters = null!;
    private Label _lblPrinterStatus = null!;
    private Button _btnSavePrinter = null!;
    private Button _btnRefreshPrinters = null!;
    private DataGridView _gridLogs = null!;
    private CheckBox _chkAutoStart = null!;
    private CheckBox _chkStartBeforeLogin = null!;
    private CheckBox _chkMinStartup = null!;
    private CheckBox _chkMinExit = null!;
    private ToolStripStatusLabel _statusLabel = null!;
    private ToolStripStatusLabel _ramLabel = null!;
    private int _diagTickCount = 0;
    private bool _isLoadingConfig = false;
    private bool _isRefreshingNetwork = false;

    private FileSystemWatcher? _logsWatcher;
    private DateTime _lastLogsFileWriteUtc = DateTime.MinValue;

    private bool _reallyExit = false;

    public MainForm(bool startMinimized = false)
    {
        Text = "SIAP Print Tailscale Server — Native C#/.NET";
        Size = new Size(880, 760);
        MinimumSize = new Size(800, 680);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        BackColor = Color.FromArgb(241, 245, 249); // Slate-100
        AutoScaleMode = AutoScaleMode.Dpi;

        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(iconPath))
            {
                Icon = new Icon(iconPath);
            }
        }
        catch { }

        // Setup System Tray
        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add("Buka Dashboard", null, (s, e) => ShowAndRestore());
        _trayMenu.Items.Add("QR Setting Mobile", null, (s, e) => { ShowAndRestore(); ShowMobileQrDialog(); });
        _trayMenu.Items.Add("Unduh APK Android (Roux Print)", null, (s, e) => OpenAndroidApkDownload());
        _trayMenu.Items.Add("Periksa Pembaruan...", null, (s, e) => { ShowAndRestore(); ShowUpdateDialog(); });
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Salin IP Tailscale", null, (s, e) => CopyToClipboard(_txtTailscaleIp.Text));
        _trayMenu.Items.Add("Salin URL Funnel", null, (s, e) => CopyToClipboard(_txtFunnelUrl.Text));
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add("Keluar Aplikasi", null, (s, e) => ExitApplication());

        _trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "SIAP Print Tailscale Server",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (s, e) => ShowAndRestore();

        InitializeComponents();
        LoadConfigAndData();
        SetupLogsWatcher();

        // Event listener saat log baru masuk
        ConfigManager.LogAdded += OnLogAdded;

        // Timer untuk pembaruan status & RAM (tiap 3 detik)
        _statusTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        _statusTimer.Tick += (s, e) => RefreshDiagnostics();
        _statusTimer.Start();

        // Mulai Server HTTP (ambil alih dari Boot Service agar sesi GUI ONLINE penuh dengan akses printer user)
        var cfg = ConfigManager.LoadConfig();
        _ = _server.StartAsync(cfg.Port, takeOverExternal: true).ContinueWith(_ =>
        {
            try
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new Action(RefreshNetworkInfo));
                }
            }
            catch { }
        });

        if (startMinimized)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
            Opacity = 0;
        }

        Shown += (s, e) =>
        {
            if (startMinimized)
            {
                Hide();
            }
            RefreshNetworkInfo();
            MemoryHelper.TrimWorkingSet();
            _ = CheckUpdateInBackgroundAsync();
        };

        Resize += (s, e) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                MemoryHelper.TrimWorkingSet();
            }
        };
    }

    private void InitializeComponents()
    {
        // 1. Header Bar (Dock = Top)
        var panelHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 68,
            BackColor = Color.FromArgb(15, 23, 42) // Slate-900
        };
        panelHeader.Width = ClientSize.Width;

        var lblTitle = new Label
        {
            Text = "SIAP PRINT TAILSCALE",
            Font = new Font("Segoe UI", 13F, FontStyle.Bold),
            ForeColor = Color.White,
            Location = new Point(20, 12),
            AutoSize = true
        };

        var lblSubtitle = new Label
        {
            Text = $"v{AppUpdater.GetCurrentVersionString()} • Native Windows C#/.NET 8 Print Server & Headless PDF Engine",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(148, 163, 184),
            Location = new Point(21, 38),
            AutoSize = true
        };

        _btnCheckUpdate = new Button
        {
            Text = "Cek Update",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.FromArgb(30, 41, 59), // Slate-800
            FlatStyle = FlatStyle.Flat,
            Size = new Size(124, 32),
            Location = new Point(ClientSize.Width - 290, 18),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Cursor = Cursors.Hand
        };
        _btnCheckUpdate.FlatAppearance.BorderColor = Color.FromArgb(71, 85, 105);
        _btnCheckUpdate.FlatAppearance.BorderSize = 1;
        _btnCheckUpdate.Click += (s, e) => ShowUpdateDialog();

        _lblStatusBadge = new Label
        {
            Text = "● ONLINE",
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.FromArgb(16, 185, 129), // Emerald-500
            TextAlign = ContentAlignment.MiddleCenter,
            Size = new Size(138, 32),
            Location = new Point(ClientSize.Width - 158, 18),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        panelHeader.Controls.Add(lblTitle);
        panelHeader.Controls.Add(lblSubtitle);
        panelHeader.Controls.Add(_btnCheckUpdate);
        panelHeader.Controls.Add(_lblStatusBadge);

        // 2. Status Bar Bawah (Dock = Bottom)
        var statusStrip = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel { Text = "Server siap menerima dokumen dari SIAP NEO", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _ramLabel = new ToolStripStatusLabel { Text = "RAM: -- MB", ForeColor = Color.DarkSlateGray };
        statusStrip.Items.AddRange(new ToolStripItem[] { _statusLabel, _ramLabel });

        // 3. Main Content Container (Dock = Fill)
        var panelContent = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(16)
        };

        // SUSUNAN Z-ORDER AGAR HEADER TIDAK MENUTUPI KONTEN:
        // Di WinForms, kontrol yang Fill harus ditambahkan dan dibawa ke depan (BringToFront)
        // sedangkan panel Top & Bottom harus SendToBack agar docking mengecilkan area Fill dengan benar.
        Controls.Add(panelContent);
        Controls.Add(statusStrip);
        Controls.Add(panelHeader);

        panelHeader.SendToBack();
        statusStrip.SendToBack();
        panelContent.BringToFront();

        int currentY = 16;

        // CARD 1: Status & Jaringan (Tinggi 185px)
        var cardNetwork = CreateCard("KONEKSI & JARINGAN (SIAP NEO)", currentY, 185, panelContent);
        currentY += 200;

        // Row 1: Port & Firewall
        var lblPort = new Label { Text = "Port HTTP:", Location = new Point(15, 34), AutoSize = true };
        _txtPort = new TextBox { Text = "1234", Location = new Point(95, 31), Width = 70 };
        _btnRestartServer = new Button { Text = "Terapkan Port", Location = new Point(175, 29), Width = 110, Height = 28 };
        _btnRestartServer.Click += async (s, e) =>
        {
            if (int.TryParse(_txtPort.Text.Trim(), out int newPort) && newPort > 0 && newPort < 65536)
            {
                var cfg = ConfigManager.LoadConfig();
                cfg.Port = newPort;
                ConfigManager.SaveConfig(cfg);
                await _server.StartAsync(newPort, takeOverExternal: true);
                MessageBox.Show(this, $"Port berhasil diubah ke {newPort} dan server telah dimuat ulang.", "Informasi", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshNetworkInfo();
            }
        };

        var btnFirewall = new Button { Text = "Cek Firewall", Location = new Point(295, 29), Width = 115, Height = 28 };
        btnFirewall.Click += (s, e) =>
        {
            if (int.TryParse(_txtPort.Text.Trim(), out int port))
            {
                if (StartupHelper.CheckFirewallRule(port))
                {
                    MessageBox.Show(this, $"Port {port} sudah diizinkan di Windows Firewall.", "Status Firewall", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    if (MessageBox.Show(this, $"Port {port} belum terdaftar di Windows Firewall. Apakah Anda ingin menambahkannya sekarang? (Akan meminta izin Administrator)", "Firewall Windows", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        StartupHelper.AddFirewallRule(port);
                    }
                }
            }
        };

        var btnDownloadApk = new Button
        {
            Text = "Unduh APK Roux",
            UseMnemonic = false,
            Location = new Point(cardNetwork.ClientSize.Width - 318, 29),
            Size = new Size(135, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Color.FromArgb(155, 35, 53), // Modest Roux Crimson
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btnDownloadApk.FlatAppearance.BorderSize = 0;
        btnDownloadApk.Click += (s, e) => OpenAndroidApkDownload();

        var btnQrMobile = new Button
        {
            Text = "QR Setting Mobile",
            UseMnemonic = false,
            Location = new Point(cardNetwork.ClientSize.Width - 175, 29),
            Size = new Size(165, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Color.FromArgb(15, 118, 110), // Teal-700
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btnQrMobile.FlatAppearance.BorderSize = 0;
        btnQrMobile.Click += (s, e) => ShowMobileQrDialog();

        // Row 2: LAN IP
        var lblLan = new Label { Text = "IP Lokal / LAN:", Location = new Point(15, 71), Width = 110, AutoSize = false };
        _txtLanIp = new TextBox { 
            ReadOnly = true, 
            Location = new Point(130, 68), 
            Width = cardNetwork.ClientSize.Width - 130 - 75, 
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, 
            BackColor = Color.White 
        };
        var btnCopyLan = CreateCopyButton(cardNetwork.ClientSize.Width - 65, 67, _txtLanIp, AnchorStyles.Top | AnchorStyles.Right);

        // Row 3: Tailscale IP
        var lblTs = new Label { Text = "IP Tailscale:", Location = new Point(15, 107), Width = 110, AutoSize = false };
        _txtTailscaleIp = new TextBox { 
            ReadOnly = true, 
            Location = new Point(130, 104), 
            Width = cardNetwork.ClientSize.Width - 130 - 75, 
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, 
            BackColor = Color.White 
        };
        var btnCopyTs = CreateCopyButton(cardNetwork.ClientSize.Width - 65, 103, _txtTailscaleIp, AnchorStyles.Top | AnchorStyles.Right);

        // Row 4: Funnel URL
        var lblFunnel = new Label { Text = "URL Funnel:", Location = new Point(15, 143), Width = 110, AutoSize = false };
        _txtFunnelUrl = new TextBox { 
            ReadOnly = true, 
            Location = new Point(130, 140), 
            Width = cardNetwork.ClientSize.Width - 130 - 75, 
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, 
            BackColor = Color.White 
        };
        var btnCopyFunnel = CreateCopyButton(cardNetwork.ClientSize.Width - 65, 139, _txtFunnelUrl, AnchorStyles.Top | AnchorStyles.Right);

        cardNetwork.Controls.AddRange(new Control[] {
            lblPort, _txtPort, _btnRestartServer, btnFirewall, btnDownloadApk, btnQrMobile,
            lblLan, _txtLanIp, btnCopyLan,
            lblTs, _txtTailscaleIp, btnCopyTs,
            lblFunnel, _txtFunnelUrl, btnCopyFunnel
        });

        // CARD 2: Pemilihan Printer SIAP NEO (Tinggi 105px)
        var cardPrinter = CreateCard("PRINTER AKTIF (SIAP NEO)", currentY, 105, panelContent);
        currentY += 120;

        var lblPrn = new Label { Text = "Pilih Printer:", Location = new Point(15, 34), Width = 100, AutoSize = false };
        _cmbPrinters = new ComboBox { 
            Location = new Point(120, 30), 
            Width = cardPrinter.ClientSize.Width - 120 - 140 - 95 - 20, 
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, 
            DropDownStyle = ComboBoxStyle.DropDownList 
        };
        _cmbPrinters.SelectedIndexChanged += (s, e) => UpdateSelectedPrinterStatus();

        _btnSavePrinter = new Button { 
            Text = "Simpan Default", 
            Location = new Point(cardPrinter.ClientSize.Width - 245, 29), 
            Width = 135, 
            Height = 28,
            Anchor = AnchorStyles.Top | AnchorStyles.Right 
        };
        _btnSavePrinter.Click += (s, e) =>
        {
            if (_cmbPrinters.SelectedItem != null)
            {
                string sel = _cmbPrinters.SelectedItem.ToString() ?? "";
                var cfg = ConfigManager.LoadConfig();
                cfg.SelectedPrinter = sel;
                ConfigManager.SaveConfig(cfg);
                UpdateSelectedPrinterStatus();
                MessageBox.Show(this, $"Printer default berhasil disimpan: {sel}", "Informasi", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        _btnRefreshPrinters = new Button { 
            Text = "Segarkan", 
            Location = new Point(cardPrinter.ClientSize.Width - 95, 29), 
            Width = 85, 
            Height = 28,
            Anchor = AnchorStyles.Top | AnchorStyles.Right 
        };
        _btnRefreshPrinters.Click += (s, e) => RefreshPrintersList();

        _lblPrinterStatus = new Label
        {
            Location = new Point(120, 68),
            Width = cardPrinter.ClientSize.Width - 140,
            Height = 24,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = Color.FromArgb(71, 85, 105),
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            Text = "Status: Memeriksa printer..."
        };

        cardPrinter.Controls.AddRange(new Control[] { lblPrn, _cmbPrinters, _btnSavePrinter, _btnRefreshPrinters, _lblPrinterStatus });

        // CARD 3: Pengaturan Startup & Tray (Tinggi 85px)
        var cardSettings = CreateCard("PENGATURAN APLIKASI", currentY, 85, panelContent);
        currentY += 100;

        var flowSettings = new FlowLayoutPanel
        {
            Location = new Point(15, 32),
            Size = new Size(cardSettings.ClientSize.Width - 30, 45),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = false
        };

        _chkAutoStart = new CheckBox
        {
            Text = "Buka Otomatis saat Startup Windows (Login)",
            AutoSize = true,
            Margin = new Padding(0, 0, 20, 5)
        };
        _chkAutoStart.Click += (s, e) =>
        {
            if (_isLoadingConfig) return;
            _chkStartBeforeLogin.Enabled = _chkAutoStart.Checked;
            _chkMinStartup.Enabled = _chkAutoStart.Checked;
            SaveSettings();
        };

        _chkStartBeforeLogin = new CheckBox
        {
            Text = "⚡ Mulai sebelum login / layar kunci Windows (System Boot Task)",
            AutoSize = true,
            ForeColor = Color.FromArgb(30, 58, 138), // Blue-900
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 20, 5)
        };
        _chkStartBeforeLogin.Click += (s, e) =>
        {
            if (_isLoadingConfig) return;

            if (_chkStartBeforeLogin.Checked)
            {
                var answer = MessageBox.Show(this,
                    "Fitur 'Mulai sebelum login' akan mendaftarkan Task Scheduler agar server langsung aktif saat PC menyala.\n\nOperasi ini memerlukan persetujuan Administrator (UAC). Lanjutkan?",
                    "Konfirmasi Hak Administrator",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (answer != DialogResult.Yes)
                {
                    _isLoadingConfig = true;
                    _chkStartBeforeLogin.Checked = false;
                    _isLoadingConfig = false;
                    return;
                }
            }

            SaveSettings();
        };

        _chkMinStartup = new CheckBox
        {
            Text = "Minimize ke Tray saat Startup",
            AutoSize = true,
            Margin = new Padding(0, 0, 20, 5)
        };
        _chkMinStartup.Click += (s, e) =>
        {
            if (_isLoadingConfig) return;
            SaveSettings();
        };

        _chkMinExit = new CheckBox
        {
            Text = "Minimize ke Tray on Exit (Tombol X)",
            AutoSize = true,
            Margin = new Padding(0, 0, 10, 5)
        };
        _chkMinExit.Click += (s, e) =>
        {
            if (_isLoadingConfig) return;
            SaveSettings();
        };

        flowSettings.Controls.Add(_chkAutoStart);
        flowSettings.Controls.Add(_chkStartBeforeLogin);
        flowSettings.Controls.Add(_chkMinStartup);
        flowSettings.Controls.Add(_chkMinExit);
        cardSettings.Controls.Add(flowSettings);

        // CARD 4: Riwayat Pencetakan
        int initialLogsH = panelContent.ClientSize.Height - currentY - 20;
        if (initialLogsH < 220) initialLogsH = 220;

        var cardLogs = CreateCard("RIWAYAT PENCETAKAN (LIVE LOGS)", currentY, initialLogsH, panelContent);
        cardLogs.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        // Dynamic height adjustment without AutoScroll / Bottom anchor conflict
        panelContent.ClientSizeChanged += (s, e) =>
        {
            int h = panelContent.ClientSize.Height - cardLogs.Top - 20;
            if (h < 220) h = 220;
            cardLogs.Height = h;
        };

        var btnClearLogs = new Button { 
            Text = "Bersihkan Riwayat", 
            Location = new Point(cardLogs.Width - 145, 12), 
            Width = 130, 
            Height = 26, 
            Anchor = AnchorStyles.Top | AnchorStyles.Right 
        };
        btnClearLogs.Click += (s, e) =>
        {
            ConfigManager.ClearLogs();
            _gridLogs.Rows.Clear();
        };
        cardLogs.Controls.Add(btnClearLogs);

        _gridLogs = new DataGridView
        {
            Location = new Point(15, 45),
            Size = new Size(cardLogs.Width - 30, cardLogs.Height - 60),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            AllowUserToAddRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };

        _gridLogs.Columns.Add("Time", "Waktu Cetak");
        _gridLogs.Columns.Add("User", "User");
        _gridLogs.Columns.Add("Filename", "Dokumen");
        _gridLogs.Columns.Add("Pages", "Hal");
        _gridLogs.Columns.Add("Printer", "Printer");
        _gridLogs.Columns.Add("Status", "Status");
        _gridLogs.Columns.Add("Message", "Pesan");

        _gridLogs.Columns["Time"].Width = 135;
        _gridLogs.Columns["User"].Width = 115;
        _gridLogs.Columns["Filename"].Width = 160;
        _gridLogs.Columns["Pages"].Width = 45;
        _gridLogs.Columns["Printer"].Width = 135;
        _gridLogs.Columns["Status"].Width = 70;

        cardLogs.Controls.Add(_gridLogs);

        // Penanganan Minimize on Close
        FormClosing += (s, e) =>
        {
            if (!_reallyExit && _chkMinExit.Checked && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                MemoryHelper.TrimWorkingSet();
                _trayIcon.ShowBalloonTip(2000, "SIAP Print Tailscale", "Aplikasi disembunyikan ke System Tray dan tetap aktif menerima dokumen cetak.", ToolTipIcon.Info);
            }
        };
    }

    private Panel CreateCard(string title, int y, int height, Panel parent)
    {
        var panel = new Panel
        {
            Location = new Point(16, y),
            Size = new Size(parent.ClientSize.Width - 32, height),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.White
        };

        var lblHeader = new Label
        {
            Text = title,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 116, 139), // Slate-500
            Location = new Point(15, 12),
            AutoSize = true
        };

        panel.Controls.Add(lblHeader);
        parent.Controls.Add(panel);
        return panel;
    }

    private Button CreateCopyButton(int x, int y, TextBox target, AnchorStyles anchor = AnchorStyles.Top | AnchorStyles.Left)
    {
        var btn = new Button
        {
            Text = "Salin",
            Location = new Point(x, y),
            Size = new Size(55, 25),
            Anchor = anchor,
            BackColor = Color.FromArgb(248, 250, 252)
        };
        btn.Click += (s, e) => CopyToClipboard(target.Text);
        return btn;
    }

    private void CopyToClipboard(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Clipboard.SetText(text);
            _statusLabel.Text = $"Tersalin ke clipboard: {text}";
        }
    }

    private void ShowMobileQrDialog()
    {
        using var dialog = new QrConfigDialog(BuildMobileQrPayloadAsync, Icon);
        dialog.ShowDialog(this);
    }

    private void OpenAndroidApkDownload()
    {
        const string apkReleaseUrl = "https://github.com/fiqri1010/SIAP-Print-Android/releases/latest";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = apkReleaseUrl,
                UseShellExecute = true
            });
            _statusLabel.Text = "Membuka halaman unduhan APK Roux Print Service di browser...";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Gagal membuka browser:\n{ex.Message}\n\nLink: {apkReleaseUrl}", "Unduh APK Roux", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowUpdateDialog()
    {
        using var dialog = new UpdateDialog(ExitApplication, _cachedUpdateCheck, Icon);
        dialog.ShowDialog(this);
    }

    private async Task CheckUpdateInBackgroundAsync()
    {
        try
        {
            var result = await AppUpdater.CheckForUpdateAsync();
            if (IsDisposed || !IsHandleCreated) return;

            if (result.Success)
            {
                _cachedUpdateCheck = result;
                if (result.HasUpdate && result.LatestRelease != null)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _btnCheckUpdate.Text = $"Update {result.LatestRelease.TagName}";
                        _btnCheckUpdate.BackColor = Color.FromArgb(217, 119, 6); // Amber-600
                        _btnCheckUpdate.FlatAppearance.BorderColor = Color.FromArgb(245, 158, 11);
                        _statusLabel.Text = $"Pembaruan tersedia: {result.LatestRelease.TagName}. Klik tombol Update di kanan atas untuk memasang patch.";
                    }));
                }
            }
        }
        catch { }
    }

    private Task<MobileQrConfigPayload> BuildMobileQrPayloadAsync()
    {
        string selectedPrinterUi = _cmbPrinters?.SelectedItem?.ToString()?.Trim() ?? "";
        int activePort = _server.ActivePort > 0 ? _server.ActivePort : ConfigManager.LoadConfig().Port;

        return Task.Run(() =>
        {
            var cfg = ConfigManager.LoadConfig();
            string localIp = TailscaleHelper.GetLocalIp();
            string? tsIp = TailscaleHelper.GetTailscaleIp();
            var (funnelDomain, _) = TailscaleHelper.GetFunnelStatus();

            string printerName = !string.IsNullOrWhiteSpace(selectedPrinterUi)
                ? selectedPrinterUi
                : cfg.SelectedPrinter;

            return new MobileQrConfigPayload
            {
                Type = "siap-print-config",
                SchemaVersion = 1,
                Mode = "AUTO",
                FunnelUrl = !string.IsNullOrWhiteSpace(funnelDomain) ? $"https://{funnelDomain}" : "",
                TailscaleIp = !string.IsNullOrWhiteSpace(tsIp) ? tsIp : "",
                LanIp = !string.IsNullOrWhiteSpace(localIp) ? localIp : "",
                Port = activePort > 0 ? activePort : cfg.Port,
                PrinterName = printerName ?? "",
                Hostname = Environment.MachineName
            };
        });
    }

    private void LoadConfigAndData()
    {
        _isLoadingConfig = true;
        try
        {
            var cfg = ConfigManager.LoadConfig();
            _txtPort.Text = cfg.Port.ToString();
            _chkAutoStart.Checked = cfg.AutoStartStartup;
            _chkStartBeforeLogin.Checked = cfg.StartBeforeLogin;
            _chkMinStartup.Checked = cfg.MinimizeToTrayOnStartup;
            _chkMinExit.Checked = cfg.MinimizeOnExit;

            _chkStartBeforeLogin.Enabled = cfg.AutoStartStartup;
            _chkMinStartup.Enabled = cfg.AutoStartStartup;

            RefreshNetworkInfo();
            RefreshPrintersList();
            LoadLogsData();
        }
        finally
        {
            _isLoadingConfig = false;
        }
    }

    private void SaveSettings()
    {
        if (_isLoadingConfig) return;

        var cfg = ConfigManager.LoadConfig();
        cfg.AutoStartStartup = _chkAutoStart.Checked;
        cfg.StartBeforeLogin = _chkStartBeforeLogin.Checked;
        cfg.MinimizeToTrayOnStartup = _chkMinStartup.Checked;
        cfg.MinimizeOnExit = _chkMinExit.Checked;
        ConfigManager.SaveConfig(cfg);

        // 1. Konfigurasi Startup User (shell:startup & HKCU Run) - Tidak memerlukan UAC
        StartupHelper.ConfigureUserStartup(cfg.AutoStartStartup, cfg.MinimizeToTrayOnStartup);

        // 2. Konfigurasi Boot Task Scheduler (sebelum login Windows) - Hanya bila status berubah!
        bool shouldInstall = cfg.AutoStartStartup && cfg.StartBeforeLogin;
        bool isInstalled = StartupHelper.IsBootTaskInstalled();

        if (shouldInstall && !isInstalled)
        {
            StartupHelper.ConfigureBootTask(true);
        }
        else if (!shouldInstall && isInstalled)
        {
            StartupHelper.ConfigureBootTask(false);
        }
    }

    private void RefreshNetworkInfo()
    {
        if (_isRefreshingNetwork) return;
        _isRefreshingNetwork = true;

        int port = _server.ActivePort > 0 ? _server.ActivePort : ConfigManager.LoadConfig().Port;
        if (string.IsNullOrWhiteSpace(_txtLanIp.Text))
        {
            _txtLanIp.Text = $"{TailscaleHelper.GetLocalIp()}:{port}";
        }

        Task.Run(() =>
        {
            try
            {
                string localIp = TailscaleHelper.GetLocalIp();
                string? tsIp = TailscaleHelper.GetTailscaleIp();
                var (funnelDomain, _) = TailscaleHelper.GetFunnelStatus();
                int activePort = _server.ActivePort > 0 ? _server.ActivePort : port;

                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _txtLanIp.Text = $"{localIp}:{activePort}";
                        _txtTailscaleIp.Text = tsIp != null ? $"{tsIp}:{activePort}" : "(Tailscale tidak aktif)";
                        _txtFunnelUrl.Text = funnelDomain != null ? $"https://{funnelDomain}" : "(Funnel belum diaktifkan)";
                    }));
                }
            }
            catch { }
            finally
            {
                _isRefreshingNetwork = false;
            }
        });
    }

    private void RefreshPrintersList()
    {
        _cmbPrinters.Items.Clear();
        var printers = WindowsPrinterHelper.GetPrinters();
        var cfg = ConfigManager.LoadConfig();

        int selectIndex = -1;
        for (int i = 0; i < printers.Count; i++)
        {
            string name = printers[i].Name;
            _cmbPrinters.Items.Add(name);

            if (!string.IsNullOrEmpty(cfg.SelectedPrinter) && string.Equals(name, cfg.SelectedPrinter, StringComparison.OrdinalIgnoreCase))
            {
                selectIndex = i;
            }
            else if (selectIndex == -1 && printers[i].IsDefault)
            {
                selectIndex = i;
            }
        }

        if (selectIndex != -1 && selectIndex < _cmbPrinters.Items.Count)
        {
            _cmbPrinters.SelectedIndex = selectIndex;
        }
        else if (_cmbPrinters.Items.Count > 0)
        {
            _cmbPrinters.SelectedIndex = 0;
        }

        UpdateSelectedPrinterStatus();
    }

    private void UpdateSelectedPrinterStatus()
    {
        if (_cmbPrinters == null || _cmbPrinters.SelectedItem == null) return;
        string printerName = _cmbPrinters.SelectedItem.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(printerName)) return;

        Task.Run(() =>
        {
            var (status, desc, isOffline, jobCount, port, driver) = WindowsPrinterHelper.GetPrinterDetailedStatus(printerName);
            try
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (isOffline)
                        {
                            _lblPrinterStatus.Text = $"Status: 🔴 Offline - {desc}";
                            _lblPrinterStatus.ForeColor = Color.Crimson;
                        }
                        else if (status == "error")
                        {
                            _lblPrinterStatus.Text = $"Status: ⚠️ Error - {desc}";
                            _lblPrinterStatus.ForeColor = Color.DarkOrange;
                        }
                        else if (status == "aktif")
                        {
                            _lblPrinterStatus.Text = $"Status: 🔵 Aktif - {desc}";
                            _lblPrinterStatus.ForeColor = Color.DodgerBlue;
                        }
                        else
                        {
                            _lblPrinterStatus.Text = $"Status: 🟢 Siap (Idle) - {desc}";
                            _lblPrinterStatus.ForeColor = Color.ForestGreen;
                        }
                    }));
                }
            }
            catch { }
        });
    }

    private void SetupLogsWatcher()
    {
        try
        {
            string dataDir = ConfigManager.GetDataDir();
            if (Directory.Exists(dataDir))
            {
                _logsWatcher = new FileSystemWatcher(dataDir, "logs.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true
                };
                _logsWatcher.Changed += OnLogsFileChanged;
                _logsWatcher.Created += OnLogsFileChanged;
            }
        }
        catch { }
    }

    private void OnLogsFileChanged(object sender, FileSystemEventArgs e)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() => SyncLogsFromDisk(forceReload: false)));
        }
        catch { }
    }

    private void LoadLogsData()
    {
        SyncLogsFromDisk(forceReload: true);
    }

    private void SyncLogsFromDisk(bool forceReload = false)
    {
        try
        {
            var logs = ConfigManager.LoadLogs();
            _lastLogsFileWriteUtc = ConfigManager.GetLogsLastWriteUtc();

            if (forceReload || _gridLogs.Rows.Count == 0)
            {
                _gridLogs.Rows.Clear();
                foreach (var item in logs)
                {
                    AddGridRow(item);
                }
                if (logs.Count > 0)
                {
                    _statusLabel.Text = $"Dokumen terakhir: {logs[0].Filename} - {logs[0].Status}";
                }
                return;
            }

            if (logs.Count == 0)
            {
                _gridLogs.Rows.Clear();
                return;
            }

            var existingFirst = _gridLogs.Rows[0];
            string existingTime = existingFirst.Cells["Time"].Value?.ToString() ?? "";
            string existingFile = existingFirst.Cells["Filename"].Value?.ToString() ?? "";

            if (logs[0].DisplayTime == existingTime && logs[0].Filename == existingFile)
            {
                return;
            }

            int newCount = 0;
            for (int i = 0; i < logs.Count; i++)
            {
                if (logs[i].DisplayTime == existingTime && logs[i].Filename == existingFile)
                {
                    break;
                }
                newCount++;
            }

            if (newCount >= logs.Count || newCount > 20)
            {
                _gridLogs.Rows.Clear();
                foreach (var item in logs)
                {
                    AddGridRow(item);
                }
            }
            else
            {
                for (int i = newCount - 1; i >= 0; i--)
                {
                    AddGridRow(logs[i], insertAtTop: true);
                }
            }

            while (_gridLogs.Rows.Count > 100)
            {
                _gridLogs.Rows.RemoveAt(_gridLogs.Rows.Count - 1);
            }

            _statusLabel.Text = $"Dokumen terakhir: {logs[0].Filename} - {logs[0].Status}";
        }
        catch { }
    }

    private void OnLogAdded(PrintLogItem item)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnLogAdded(item)));
            return;
        }

        SyncLogsFromDisk(forceReload: false);
    }

    private void AddGridRow(PrintLogItem item, bool insertAtTop = false)
    {
        DataGridViewRow row;
        if (insertAtTop)
        {
            _gridLogs.Rows.Insert(0, 1);
            row = _gridLogs.Rows[0];
        }
        else
        {
            int rowIdx = _gridLogs.Rows.Add();
            row = _gridLogs.Rows[rowIdx];
        }

        row.Cells["Time"].Value = item.DisplayTime;
        row.Cells["User"].Value = string.IsNullOrWhiteSpace(item.User) ? "-" : item.User;
        row.Cells["Filename"].Value = item.Filename;
        row.Cells["Pages"].Value = $"{item.Pages} hal";
        row.Cells["Printer"].Value = item.Printer;
        row.Cells["Status"].Value = item.Status;
        row.Cells["Message"].Value = item.Message;

        if (item.Status == "SUKSES")
        {
            row.Cells["Status"].Style.ForeColor = Color.ForestGreen;
            row.Cells["Status"].Style.Font = new Font(_gridLogs.Font, FontStyle.Bold);
        }
        else
        {
            row.Cells["Status"].Style.ForeColor = Color.Crimson;
            row.Cells["Status"].Style.Font = new Font(_gridLogs.Font, FontStyle.Bold);
        }
    }

    private void RefreshDiagnostics()
    {
        try
        {
            _diagTickCount++;
            if ((!Visible || WindowState == FormWindowState.Minimized) && _diagTickCount % 5 == 0)
            {
                MemoryHelper.TrimWorkingSet();
            }

            if (Visible && WindowState != FormWindowState.Minimized && _diagTickCount % 3 == 0)
            {
                UpdateSelectedPrinterStatus();
            }

            // Segarkan otomatis IP LAN, Tailscale, dan Funnel jika belum terdeteksi saat boot/restart
            bool networkIncomplete = string.IsNullOrWhiteSpace(_txtTailscaleIp.Text) ||
                                     string.IsNullOrWhiteSpace(_txtFunnelUrl.Text) ||
                                     _txtTailscaleIp.Text.StartsWith("(") ||
                                     _txtFunnelUrl.Text.StartsWith("(");
            if ((networkIncomplete && _diagTickCount % 2 == 0) || _diagTickCount % 10 == 0)
            {
                RefreshNetworkInfo();
            }

            DateTime currentLogWrite = ConfigManager.GetLogsLastWriteUtc();
            if (currentLogWrite != DateTime.MinValue && currentLogWrite != _lastLogsFileWriteUtc)
            {
                SyncLogsFromDisk(forceReload: false);
            }

            using var proc = Process.GetCurrentProcess();
            long memoryMb = proc.WorkingSet64 / (1024 * 1024);
            _ramLabel.Text = $"RAM: {memoryMb} MB";

            if (_server.IsRunning)
            {
                if (_server.IsExternalService)
                {
                    _lblStatusBadge.Text = "● BOOT SERVICE";
                    _lblStatusBadge.BackColor = Color.FromArgb(2, 132, 199); // Sky-600
                    if (_diagTickCount % 4 == 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            bool alive = await _server.RefreshExternalServiceStatusAsync();
                            if (!alive)
                            {
                                await _server.StartAsync(_server.ActivePort, takeOverExternal: true);
                            }
                        });
                    }
                }
                else
                {
                    _lblStatusBadge.Text = "● ONLINE";
                    _lblStatusBadge.BackColor = Color.FromArgb(16, 185, 129); // Emerald-500
                }
            }
            else
            {
                _lblStatusBadge.Text = "● OFFLINE";
                _lblStatusBadge.BackColor = Color.FromArgb(239, 68, 68);
            }
        }
        catch { }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern uint RegisterWindowMessage(string lpString);

    private static readonly uint WmShowWindow = RegisterWindowMessage("SIAP_PRINT_TAILSCALE_SHOW_WINDOW");

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmShowWindow)
        {
            ShowAndRestore();
            return;
        }
        base.WndProc(ref m);
    }

    public void ShowAndRestore()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        ShowInTaskbar = true;
        Opacity = 1;
        BringToFront();
        Activate();
    }

    public void ExitApplication()
    {
        _reallyExit = true;
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _statusTimer.Stop();
        try { _logsWatcher?.Dispose(); } catch { }
        _ = _server.StopAsync();
        Application.Exit();
    }
}
