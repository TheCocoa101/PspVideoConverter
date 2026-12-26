using System.IO;
using System.Windows;
using PspVideoConverter.Models;
using PspVideoConverter.Services;

namespace PspVideoConverter;

public partial class App : Application
{
    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        // Support automated CLI verification: --cli-convert <inputFile> <outputDir>
        if (e.Args.Length >= 3 && string.Equals(e.Args[0], "--cli-convert", StringComparison.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await RunCliConvertAsync(e.Args[1], e.Args[2]);
            Shutdown(exitCode);
            return;
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        // If files were dropped onto the .exe shortcut, enqueue them immediately
        var files = e.Args.Where(File.Exists).ToArray();
        if (files.Length > 0)
        {
            await mainWindow.AddFilesAsync(files);
        }
    }

    private static async Task<int> RunCliConvertAsync(string inputPath, string outputDir)
    {
        try
        {
            var locator = new FfmpegLocator();
            locator.Detect();
            if (!locator.IsAvailable)
            {
                Console.Error.WriteLine("FFmpeg not found.");
                return 2;
            }

            var service = new PspEncoderService(locator);
            var item = new VideoQueueItem(inputPath);
            item.ProbeInfo = await service.ProbeAsync(inputPath);

            var options = new PspEncodeOptions
            {
                OutputDirectory = outputDir,
                UseSourceFolderAsOutput = false,
                GenerateThumbnail = true
            };
            options.ApplyPreset(PspPreset.HighQuality);

            var (mp4, thm) = await service.ConvertAsync(item, options, 1);
            Console.WriteLine($"OK_MP4={mp4}");
            Console.WriteLine($"OK_THM={thm}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }
}
