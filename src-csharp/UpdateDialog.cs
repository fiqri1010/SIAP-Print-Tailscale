using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiapPrintServer;

/// <summary>
/// Dialog pembaruan aplikasi (in-app patch updater) dari GitHub Releases.
/// Menggunakan layout Dock &amp; TableLayoutPanel penuh agar aman di semua skala DPI Windows.
/// </summary>
public sealed class UpdateDialog : Form
{
    private readonly Action _onReadyToExit;
    private readonly Label _lblVersionInfo;
    private readonly Label _lblStatus;
    private readonly TextBox _txtNotes;
    private readonly ProgressBar _progressBar;
    private readonly Button _btnInstall;
    private readonly Button _btnCheckAgain;
    private readonly Button _btnClose;

    private UpdateCheckResult? _lastResult;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading = false;

    public UpdateDialog(Action onReadyToExit, UpdateCheckResult? initialResult = null, Icon? appIcon = null)
    {
        _onReadyToExit = onReadyToExit;
        _lastResult = initialResult;

        SuspendLayout();

        Text = "Pembaruan Aplikasi — SIAP Print Tailscale";
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(560, 460);
        MinimumSize = new Size(500, 420);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(241, 245, 249);
        if (appIcon != null) Icon = appIcon;

        // 1. Header Bar
        var panelHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(18, 10, 18, 10)
        };

        var lblTitle = new Label
        {
            Text = "PEMBARUAN APLIKASI (PATCH OTOMATIS)",
            Font = new Font("Segoe UI", 11F, FontStyle.Bold),
            ForeColor = Color.White,
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft
        };

        var lblSubtitle = new Label
        {
            Text = $"Versi terpasang saat ini: v{AppUpdater.GetCurrentVersionString()}",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(148, 163, 184),
            Dock = DockStyle.Top,
            Height = 20,
            TextAlign = ContentAlignment.MiddleLeft
        };

        panelHeader.Controls.Add(lblSubtitle);
        panelHeader.Controls.Add(lblTitle);

        // 2. Footer Actions (TableLayoutPanel 4 kolom agar tombol kanan tidak pernah terpotong)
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

        _btnInstall = new Button
        {
            Text = "Unduh & Pasang Patch",
            UseMnemonic = false,
            Size = new Size(175, 34),
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.FromArgb(203, 213, 225),
            ForeColor = Color.FromArgb(100, 116, 139),
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            Enabled = false,
            Cursor = Cursors.Hand
        };
        _btnInstall.FlatAppearance.BorderSize = 0;
        _btnInstall.Click += async (s, e) => await HandleInstallOrCancelAsync();

        _btnCheckAgain = new Button
        {
            Text = "Cek Ulang",
            UseMnemonic = false,
            Size = new Size(100, 34),
            Margin = new Padding(0, 0, 8, 0),
            BackColor = Color.FromArgb(248, 250, 252),
            FlatStyle = FlatStyle.Standard
        };
        _btnCheckAgain.Click += async (s, e) => await CheckForUpdateAsync();

        _btnClose = new Button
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
        _btnClose.FlatAppearance.BorderSize = 0;
        _btnClose.Click += (s, e) => Close();

        panelFooter.Controls.Add(_btnInstall, 0, 0);
        panelFooter.Controls.Add(_btnCheckAgain, 1, 0);
        panelFooter.Controls.Add(new Panel { Dock = DockStyle.Fill }, 2, 0);
        panelFooter.Controls.Add(_btnClose, 3, 0);

