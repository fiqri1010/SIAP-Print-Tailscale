using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiapPrintServer;

/// <summary>
/// Dialog penampil QR Code yang memuat seluruh konfigurasi jaringan &amp; printer SIAP Print
/// untuk dipindai oleh perangkat mobile (SIAP NEO).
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

        Text = "QR Code Pengaturan Jaringan — SIAP Print Tailscale";
        Size = new Size(460, 620);
        MinimumSize = new Size(440, 590);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        BackColor = Color.FromArgb(241, 245, 249); // Slate-100
        AutoScaleMode = AutoScaleMode.Dpi;
        if (appIcon != null) Icon = appIcon;

        // 1. Header Bar
        var panelHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = Color.FromArgb(15, 23, 42) // Slate-900
        };

        var lblTitle = new Label
        {
            Text = "QR PENGATURAN MOBILE",
            Font = new Font("Segoe UI", 11.5F, FontStyle.Bold),
            ForeColor = Color.White,
            Location = new Point(18, 11),
            AutoSize = true
        };

        var lblSubtitle = new Label
        {
            Text = "Pindai QR ini di HP untuk menyalin seluruh setting jaringan & printer",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(148, 163, 184),
            Location = new Point(18, 35),
            AutoSize = true
        };

        panelHeader.Controls.Add(lblTitle);
        panelHeader.Controls.Add(lblSubtitle);

        // 2. Footer Actions
        var panelFooter = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Color.White,
            Padding = new Padding(16, 12, 16, 12)
        };

        _btnCopyJson = new Button
        {
            Text = "Salin JSON Setting",
            Location = new Point(16, 12),
            Size = new Size(145, 32),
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
            Location = new Point(169, 12),
            Size = new Size(110, 32),
            BackColor = Color.FromArgb(248, 250, 252)
        };
        _btnRefresh.Click += async (s, e) => await LoadAndRenderQrAsync();

        var btnClose = new Button
        {
            Text = "Tutup",
            Size = new Size(92, 32),
            Location = new Point(ClientSize.Width - 108, 12),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        btnClose.FlatAppearance.BorderSize = 0;
        btnClose.Click += (s, e) => Close();

        panelFooter.Controls.AddRange(new Control[] { _btnCopyJson, _btnRefresh, btnClose });

        // 3. Body Container
        var panelBody = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16)
        };

        // Card QR Code
        var cardQr = new Panel
        {
            Location = new Point(16, 14),
            Size = new Size(ClientSize.Width - 32, 290),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.White
        };

        _picQr = new SharpPictureBox
        {
            Size = new Size(256, 256),
            Location = new Point((cardQr.Width - 256) / 2, 17),
            Anchor = AnchorStyles.Top,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White
        };
        cardQr.Controls.Add(_picQr);

        // Card Ringkasan Setting
        var cardSummary = new Panel
        {
            Location = new Point(16, 316),
            Size = new Size(ClientSize.Width - 32, 132),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.White
        };

        var lblSumHeader = new Label
        {
            Text = "PENGATURAN YANG DISALIN KE PERANGKAT MOBILE",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 116, 139),
            Location = new Point(12, 10),
            AutoSize = true
        };

        _lblSummary = new Label
        {
            Location = new Point(12, 30),
            Size = new Size(cardSummary.Width - 24, 94),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Consolas", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(30, 41, 59),
            Text = "Memuat konfigurasi jaringan..."
        };

        cardSummary.Controls.Add(lblSumHeader);
        cardSummary.Controls.Add(_lblSummary);

        _lblStatus = new Label
        {
            Location = new Point(16, 456),
            Size = new Size(ClientSize.Width - 32, 22),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(71, 85, 105),
            Text = "Menyiapkan QR Code..."
        };

        panelBody.Controls.AddRange(new Control[] { cardQr, cardSummary, _lblStatus });

        Controls.Add(panelBody);
        Controls.Add(panelFooter);
        Controls.Add(panelHeader);

        panelHeader.SendToBack();
        panelFooter.SendToBack();
        panelBody.BringToFront();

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
                $"PC / Host  : {payload.Hostname}  (Port {payload.Port}, Mode: {payload.Mode})\n" +
                $"Funnel URL : {funnelDisplay}\n" +
                $"Tailscale  : {tsDisplay}\n" +
                $"IP Lokal   : {lanDisplay}\n" +
                $"Printer    : {prnDisplay}";

            _lblStatus.Text = $"✔ QR siap dipindai ({_currentJson.Length} byte, format siap-print-config v{payload.SchemaVersion}).";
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
