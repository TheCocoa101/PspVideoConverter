using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using PspVideoConverter.Models;

namespace PspVideoConverter.Services;

public sealed class FfmpegLocator
{
    public string? FfmpegPath { get; private set; }
    public string? FfprobePath { get; private set; }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(FfmpegPath) && File.Exists(FfmpegPath);

    public void Detect(string? customFfmpegPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customFfmpegPath) && File.Exists(customFfmpegPath))
        {
            FfmpegPath = customFfmpegPath;
            var dir = Path.GetDirectoryName(customFfmpegPath);
            var probe = dir is not null ? Path.Combine(dir, "ffprobe.exe") : null;
            FfprobePath = probe is not null && File.Exists(probe) ? probe : FindOnPath("ffprobe.exe");
            return;
        }

        // 1. Check alongside app executable
        var appDir = AppContext.BaseDirectory;
        var localFfmpeg = Path.Combine(appDir, "ffmpeg.exe");
        if (File.Exists(localFfmpeg))
        {
            FfmpegPath = localFfmpeg;
            var localProbe = Path.Combine(appDir, "ffprobe.exe");
            FfprobePath = File.Exists(localProbe) ? localProbe : FindOnPath("ffprobe.exe");
            return;
        }

        // 2. Check PATH
        FfmpegPath = FindOnPath("ffmpeg.exe");
        FfprobePath = FindOnPath("ffprobe.exe");

        // 3. Fallback: scan WinGet packages directory if PATH didn't resolve
        if (FfmpegPath is null)
        {
            var wingetDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetDir))
            {
                try
                {
                    var found = Directory.EnumerateFiles(wingetDir, "ffmpeg.exe", SearchOption.AllDirectories)
                        .FirstOrDefault();
                    if (found is not null)
                    {
                        FfmpegPath = found;
                        var probe = Path.Combine(Path.GetDirectoryName(found)!, "ffprobe.exe");
                        if (File.Exists(probe))
                            FfprobePath = probe;
                    }
                }
                catch
                {
                    // Ignore inaccessible directories
                }
            }
        }
    }

    private static string? FindOnPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}

public sealed class PspDriveInfo
{
    public string DriveRoot { get; init; } = "";
    public string VolumeLabel { get; init; } = "";
    public string VideoFolderPath { get; init; } = "";
    public long FreeSpaceBytes { get; init; }

    public string DisplayName =>
        $"{DriveRoot} ({(string.IsNullOrWhiteSpace(VolumeLabel) ? "リムーバブルディスク" : VolumeLabel)}) — 空き {FreeSpaceBytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
}

public static class PspDriveDetector
{
    public static List<PspDriveInfo> DetectPspDrives()
    {
        var results = new List<PspDriveInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType != DriveType.Removable)
                    continue;

                var root = drive.RootDirectory.FullName;
                var hasPspFolder = Directory.Exists(Path.Combine(root, "PSP"));
                var hasVideoFolder = Directory.Exists(Path.Combine(root, "VIDEO"));
                var hasMpRoot = Directory.Exists(Path.Combine(root, "MP_ROOT"));

                if (hasPspFolder || hasVideoFolder || hasMpRoot)
                {
                    results.Add(new PspDriveInfo
                    {
                        DriveRoot = root,
                        VolumeLabel = drive.VolumeLabel,
                        VideoFolderPath = Path.Combine(root, "VIDEO"),
                        FreeSpaceBytes = drive.AvailableFreeSpace
                    });
                }
            }
            catch
            {
                // Skip unreadable drives
            }
        }
        return results;
    }
}

public sealed class ConversionProgressReport
{
    public double Percent { get; init; }
    public TimeSpan OutTime { get; init; }
    public string Speed { get; init; } = "";
    public TimeSpan? EstimatedRemaining { get; init; }
}

public sealed class PspEncoderService
{
    private readonly FfmpegLocator _locator;

    public PspEncoderService(FfmpegLocator locator)
    {
        _locator = locator;
    }