        // 3. Body Container (100% Docked Card)
        var panelBody = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16)
        };

        var cardLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(16, 14, 16, 14),
            ColumnCount = 1,
            RowCount = 5
        };
        cardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        cardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Version Info
        cardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Notes Header
        cardLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // Notes TextBox
        cardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Progress Bar
        cardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Status Label

        _lblVersionInfo = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            Font = new Font("Segoe UI", 10F, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 23, 42),
            Text = "Memeriksa pembaruan di GitHub Releases..."
        };

        var lblNotesHeader = new Label
        {
            Text = "CATATAN RILIS:",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6),
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 116, 139)
        };

        _txtNotes = new TextBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10),
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(248, 250, 252),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(30, 41, 59),
            Text = "Menghubungi GitHub..."
        };

        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Height = 16,
            Margin = new Padding(0, 0, 0, 8),
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Visible = false
        };

        _lblStatus = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0),
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(71, 85, 105),
            Text = "Menyiapkan pemeriksaan..."
        };

        cardLayout.Controls.Add(_lblVersionInfo, 0, 0);
        cardLayout.Controls.Add(lblNotesHeader, 0, 1);
        cardLayout.Controls.Add(_txtNotes, 0, 2);
        cardLayout.Controls.Add(_progressBar, 0, 3);
        cardLayout.Controls.Add(_lblStatus, 0, 4);

        panelBody.Controls.Add(cardLayout);

        Controls.Add(panelBody);
        Controls.Add(panelFooter);
        Controls.Add(panelHeader);

        panelHeader.SendToBack();
        panelFooter.SendToBack();
        panelBody.BringToFront();

        ResumeLayout(false);

        Shown += async (s, e) =>
        {
            if (_lastResult != null && _lastResult.Success)
            {
                ApplyCheckResult(_lastResult);
            }
            else
            {
                await CheckForUpdateAsync();
            }
        };

        FormClosing += (s, e) =>
        {
            if (_isDownloading)
            {
                _downloadCts?.Cancel();
            }
        };
    }

    private void SetInstallButtonState(bool enabled, string text, Color? activeColor = null)
    {
        _btnInstall.Text = text;
        _btnInstall.Enabled = enabled;
        if (enabled)
        {
            _btnInstall.BackColor = activeColor ?? Color.FromArgb(16, 185, 129);
            _btnInstall.ForeColor = Color.White;
        }
        else
        {
            _btnInstall.BackColor = Color.FromArgb(203, 213, 225);
            _btnInstall.ForeColor = Color.FromArgb(100, 116, 139);
        }
    }

    private async Task CheckForUpdateAsync()
    {
        _btnCheckAgain.Enabled = false;
        SetInstallButtonState(false, "Unduh & Pasang Patch");
        _progressBar.Visible = false;
        _lblVersionInfo.Text = "Memeriksa pembaruan di GitHub Releases...";
        _lblVersionInfo.ForeColor = Color.FromArgb(15, 23, 42);
        _lblStatus.Text = "Menghubungi api.github.com...";
        _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);

        var result = await AppUpdater.CheckForUpdateAsync();
        if (IsDisposed) return;

        _lastResult = result;
        ApplyCheckResult(result);
        _btnCheckAgain.Enabled = true;
    }

    private void ApplyCheckResult(UpdateCheckResult result)
    {
        if (!result.Success || result.LatestRelease == null)
        {
            _lblVersionInfo.Text = "Gagal memeriksa pembaruan";
            _lblVersionInfo.ForeColor = Color.Crimson;
            _txtNotes.Text = result.ErrorMessage;
            _lblStatus.Text = "Pastikan PC terhubung ke internet lalu klik Cek Ulang.";
            _lblStatus.ForeColor = Color.Crimson;
            SetInstallButtonState(false, "Unduh & Pasang Patch");
            return;
        }

        var rel = result.LatestRelease;
        string sizeMb = rel.AssetSize > 0 ? $"{rel.AssetSize / (1024.0 * 1024.0):F1} MB" : "ukuran tidak diketahui";
        _txtNotes.Text = FormatReleaseNotes(rel.ReleaseNotes);
        _txtNotes.SelectionStart = 0;
        _txtNotes.SelectionLength = 0;

        if (result.HasUpdate)
        {
            _lblVersionInfo.Text = $"Pembaruan tersedia: {rel.TagName} (saat ini v{result.CurrentVersion})";
            _lblVersionInfo.ForeColor = Color.FromArgb(5, 150, 105);
            _lblStatus.Text = $"Siap unduh patch: {rel.AssetName} ({sizeMb})";
            _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
            SetInstallButtonState(true, rel.IsInstallerAsset ? "Unduh & Jalankan Setup" : "Unduh & Pasang Patch");
        }
        else
        {
            _lblVersionInfo.Text = $"Aplikasi sudah versi terbaru (v{result.CurrentVersion})";
            _lblVersionInfo.ForeColor = Color.FromArgb(2, 132, 199);
            _lblStatus.Text = $"Rilis terbaru di GitHub: {rel.TagName}";
            _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
            SetInstallButtonState(false, "Sudah Terbaru");
        }
    }

    private static string FormatReleaseNotes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "(Tidak ada catatan rilis)";

        string text = raw.Replace("\r\n", "\n");
        // Hapus karakter kontrol tak terlihat selain newline/tab
        text = Regex.Replace(text, @"[\x00-\x08\x0B\x0C\x0E-\x1F]", "");
        // Hapus garis pemisah markdown ---
        text = Regex.Replace(text, @"^\s*---+\s*$", "", RegexOptions.Multiline);
        // Ubah heading markdown (# / ## / ###) menjadi judul rapi
        text = Regex.Replace(text, @"^#{1,3}\s*", "", RegexOptions.Multiline);
        // Hapus prefix blockquote >
        text = Regex.Replace(text, @"^>\s*", "", RegexOptions.Multiline);
        // Hapus bold **...**, italic *...*, dan inline code `...`
        text = text.Replace("**", "").Replace("`", "");
        // Ubah bullet "- " menjadi "• "
        text = Regex.Replace(text, @"^\s*-\s+", "• ", RegexOptions.Multiline);
        // Rapikan baris kosong berlebih
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();

        return text.Replace("\n", Environment.NewLine);
    }

    private async Task HandleInstallOrCancelAsync()
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        var rel = _lastResult?.LatestRelease;
        if (rel == null) return;

        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        _btnCheckAgain.Enabled = false;
        _btnClose.Enabled = false;
        SetInstallButtonState(true, "Batalkan Unduhan", Color.Crimson);
        _progressBar.Value = 0;
        _progressBar.Visible = true;
        _lblStatus.Text = $"Mengunduh {rel.AssetName}...";
        _lblStatus.ForeColor = Color.FromArgb(2, 132, 199);

        try
        {
            var progress = new Progress<DownloadProgressInfo>(p =>
            {
                if (IsDisposed) return;
                _progressBar.Value = p.Percentage;
                double dlMb = p.BytesDownloaded / (1024.0 * 1024.0);
                double totMb = p.TotalBytes / (1024.0 * 1024.0);
                _lblStatus.Text = p.TotalBytes > 0
                    ? $"Mengunduh patch: {dlMb:F1} MB / {totMb:F1} MB ({p.Percentage}%)"
                    : $"Mengunduh patch: {dlMb:F1} MB...";
            });

            string downloadedPath = await AppUpdater.DownloadUpdateAsync(rel, progress, _downloadCts.Token);
            if (IsDisposed) return;

            _progressBar.Value = 100;
            _lblStatus.Text = "Unduhan selesai. Menerapkan patch dan memulai ulang...";
            _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);

            var (ok, msg) = AppUpdater.ApplyUpdateAndRestart(downloadedPath, rel.IsInstallerAsset);
            if (!ok)
            {
                MessageBox.Show(this, msg, "Pembaruan Gagal", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _lblStatus.Text = msg;
                _lblStatus.ForeColor = Color.Crimson;
                return;
            }

            _isDownloading = false;
            DialogResult = DialogResult.OK;
            Close();
            _onReadyToExit();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
            {
                _lblStatus.Text = "Unduhan dibatalkan.";
                _lblStatus.ForeColor = Color.DarkOrange;
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _lblStatus.Text = $"Gagal mengunduh patch: {ex.Message}";
                _lblStatus.ForeColor = Color.Crimson;
                MessageBox.Show(this, $"Gagal mengunduh pembaruan:\n{ex.Message}", "Pembaruan Gagal", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _isDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;

            if (!IsDisposed)
            {
                _btnCheckAgain.Enabled = true;
                _btnClose.Enabled = true;
                bool hasUpd = _lastResult?.HasUpdate == true;
                SetInstallButtonState(hasUpd, hasUpd ? "Unduh & Pasang Patch" : "Sudah Terbaru");
            }
        }
    }
}
