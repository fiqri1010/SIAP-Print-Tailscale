using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiapPrintServer;

/// <summary>
/// Dialog penampil QR Code yang memuat seluruh konfigurasi jaringan &amp; printer SIAP Print
/// untuk dipindai oleh perangkat mobile (SIAP NEO / Android Print Service).
/// Menggunakan layout Dock &amp; TableLayoutPanel penuh agar aman di semua skala DPI Windows.
/// </summary>
public sealed class QrConfigDialog : Form
{
    private readonly Func<Task<MobileQrConfigPayload>> _payloadLoader;
    private readonly SharpPictureBox _picQr;
    private readonly Label _lblSummary;
    private readonly Label _lblStatus;
    private readonly Button _btnCopyJson;
    private readonly Button _btnRefresh;

    private string _currentJson = "";
    private Bitmap? _currentBitmap;

    public QrConfigDialog(Func<Task<MobileQrConfigPayload>> payloadLoader, Icon? appIcon = null)
    {
        _payloadLoader = payloadLoader;

        SuspendLayout();

        Text = "QR Code Pengaturan Jaringan — SIAP Print Tailscale";
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(490, 610);
        MinimumSize = new Size(460, 580);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(241, 245, 249); // Slate-100
        if (appIcon != null) Icon = appIcon;

        // 1. Header Bar
        var panelHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = Color.FromArgb(15, 23, 42), // Slate-900
            Padding = new Padding(18, 10, 18, 10)
        };

        var lblTitle = new Label
        {
            Text = "QR PENGATURAN MOBILE",
            Font = new Font("Segoe UI", 11F, FontStyle.Bold),
            ForeColor = Color.White,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft
        };

        var lblSubtitle = new Label
        {
            Text = "Pindai QR ini di HP untuk menyalin seluruh setting jaringan & printer",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(148, 163, 184),
            Dock = DockStyle.Top,
            Height = 20,
            TextAlign = ContentAlignment.MiddleLeft
        };

        panelHeader.Controls.Add(lblSubtitle);
        panelHeader.Controls.Add(lblTitle);

