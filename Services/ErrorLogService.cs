using System.IO;
using System.Text;

namespace DesktopZoomRecorder.Services;

public static class ErrorLogService
{
    public static string Write(string title, Exception exception, string? detail = null)
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopZoomRecorder",
            "Logs");
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, $"error-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        var builder = new StringBuilder();
        builder.AppendLine(title);
        builder.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        builder.AppendLine();
        if (!string.IsNullOrWhiteSpace(detail))
        {
            builder.AppendLine("Context:");
            builder.AppendLine(detail);
            builder.AppendLine();
        }

        builder.AppendLine("Exception:");
        builder.AppendLine(exception.ToString());
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
        return path;
    }
}
