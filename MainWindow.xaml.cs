using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PspVideoConverter.Models;
using PspVideoConverter.Services;

namespace PspVideoConverter;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv", ".flv", ".m4v", ".ts", ".mts", ".m2ts", ".mpg", ".mpeg", ".3gp", ".ogv"
    };

    private readonly ObservableCollection<VideoQueueItem> _queue = new();
    private readonly FfmpegLocator _ffmpegLocator = new();
    private readonly PspEncoderService _encoderService;

    private CancellationTokenSource? _cts;
    private bool _isConverting;
    private bool _suppressPresetEvent;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => EnableDarkTitleBar();

        _encoderService = new PspEncoderService(_ffmpegLocator);
        QueueItemsControl.ItemsSource = _queue;

        // Default output directory
        var defaultOut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "PSP_Videos");
        TxtOutputDir.Text = defaultOut;

        // Initialize ComboBoxes cleanly
        _suppressPresetEvent = true;
        CmbPreset.SelectedIndex = 0; // HighQuality
        CmbAspectMode.SelectedIndex = 0; // Auto
        CmbAudioBitrate.SelectedIndex = 1; // 128 kbps
        CmbFrameRate.SelectedIndex = 0; // 29.97 fps
        CmbNamingMode.SelectedIndex = 0; // AppendPspSuffix
        _suppressPresetEvent = false;

        DetectAndDisplayFfmpeg();
        UpdateQueueVisibility();
        UpdateOverallSummary();
    }

    private void EnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useDark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int captionColor = 0x001E120A; // BGR for #0A121E
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11)
        }
        catch { }
    }

    private void DetectAndDisplayFfmpeg(string? customPath = null)
    {
        _ffmpegLocator.Detect(customPath);
        if (_ffmpegLocator.IsAvailable)
        {
            FfmpegStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            TxtFfmpegStatus.Text = "FFmpeg 検出済み";
            BtnFfmpegStatus.ToolTip = $"FFmpeg: {_ffmpegLocator.FfmpegPath}\nクリックで別の ffmpeg.exe を選択";
            AppendLog($"FFmpeg 検出: {_ffmpegLocator.FfmpegPath}");
        }
        else
        {
            FfmpegStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtFfmpegStatus.Text = "FFmpeg 未検出 (選択)";
            BtnFfmpegStatus.ToolTip = "ffmpeg.exe が見つかりません。クリックして指定してください。";
            AppendLog("[警告] FFmpeg が見つかりませんでした。右上のボタンから ffmpeg.exe を指定してください。");
        }
    }

    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var added = new List<VideoQueueItem>();
        var existingPaths = new HashSet<string>(_queue.Select(q => q.InputPath), StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in paths)
        {
            if (Directory.Exists(rawPath))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(rawPath, "*.*", SearchOption.AllDirectories))
                    {
                        if (SupportedExtensions.Contains(Path.GetExtension(file)) && existingPaths.Add(file))
                        {
                            var item = new VideoQueueItem(file);
                            _queue.Add(item);
                            added.Add(item);
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppendLog($"[警告] フォルダ読み込みエラー: {ex.Message}");
                }
            }
            else if (File.Exists(rawPath))
            {
                if (SupportedExtensions.Contains(Path.GetExtension(rawPath)) && existingPaths.Add(rawPath))
                {
                    var item = new VideoQueueItem(rawPath);
                    _queue.Add(item);
                    added.Add(item);
                }
            }
        }

        UpdateQueueVisibility();
        UpdateOverallSummary();

        // Probe metadata asynchronously in background
        foreach (var item in added)
        {
            item.Status = QueueItemStatus.Probing;
            item.StatusMessage = "解析中...";
            try
            {
                var info = await _encoderService.ProbeAsync(item.InputPath);
                item.ProbeInfo = info;
                item.Status = QueueItemStatus.Pending;
                item.StatusMessage = "待機中";
            }
            catch
            {
                item.Status = QueueItemStatus.Pending;
                item.StatusMessage = "待機中";
            }
        }
    }

    private PspEncodeOptions BuildCurrentOptions()
    {
        var presetTag = (CmbPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "HighQuality";
        var aspectTag = (CmbAspectMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Auto";
        var namingTag = (CmbNamingMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "AppendPspSuffix";
        var audioTag = (CmbAudioBitrate.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "128";
        var fpsTag = (CmbFrameRate.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "30000/1001";

        var vBitrate = (int)Math.Round(SldVideoBitrate.Value);
        var aBitrate = int.TryParse(audioTag, out var ab) ? ab : 128;

        return new PspEncodeOptions
        {
            Preset = Enum.TryParse<PspPreset>(presetTag, out var p) ? p : PspPreset.Custom,
            AspectMode = Enum.TryParse<AspectMode>(aspectTag, out var am) ? am : AspectMode.Auto,
            NamingMode = Enum.TryParse<OutputNamingMode>(namingTag, out var nm) ? nm : OutputNamingMode.AppendPspSuffix,
            VideoBitrateKbps = vBitrate,
            MaxBitrateKbps = Math.Min(2500, (int)(vBitrate * 1.5)),
            AudioBitrateKbps = aBitrate,
            FrameRate = fpsTag,
            UseBaselineProfile = ChkBaseline.IsChecked == true,
            GenerateThumbnail = ChkGenerateThm.IsChecked == true,
            NormalizeAudio = ChkNormalizeAudio.IsChecked == true,
            UseSourceFolderAsOutput = ChkSameAsSource.IsChecked == true,
            OutputDirectory = TxtOutputDir.Text.Trim()
        };
    }

    // --- UI Event Handlers ---

    private async void BtnAddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "PSP形式に変換する動画ファイルを選択",
            Multiselect = true,
            Filter = "動画ファイル|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.wmv;*.flv;*.m4v;*.ts;*.mts;*.m2ts;*.mpg;*.mpeg;*.3gp|すべてのファイル|*.*"
        };

        if (dlg.ShowDialog(this) == true)
        {
            await AddFilesAsync(dlg.FileNames);
        }
    }

    private async void BtnAddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "動画が入っているフォルダを選択"
        };

        if (dlg.ShowDialog(this) == true)
        {
            await AddFilesAsync(new[] { dlg.FolderName });
        }
    }

    private void BtnClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        var done = _queue.Where(i => i.Status == QueueItemStatus.Completed).ToList();
        foreach (var item in done)
            _queue.Remove(item);
        UpdateQueueVisibility();
        UpdateOverallSummary();
    }

    private void BtnClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isConverting) return;
        _queue.Clear();
        UpdateQueueVisibility();
        UpdateOverallSummary();
    }

    private void BtnRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isConverting) return;
        if (sender is Button { Tag: VideoQueueItem item })
        {
            _queue.Remove(item);
            UpdateQueueVisibility();
            UpdateOverallSummary();
        }
    }

    private void BtnOpenItemOutput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: VideoQueueItem item } && !string.IsNullOrWhiteSpace(item.OutputMp4Path) && File.Exists(item.OutputMp4Path))
        {
            Process.Start("explorer.exe", $"/select,\"{item.OutputMp4Path}\"");
        }
    }

    private void BtnSelectFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "ffmpeg.exe を選択",
            Filter = "FFmpeg 実行ファイル|ffmpeg.exe|実行ファイル|*.exe"
        };

        if (dlg.ShowDialog(this) == true)
        {
            DetectAndDisplayFfmpeg(dlg.FileName);
        }
    }

    private void BtnDetectPsp_Click(object sender, RoutedEventArgs e)
    {
        var drives = PspDriveDetector.DetectPspDrives();
        if (drives.Count == 0)
        {
            MessageBox.Show(
                this,
                "PSP またはメモリースティックが検出されませんでした。\n\nPSPをUSB接続モードにするか、メモリースティック（microSD）をPCに差し込んでから再度お試しください。\n（ドライブ直下に PSP または VIDEO フォルダがあるリムーバブルディスクを検出します）",
                "PSPドライブ検出",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var first = drives[0];
        var result = MessageBox.Show(
            this,
            $"PSPドライブを検出しました！\n\n{first.DisplayName}\n出力先: {first.VideoFolderPath}\n\nこの VIDEO フォルダを出力先に設定しますか？",
            "PSPドライブ検出",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            ChkSameAsSource.IsChecked = false;
            TxtOutputDir.Text = first.VideoFolderPath;
            AppendLog($"PSP出力先を設定: {first.VideoFolderPath}");
        }
    }

    private void BtnBrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "変換後の保存先フォルダを選択",
            InitialDirectory = Directory.Exists(TxtOutputDir.Text) ? TxtOutputDir.Text : ""
        };

        if (dlg.ShowDialog(this) == true)
        {
            TxtOutputDir.Text = dlg.FolderName;
        }
    }

    private void BtnOpenOutput_Click(object sender, RoutedEventArgs e)
    {
        var dir = TxtOutputDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start("explorer.exe", $"\"{dir}\"");
    }

    private void ChkSameAsSource_Changed(object sender, RoutedEventArgs e)
    {
        var same = ChkSameAsSource.IsChecked == true;
        TxtOutputDir.IsEnabled = !same;
        BtnBrowseOutput.IsEnabled = !same;
    }

    private void CmbPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetEvent) return;
        var tag = (CmbPreset.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (!Enum.TryParse<PspPreset>(tag, out var preset) || preset == PspPreset.Custom)
            return;

        var temp = new PspEncodeOptions();
        temp.ApplyPreset(preset);

        _suppressPresetEvent = true;
        SldVideoBitrate.Value = temp.VideoBitrateKbps;
        TxtVideoBitrateValue.Text = $"{temp.VideoBitrateKbps} kbps";
        SelectComboByTag(CmbAudioBitrate, temp.AudioBitrateKbps.ToString());
        SelectComboByTag(CmbFrameRate, temp.FrameRate);
        ChkBaseline.IsChecked = temp.UseBaselineProfile;
        _suppressPresetEvent = false;
    }

    private void SldVideoBitrate_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtVideoBitrateValue is not null)
            TxtVideoBitrateValue.Text = $"{(int)Math.Round(e.NewValue)} kbps";

        if (!_suppressPresetEvent)
            SelectPresetCustom();
    }

    private void CustomSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressPresetEvent)
            SelectPresetCustom();
    }

    private void SelectPresetCustom()
    {
        _suppressPresetEvent = true;
        SelectComboByTag(CmbPreset, "Custom");
        _suppressPresetEvent = false;
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    // --- Drag & Drop ---

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DragOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DragOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            await AddFilesAsync(files);
        }
    }

    // --- Conversion Workflow ---

    private async void BtnStartConvert_Click(object sender, RoutedEventArgs e)
    {
        if (_isConverting) return;

        if (!_ffmpegLocator.IsAvailable)
        {
            MessageBox.Show(this, "FFmpeg が見つかりません。右上の「FFmpeg 未検出」ボタンから ffmpeg.exe を指定してください。",
                "FFmpeg が必要です", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var targets = _queue.Where(i => i.Status != QueueItemStatus.Completed).ToList();
        if (targets.Count == 0)
        {
            if (_queue.Count == 0)
            {
                MessageBox.Show(this, "変換する動画ファイルを追加してください。", "キューが空です",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            // Re-convert completed items if user explicitly clicks convert again
            targets = _queue.ToList();
        }

        var options = BuildCurrentOptions();
        SetConvertingState(true);
        _cts = new CancellationTokenSource();

        int completedCount = 0;
        int failedCount = 0;
        int totalCount = targets.Count;
        int maqIndex = 1;

        AppendLog($"=== 変換開始 ({totalCount} 件) | 映像:{options.VideoBitrateKbps}kbps 音声:{options.AudioBitrateKbps}kbps FPS:{options.FrameRate} ===");

        try
        {
            for (int idx = 0; idx < totalCount; idx++)
            {
                _cts.Token.ThrowIfCancellationRequested();

                var item = targets[idx];
                item.Status = QueueItemStatus.Converting;
                item.ProgressPercent = 0;
                item.StatusMessage = "変換中 0%";

                int currentIdx = idx;
                var progress = new Progress<ConversionProgressReport>(report =>
                {
                    item.ProgressPercent = report.Percent;
                    var speedPart = string.IsNullOrWhiteSpace(report.Speed) ? "" : $" ({report.Speed})";
                    item.StatusMessage = $"変換中 {report.Percent:F0}%{speedPart}";

                    var overallPct = ((currentIdx + (report.Percent / 100.0)) / totalCount) * 100.0;
                    PrgOverall.Value = overallPct;
                    TxtOverallPercent.Text = $"{overallPct:F0}%";

                    var etaStr = report.EstimatedRemaining is { } eta
                        ? $" · 残り約 {(int)eta.TotalMinutes}:{eta.Seconds:D2}"
                        : "";
                    TxtOverallStatus.Text = $"変換中 ({currentIdx + 1}/{totalCount}): {item.FileName}{etaStr}";
                });

                try
                {
                    var (mp4Path, thmPath) = await _encoderService.ConvertAsync(
                        item,
                        options,
                        maqIndex++,
                        progress,
                        line => Dispatcher.Invoke(() => AppendLog(line)),
                        _cts.Token);

                    item.OutputMp4Path = mp4Path;
                    item.OutputThmPath = thmPath;
                    item.OutputSizeBytes = File.Exists(mp4Path) ? new FileInfo(mp4Path).Length : 0;
                    item.ProgressPercent = 100;
                    item.Status = QueueItemStatus.Completed;
                    var mb = item.OutputSizeBytes / (1024.0 * 1024.0);
                    item.StatusMessage = $"完了 ({mb:F1} MB)";
                    completedCount++;
                    AppendLog($"完了: {mp4Path}");
                }
                catch (OperationCanceledException)
                {
                    item.Status = QueueItemStatus.Cancelled;
                    item.StatusMessage = "キャンセル";
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = QueueItemStatus.Failed;
                    item.StatusMessage = "エラー";
                    failedCount++;
                    AppendLog($"[失敗] {item.FileName}: {ex.Message}");
                }
            }

            PrgOverall.Value = 100;
            TxtOverallPercent.Text = "100%";
            TxtOverallStatus.Text = failedCount == 0
                ? $"変換完了: {completedCount} 件の動画をPSP形式に変換しました！"
                : $"完了: {completedCount} 件成功 / {failedCount} 件失敗（詳細ログを確認してください）";
        }
        catch (OperationCanceledException)
        {
            TxtOverallStatus.Text = $"変換をキャンセルしました（完了: {completedCount} 件）";
            AppendLog("=== ユーザーにより変換がキャンセルされました ===");
        }
        finally
        {
            SetConvertingState(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        BtnCancel.IsEnabled = false;
        TxtOverallStatus.Text = "キャンセル中...";
    }

    private void SetConvertingState(bool converting)
    {
        _isConverting = converting;
        BtnStartConvert.IsEnabled = !converting;
        BtnAddFiles.IsEnabled = !converting;
        BtnAddFolder.IsEnabled = !converting;
        BtnClearAll.IsEnabled = !converting;
        CmbPreset.IsEnabled = !converting;
        CmbAspectMode.IsEnabled = !converting;
        SldVideoBitrate.IsEnabled = !converting;
        CmbAudioBitrate.IsEnabled = !converting;
        CmbFrameRate.IsEnabled = !converting;
        ChkGenerateThm.IsEnabled = !converting;
        ChkNormalizeAudio.IsEnabled = !converting;
        ChkBaseline.IsEnabled = !converting;
        CmbNamingMode.IsEnabled = !converting;
        ChkSameAsSource.IsEnabled = !converting;
        TxtOutputDir.IsEnabled = !converting && ChkSameAsSource.IsChecked != true;
        BtnBrowseOutput.IsEnabled = !converting && ChkSameAsSource.IsChecked != true;

        BtnCancel.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
        BtnCancel.IsEnabled = converting;
    }

    private void UpdateQueueVisibility()
    {
        var hasItems = _queue.Count > 0;
        EmptyQueueHint.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        QueueScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateOverallSummary()
    {
        if (_isConverting) return;
        if (_queue.Count == 0)
        {
            TxtOverallStatus.Text = "変換する動画ファイルを追加してください";
            TxtOverallPercent.Text = "";
            PrgOverall.Value = 0;
        }
        else
        {
            var pending = _queue.Count(i => i.Status != QueueItemStatus.Completed);
            var done = _queue.Count(i => i.Status == QueueItemStatus.Completed);
            TxtOverallStatus.Text = $"キュー: 合計 {_queue.Count} 件（待機 {pending} / 完了 {done}）";
            TxtOverallPercent.Text = "";
        }
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        TxtLog.AppendText(line + Environment.NewLine);
        TxtLog.ScrollToEnd();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isConverting)
        {
            var res = MessageBox.Show(this, "現在動画を変換中です。中止して終了しますか？",
                "変換中", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _cts?.Cancel();
        }
    }
}