        // 2. Footer Actions (TableLayoutPanel 4 kolom agar tidak pernah terpotong di DPI tinggi)
        var panelFooter = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Color.White,
            Padding = new Padding(16, 11, 16, 11),
            ColumnCount = 4,
            RowCount = 1
        };
        panelFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panelFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelFooter.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _btnCopyJson = new Button
        {
            Text = "Salin JSON Setting",
            UseMnemonic = false,
            Size = new Size(145, 34),
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.FromArgb(248, 250, 252),
            Enabled = false
        };
        _btnCopyJson.Click += (s, e) =>
        {
            if (!string.IsNullOrWhiteSpace(_currentJson))
            {
                Clipboard.SetText(_currentJson);
                if (_lblStatus != null)
                {
                    _lblStatus.Text = "✔ JSON pengaturan berhasil disalin ke clipboard.";
                    _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
                }
            }
        };

        _btnRefresh = new Button
        {
            Text = "Segarkan QR",
            UseMnemonic = false,
            Size = new Size(110, 34),
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.FromArgb(248, 250, 252)
        };
        _btnRefresh.Click += async (s, e) => await LoadAndRenderQrAsync();

        var btnClose = new Button
        {
            Text = "Tutup",
            UseMnemonic = false,
            Size = new Size(92, 34),
            Margin = new Padding(0),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
        btnClose.FlatAppearance.BorderSize = 0;
        btnClose.Click += (s, e) => Close();

        panelFooter.Controls.Add(_btnCopyJson, 0, 0);
        panelFooter.Controls.Add(_btnRefresh, 1, 0);
        panelFooter.Controls.Add(new Panel { Dock = DockStyle.Fill }, 2, 0);
        panelFooter.Controls.Add(btnClose, 3, 0);

        // 3. Body Container (TableLayoutPanel 4 baris: Card QR, Card Summary, Link APK, Status)
        var bodyLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16, 14, 16, 10),
            ColumnCount = 1,
            RowCount = 4
        };
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // Card QR
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Card Summary
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Link Unduh APK Roux
        bodyLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Status Label

        // Card QR Code
        var cardQr = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(14),
            Margin = new Padding(0, 0, 0, 12)
        };

        _picQr = new SharpPictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White
        };
        cardQr.Controls.Add(_picQr);

        // Card Ringkasan Setting
        var cardSummary = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Color.White,
            Padding = new Padding(14, 12, 14, 12),
            Margin = new Padding(0, 0, 0, 10)
        };

        var lblSumHeader = new Label
        {
            Text = "PENGATURAN YANG DISALIN KE PERANGKAT MOBILE",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 116, 139),
            Dock = DockStyle.Top,
            Height = 20
        };

        _lblSummary = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            MaximumSize = new Size(430, 0),
            Padding = new Padding(0, 4, 0, 0),
            Font = new Font("Consolas", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(30, 41, 59),
            Text = "Memuat konfigurasi jaringan..."
        };

        cardSummary.Controls.Add(_lblSummary);
        cardSummary.Controls.Add(lblSumHeader);

        var lnkApk = new LinkLabel
        {
            Text = "Unduh APK Android: Roux Print Service (GitHub Releases)",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6),
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            LinkColor = Color.FromArgb(155, 35, 53),
            ActiveLinkColor = Color.FromArgb(122, 26, 41)
        };
        lnkApk.LinkClicked += (s, e) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/fiqri1010/SIAP-Print-Android/releases/latest",
                    UseShellExecute = true
                });
            }
            catch { }
        };

        _lblStatus = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0),
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(71, 85, 105),
            Text = "Menyiapkan QR Code..."
        };

        bodyLayout.Controls.Add(cardQr, 0, 0);
        bodyLayout.Controls.Add(cardSummary, 0, 1);
        bodyLayout.Controls.Add(lnkApk, 0, 2);
        bodyLayout.Controls.Add(_lblStatus, 0, 3);

        Controls.Add(bodyLayout);
        Controls.Add(panelFooter);
        Controls.Add(panelHeader);

        panelHeader.SendToBack();
        panelFooter.SendToBack();
        bodyLayout.BringToFront();

        ResumeLayout(false);

        Shown += async (s, e) => await LoadAndRenderQrAsync();
        FormClosed += (s, e) =>
        {
            _picQr.Image = null;
            _currentBitmap?.Dispose();
            _currentBitmap = null;
        };
    }

    private async Task LoadAndRenderQrAsync()
    {
        _btnRefresh.Enabled = false;
        _btnCopyJson.Enabled = false;
        _lblStatus.Text = "Mengambil data jaringan & printer terbaru...";
        _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);

        try
        {
            var payload = await _payloadLoader();
            _currentJson = JsonSerializer.Serialize(payload);

            var bmp = await Task.Run(() => QrCodeGenerator.RenderBitmap(_currentJson, pixelsPerModule: 6, quietZoneModules: 4));

            if (IsDisposed)
            {
                bmp.Dispose();
                return;
            }

            var oldBmp = _currentBitmap;
            _currentBitmap = bmp;
            _picQr.Image = bmp;
            oldBmp?.Dispose();

            string funnelDisplay = string.IsNullOrWhiteSpace(payload.FunnelUrl) ? "(belum aktif)" : payload.FunnelUrl;
            string tsDisplay = string.IsNullOrWhiteSpace(payload.TailscaleIp) ? "(tidak aktif)" : payload.TailscaleIp;
            string lanDisplay = string.IsNullOrWhiteSpace(payload.LanIp) ? "(tidak terdeteksi)" : payload.LanIp;
            string prnDisplay = string.IsNullOrWhiteSpace(payload.PrinterName) ? "(default server)" : payload.PrinterName;

            _lblSummary.Text =
                $"PC / Host  : {payload.Hostname} (Port {payload.Port}, {payload.Mode})\n" +
                $"Funnel URL : {funnelDisplay}\n" +
                $"Tailscale  : {tsDisplay}\n" +
                $"IP Lokal   : {lanDisplay}\n" +
                $"Printer    : {prnDisplay}";

            _lblStatus.Text = $"✔ QR siap dipindai ({_currentJson.Length} byte, siap-print-config v{payload.SchemaVersion}).";
            _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
            _btnCopyJson.Enabled = true;
        }
        catch (Exception ex)
        {
            _lblStatus.Text = $"Gagal membuat QR Code: {ex.Message}";
            _lblStatus.ForeColor = Color.Crimson;
        }
        finally
        {
            if (!IsDisposed)
            {
                _btnRefresh.Enabled = true;
            }
        }
    }

    /// <summary>
    /// PictureBox khusus dengan InterpolationMode.NearestNeighbor agar modul QR tetap tajam saat di-scale.
    /// </summary>
    private sealed class SharpPictureBox : PictureBox
    {
        protected override void OnPaint(PaintEventArgs pe)
        {
            pe.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            pe.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            base.OnPaint(pe);
        }
    }
}
