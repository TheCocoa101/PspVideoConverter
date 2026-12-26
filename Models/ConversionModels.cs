using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PspVideoConverter.Models;

public enum PspPreset
{
    HighQuality,
    Standard,
    Lightweight,
    MaxCompatibility,
    Custom
}

public enum AspectMode
{
    Auto,
    Letterbox,
    StretchFull,
    CropFill
}

public enum OutputNamingMode
{
    AppendPspSuffix,
    KeepOriginalName,
    LegacyMaqName
}

public enum QueueItemStatus
{
    Pending,
    Probing,
    Converting,
    Completed,
    Failed,
    Cancelled
}

public sealed class PspEncodeOptions
{
    public PspPreset Preset { get; set; } = PspPreset.HighQuality;
    public AspectMode AspectMode { get; set; } = AspectMode.Auto;
    public OutputNamingMode NamingMode { get; set; } = OutputNamingMode.AppendPspSuffix;

    public int VideoBitrateKbps { get; set; } = 1000;
    public int MaxBitrateKbps { get; set; } = 1500;
    public int AudioBitrateKbps { get; set; } = 128;
    public string FrameRate { get; set; } = "30000/1001";
    public bool UseBaselineProfile { get; set; } = false;
    public bool GenerateThumbnail { get; set; } = true;
    public double ThumbnailPositionPercent { get; set; } = 15.0;
    public bool NormalizeAudio { get; set; } = false;
    public bool UseSourceFolderAsOutput { get; set; } = false;
    public string OutputDirectory { get; set; } = "";

    public void ApplyPreset(PspPreset preset)
    {
        Preset = preset;
        switch (preset)
        {
            case PspPreset.HighQuality:
                VideoBitrateKbps = 1200;
                MaxBitrateKbps = 1800;
                AudioBitrateKbps = 128;
                FrameRate = "30000/1001";
                UseBaselineProfile = false;
                break;
            case PspPreset.Standard:
                VideoBitrateKbps = 800;
                MaxBitrateKbps = 1200;
                AudioBitrateKbps = 128;
                FrameRate = "30000/1001";
                UseBaselineProfile = false;
                break;
            case PspPreset.Lightweight:
                VideoBitrateKbps = 500;
                MaxBitrateKbps = 750;
                AudioBitrateKbps = 96;
                FrameRate = "24000/1001";
                UseBaselineProfile = false;
                break;
            case PspPreset.MaxCompatibility:
                VideoBitrateKbps = 768;
                MaxBitrateKbps = 1200;
                AudioBitrateKbps = 128;
                FrameRate = "30000/1001";
                UseBaselineProfile = true;
                break;
        }
    }
}

public sealed class MediaProbeInfo
{
    public int Width { get; init; }
    public int Height { get; init; }
    public double DurationSeconds { get; init; }
    public string VideoCodec { get; init; } = "-";
    public string AudioCodec { get; init; } = "-";
    public double Fps { get; init; }
    public long FileSizeBytes { get; init; }

    public double AspectRatio => Height > 0 ? (double)Width / Height : 16.0 / 9.0;

    public string SummaryText
    {
        get
        {
            var dur = TimeSpan.FromSeconds(Math.Max(0, DurationSeconds));
            var durStr = dur.TotalHours >= 1
                ? $"{(int)dur.TotalHours}:{dur.Minutes:D2}:{dur.Seconds:D2}"
                : $"{dur.Minutes:D2}:{dur.Seconds:D2}";
            var sizeMb = FileSizeBytes / (1024.0 * 1024.0);
            return $"{Width}×{Height} · {durStr} · {VideoCodec.ToUpperInvariant()}/{AudioCodec.ToUpperInvariant()} · {sizeMb:F1} MB";
        }
    }
}

public sealed class VideoQueueItem : INotifyPropertyChanged
{
    private QueueItemStatus _status = QueueItemStatus.Pending;
    private double _progressPercent;
    private string _statusMessage = "待機中";
    private MediaProbeInfo? _probeInfo;
    private string? _outputMp4Path;
    private string? _outputThmPath;
    private long _outputSizeBytes;

    public VideoQueueItem(string inputPath)
    {
        InputPath = inputPath;
        FileName = System.IO.Path.GetFileName(inputPath);
    }

    public string InputPath { get; }
    public string FileName { get; }

    public MediaProbeInfo? ProbeInfo
    {
        get => _probeInfo;
        set
        {
            _probeInfo = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MetadataDisplay));
        }
    }

    public string MetadataDisplay => ProbeInfo?.SummaryText ?? "メディア情報を解析中...";

    public QueueItemStatus Status
    {
        get => _status;
        set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusBadgeColor));
            OnPropertyChanged(nameof(IsCompleted));
        }
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        set
        {
            _progressPercent = Math.Clamp(value, 0, 100);
            OnPropertyChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            _statusMessage = value;
            OnPropertyChanged();
        }
    }

    public string? OutputMp4Path
    {
        get => _outputMp4Path;
        set { _outputMp4Path = value; OnPropertyChanged(); }
    }

    public string? OutputThmPath
    {
        get => _outputThmPath;
        set { _outputThmPath = value; OnPropertyChanged(); }
    }

    public long OutputSizeBytes
    {
        get => _outputSizeBytes;
        set { _outputSizeBytes = value; OnPropertyChanged(); }
    }

    public bool IsCompleted => Status == QueueItemStatus.Completed;

    public string StatusBadgeColor => Status switch
    {
        QueueItemStatus.Converting => "#38BDF8",
        QueueItemStatus.Completed => "#34D399",
        QueueItemStatus.Failed => "#F87171",
        QueueItemStatus.Cancelled => "#FBBF24",
        QueueItemStatus.Probing => "#A78BFA",
        _ => "#94A3B8"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
