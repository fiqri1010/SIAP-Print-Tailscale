using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SiapPrintServer;

/// <summary>
/// Dialog pembaruan aplikasi (in-app patch updater) dari GitHub Releases.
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

        Text = "Pembaruan Aplikasi — SIAP Print Tailscale";
        Size = new Size(520, 480);
        MinimumSize = new Size(480, 440);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        BackColor = Color.FromArgb(241, 245, 249);
        AutoScaleMode = AutoScaleMode.Dpi;
        if (appIcon != null) Icon = appIcon;

        // 1. Header
        var panelHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = Color.FromArgb(15, 23, 42)
        };

        var lblTitle = new Label
        {
            Text = "PEMBARUAN APLIKASI (PATCH OTOMATIS)",
            Font = new Font("Segoe UI", 11F, FontStyle.Bold),
            ForeColor = Color.White,
            Location = new Point(18, 11),
            AutoSize = true
        };

        var lblSubtitle = new Label
        {
            Text = $"Versi terpasang saat ini: v{AppUpdater.GetCurrentVersionString()}",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(148, 163, 184),
            Location = new Point(18, 35),
            AutoSize = true
        };

        panelHeader.Controls.AddRange(new Control[] { lblTitle, lblSubtitle });

        // 2. Footer
        var panelFooter = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Color.White
        };

        _btnInstall = new Button
        {
            Text = "Unduh & Pasang Patch",
            Location = new Point(16, 12),
            Size = new Size(185, 32),
            BackColor = Color.FromArgb(16, 185, 129), // Emerald-500
            ForeColor = Color.White,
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
            Location = new Point(209, 12),
            Size = new Size(98, 32),
            BackColor = Color.FromArgb(248, 250, 252)
        };
        _btnCheckAgain.Click += async (s, e) => await CheckForUpdateAsync();

        _btnClose = new Button
        {
            Text = "Tutup",
            Size = new Size(92, 32),
            Location = new Point(ClientSize.Width - 108, 12),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _btnClose.FlatAppearance.BorderSize = 0;
        _btnClose.Click += (s, e) => Close();

        panelFooter.Controls.AddRange(new Control[] { _btnInstall, _btnCheckAgain, _btnClose });

        // 3. Body
        var panelBody = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(16)
        };

        var cardInfo = new Panel
        {
            Location = new Point(16, 14),
            Size = new Size(ClientSize.Width - 32, 300),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.White
        };

        _lblVersionInfo = new Label
        {
            Location = new Point(14, 14),
            Size = new Size(cardInfo.Width - 28, 24),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 23, 42),
            Text = "Memeriksa pembaruan di GitHub Releases..."
        };

        var lblNotesHeader = new Label
        {
            Text = "CATATAN RILIS:",
            Location = new Point(14, 44),
            AutoSize = true,
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = Color.FromArgb(100, 116, 139)
        };

        _txtNotes = new TextBox
        {
            Location = new Point(14, 64),
            Size = new Size(cardInfo.Width - 28, 178),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(248, 250, 252),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            Text = "Menghubungi GitHub..."
        };

        _progressBar = new ProgressBar
        {
            Location = new Point(14, 252),
            Size = new Size(cardInfo.Width - 28, 16),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Visible = false
        };

        _lblStatus = new Label
        {
            Location = new Point(14, 272),
            Size = new Size(cardInfo.Width - 28, 20),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(71, 85, 105),
            Text = "Menyiapkan pemeriksaan..."
        };

        cardInfo.Controls.AddRange(new Control[] { _lblVersionInfo, lblNotesHeader, _txtNotes, _progressBar, _lblStatus });
        panelBody.Controls.Add(cardInfo);

        Controls.Add(panelBody);
        Controls.Add(panelFooter);
        Controls.Add(panelHeader);

        panelHeader.SendToBack();
        panelFooter.SendToBack();
        panelBody.BringToFront();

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

    private async Task CheckForUpdateAsync()
    {
        _btnCheckAgain.Enabled = false;
        _btnInstall.Enabled = false;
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
            _btnInstall.Enabled = false;
            return;
        }

        var rel = result.LatestRelease;
        string sizeMb = rel.AssetSize > 0 ? $"{rel.AssetSize / (1024.0 * 1024.0):F1} MB" : "ukuran tidak diketahui";
        _txtNotes.Text = string.IsNullOrWhiteSpace(rel.ReleaseNotes)
            ? "(Tidak ada catatan rilis)"
            : rel.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        if (result.HasUpdate)
        {
            _lblVersionInfo.Text = $"Pembaruan tersedia: {rel.TagName} (saat ini v{result.CurrentVersion})";
            _lblVersionInfo.ForeColor = Color.FromArgb(5, 150, 105);
            _lblStatus.Text = $"Siap unduh patch: {rel.AssetName} ({sizeMb})";
            _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
            _btnInstall.Text = rel.IsInstallerAsset ? "Unduh & Jalankan Setup" : "Unduh & Pasang Patch";
            _btnInstall.BackColor = Color.FromArgb(16, 185, 129);
            _btnInstall.Enabled = true;
        }
        else
        {
            _lblVersionInfo.Text = $"Aplikasi sudah versi terbaru (v{result.CurrentVersion})";
            _lblVersionInfo.ForeColor = Color.FromArgb(2, 132, 199);
            _lblStatus.Text = $"Rilis terbaru di GitHub: {rel.TagName}";
            _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
            _btnInstall.Enabled = false;
        }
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
        _btnInstall.Text = "Batalkan Unduhan";
        _btnInstall.BackColor = Color.Crimson;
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
                _btnInstall.Text = "Unduh & Pasang Patch";
                _btnInstall.BackColor = Color.FromArgb(16, 185, 129);
                _btnInstall.Enabled = _lastResult?.HasUpdate == true;
            }
        }
    }
}