    public async Task<MediaProbeInfo?> ProbeAsync(string inputPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_locator.FfprobePath) || !File.Exists(_locator.FfprobePath))
            return null;

        var psi = new ProcessStartInfo
        {
            FileName = _locator.FfprobePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("quiet");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(inputPath);

        using var proc = Process.Start(psi);
        if (proc is null) return null;

        var jsonTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var json = await jsonTask;

        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        int width = 0, height = 0;
        double duration = 0, fps = 0;
        string vCodec = "-", aCodec = "なし";
        long size = new FileInfo(inputPath).Length;

        if (root.TryGetProperty("format", out var fmt))
        {
            if (fmt.TryGetProperty("duration", out var dProp) &&
                double.TryParse(dProp.GetString(), CultureInfo.InvariantCulture, out var d))
                duration = d;
            if (fmt.TryGetProperty("size", out var sProp) &&
                long.TryParse(sProp.GetString(), CultureInfo.InvariantCulture, out var s))
                size = s;
        }

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var st in streams.EnumerateArray())
            {
                var codecType = st.TryGetProperty("codec_type", out var ctProp) ? ctProp.GetString() : null;
                if (codecType == "video" && width == 0)
                {
                    if (st.TryGetProperty("width", out var wProp)) width = wProp.GetInt32();
                    if (st.TryGetProperty("height", out var hProp)) height = hProp.GetInt32();
                    if (st.TryGetProperty("codec_name", out var cnProp)) vCodec = cnProp.GetString() ?? "-";
                    if (st.TryGetProperty("r_frame_rate", out var fpsProp))
                        fps = ParseFraction(fpsProp.GetString());
                    if (duration <= 0 && st.TryGetProperty("duration", out var sdProp) &&
                        double.TryParse(sdProp.GetString(), CultureInfo.InvariantCulture, out var sd))
                        duration = sd;
                }
                else if (codecType == "audio" && aCodec == "なし")
                {
                    if (st.TryGetProperty("codec_name", out var acProp)) aCodec = acProp.GetString() ?? "audio";
                }
            }
        }

        return new MediaProbeInfo
        {
            Width = width,
            Height = height,
            DurationSeconds = duration,
            VideoCodec = vCodec,
            AudioCodec = aCodec,
            Fps = fps,
            FileSizeBytes = size
        };
    }

    public static string BuildVideoFilter(AspectMode mode, MediaProbeInfo? probe)
    {
        var effectiveMode = mode;
        if (mode == AspectMode.Auto)
        {
            var ar = probe?.AspectRatio ?? (16.0 / 9.0);
            // 16:9 (~1.778) or PSP native (480/272 = 1.765) -> stretch imperceptibly (<2%) for clean full screen
            effectiveMode = (ar >= 1.70 && ar <= 1.85) ? AspectMode.StretchFull : AspectMode.Letterbox;
        }

        return effectiveMode switch
        {
            AspectMode.StretchFull =>
                "scale=480:272:flags=lanczos,setsar=1:1",
            AspectMode.CropFill =>
                "scale=480:272:force_original_aspect_ratio=increase:flags=lanczos,crop=480:272,setsar=1:1",
            _ =>
                "scale=480:272:force_original_aspect_ratio=decrease:flags=lanczos,pad=480:272:(ow-iw)/2:(oh-ih)/2:black,setsar=1:1"
        };
    }

    public string ResolveOutputMp4Path(string inputPath, PspEncodeOptions options, int legacySequenceIndex)
    {
        var outDir = options.UseSourceFolderAsOutput || string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.GetDirectoryName(inputPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            : options.OutputDirectory;

        Directory.CreateDirectory(outDir);

        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        string fileName = options.NamingMode switch
        {
            OutputNamingMode.KeepOriginalName => $"{SanitizeFileName(baseName)}.mp4",
            OutputNamingMode.LegacyMaqName => $"MAQ{legacySequenceIndex:D5}.MP4",
            _ => $"{SanitizeFileName(baseName)}_PSP.mp4"
        };

        var candidate = Path.Combine(outDir, fileName);

        // Avoid overwriting source file if converting in-place with KeepOriginalName
        if (string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
        {
            candidate = Path.Combine(outDir, $"{SanitizeFileName(baseName)}_PSP.mp4");
        }

        return candidate;
    }

    public async Task<(string Mp4Path, string? ThmPath)> ConvertAsync(
        VideoQueueItem item,
        PspEncodeOptions options,
        int legacySequenceIndex,
        IProgress<ConversionProgressReport>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (!_locator.IsAvailable || _locator.FfmpegPath is null)
            throw new InvalidOperationException("FFmpeg が見つかりません。設定から ffmpeg.exe の場所を指定してください。");

        var outputMp4 = ResolveOutputMp4Path(item.InputPath, options, legacySequenceIndex);
        var vf = BuildVideoFilter(options.AspectMode, item.ProbeInfo);
        var profile = options.UseBaselineProfile ? "baseline" : "main";
        var x264Params = options.UseBaselineProfile
            ? "ref=2:bframes=0:weightp=0:b-pyramid=none:cabac=0"
            : "ref=3:bframes=0:weightp=0:b-pyramid=none:cabac=1";

        var maxRate = Math.Max(options.MaxBitrateKbps, options.VideoBitrateKbps + 200);
        var bufSize = maxRate * 2;

        var psi = new ProcessStartInfo
        {
            FileName = _locator.FfmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var args = new List<string>
        {
            "-y",
            "-hide_banner",
            "-i", item.InputPath,
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-vf", vf,
            "-c:v", "libx264",
            "-preset", "medium",
            "-profile:v", profile,
            "-level", "3.0",
            "-pix_fmt", "yuv420p",
            "-r", options.FrameRate,
            "-b:v", $"{options.VideoBitrateKbps}k",
            "-maxrate", $"{maxRate}k",
            "-bufsize", $"{bufSize}k",
            "-x264-params", x264Params,
            "-c:a", "aac",
            "-profile:a", "aac_low",
            "-ar", "48000",
            "-ac", "2",
            "-b:a", $"{options.AudioBitrateKbps}k"
        };

        if (options.NormalizeAudio)
        {
            args.Add("-af");
            args.Add("loudnorm=I=-14:TP=-1.5:LRA=11");
        }

        args.AddRange(new[]
        {
            "-movflags", "+faststart",
            "-f", "mp4",
            "-progress", "pipe:1",
            "-nostats",
            outputMp4
        });

        foreach (var a in args)
            psi.ArgumentList.Add(a);

        log?.Invoke($"> ffmpeg {string.Join(" ", args.Select(QuoteArg))}");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("FFmpeg プロセスの起動に失敗しました。");

        var stderrLines = new StringBuilder();
        var stderrTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync() is { } line)
            {
                stderrLines.AppendLine(line);
            }
        }, CancellationToken.None);

        var totalSeconds = item.ProbeInfo?.DurationSeconds ?? 0;
        var sw = Stopwatch.StartNew();

        using var reg = ct.Register(() =>
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill errors
            }
        });

        try
        {
            double currentOutSec = 0;
            string currentSpeed = "";

            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal))
                {
                    if (long.TryParse(line.AsSpan(12), out var us) && us >= 0)
                        currentOutSec = us / 1_000_000.0;
                }
                else if (line.StartsWith("speed=", StringComparison.Ordinal))
                {
                    currentSpeed = line[6..].Trim();
                }
                else if (line.StartsWith("progress=", StringComparison.Ordinal))
                {
                    var pct = totalSeconds > 0
                        ? Math.Clamp((currentOutSec / totalSeconds) * 100.0, 0, 99.5)
                        : 0;

                    TimeSpan? eta = null;
                    if (pct > 2 && totalSeconds > 0 && currentOutSec > 0)
                    {
                        var elapsedSec = sw.Elapsed.TotalSeconds;
                        var remainingSec = elapsedSec * (totalSeconds - currentOutSec) / currentOutSec;
                        if (remainingSec >= 0 && remainingSec < 86400)
                            eta = TimeSpan.FromSeconds(remainingSec);
                    }

                    progress?.Report(new ConversionProgressReport
                    {
                        Percent = line.EndsWith("end", StringComparison.Ordinal) ? 100.0 : pct,
                        OutTime = TimeSpan.FromSeconds(currentOutSec),
                        Speed = currentSpeed,
                        EstimatedRemaining = eta
                    });
                }
            }

            await proc.WaitForExitAsync(ct);
            await stderrTask;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(outputMp4);
            throw;
        }

        if (proc.ExitCode != 0)
        {
            TryDeleteFile(outputMp4);
            var errSummary = ExtractLastNonEmptyLines(stderrLines.ToString(), 6);
            log?.Invoke($"[ERROR] FFmpeg exited with code {proc.ExitCode}:\n{errSummary}");
            throw new InvalidOperationException($"変換に失敗しました (終了コード {proc.ExitCode}): {errSummary}");
        }

        string? outputThm = null;
        if (options.GenerateThumbnail)
        {
            outputThm = Path.ChangeExtension(outputMp4, ".THM");
            var seekSec = totalSeconds > 1.0
                ? Math.Clamp(totalSeconds * (options.ThumbnailPositionPercent / 100.0), 0.5, Math.Max(0.5, totalSeconds - 0.5))
                : 0.0;
            await GenerateThumbnailAsync(outputMp4, outputThm, seekSec, log, ct);
        }

        return (outputMp4, outputThm);
    }

    private async Task GenerateThumbnailAsync(string mp4Path, string thmPath, double seekSeconds, Action<string>? log, CancellationToken ct)
    {
        if (_locator.FfmpegPath is null) return;

        var psi = new ProcessStartInfo
        {
            FileName = _locator.FfmpegPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        var seekStr = seekSeconds.ToString("0.00", CultureInfo.InvariantCulture);
        var args = new[]
        {
            "-y",
            "-hide_banner",
            "-ss", seekStr,
            "-i", mp4Path,
            "-frames:v", "1",
            "-vf", "scale=160:90:flags=lanczos,pad=160:120:0:15:black,setsar=1:1",
            "-q:v", "3",
            "-update", "1",
            "-f", "image2",
            thmPath
        };

        foreach (var a in args)
            psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi);
        if (proc is null) return;
        await proc.WaitForExitAsync(ct);

        if (proc.ExitCode == 0)
            log?.Invoke($"サムネイル生成完了: {Path.GetFileName(thmPath)}");
    }

    private static double ParseFraction(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var parts = raw.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], CultureInfo.InvariantCulture, out var den) &&
            den > 0)
            return num / den;
        return double.TryParse(raw, CultureInfo.InvariantCulture, out var val) ? val : 0;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        var result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? "PSP_Video" : result;
    }

    private static string QuoteArg(string arg)
        => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static string ExtractLastNonEmptyLines(string text, int count)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .TakeLast(count);
        return string.Join(" / ", lines);
    }
}
