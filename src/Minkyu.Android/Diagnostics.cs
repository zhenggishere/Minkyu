using System.Text;
using System.Text.RegularExpressions;
using Android.Content;
using Android.OS;
using Java.IO;
using File = System.IO.File;
using Path = System.IO.Path;
using StringBuilder = System.Text.StringBuilder;

namespace Minkyu.Manager;

internal static class Diagnostics
{
    private const string GamePackage = "com.prpr.musedash";
    private const string TimestampFormat = "yyyy-MM-dd HH-mm-ss";
    private const int ClipboardSectionLimit = 28_000;
    private const int FileSectionLimit = 96_000;

    private static readonly Regex SensitiveJsonField = new(
        "(\"(?:userId|user_id|token|access_token|refresh_token|id_token|session_token|password|passwd|secret|email|deviceId|device_id|authorization|cookie)\"\\s*:\\s*\")([^\"]*)(\")",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BearerToken = new(
        "(Bearer\\s+)[A-Za-z0-9\\-._~+/]+=*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EmailPattern = new(
        "\\b[A-Za-z0-9._%+\\-]+@[A-Za-z0-9.\\-]+\\.[A-Za-z]{2,}\\b",
        RegexOptions.Compiled);

    internal static string ReportFilePath(Context context)
        => Path.Combine(context.FilesDir!.AbsolutePath, "diagnostics", "minkyu-bug-report.txt");

    internal static string CreateReport(Context context, bool forFile = false, bool diagnosticLoggingEnabled = false)
    {
        var sectionLimit = forFile ? FileSectionLimit : ClipboardSectionLimit;
        var text = new StringBuilder();
        text.AppendLine("Minkyu diagnostics (sanitized — private tokens/emails redacted)");
        text.AppendLine("Generated: " + DateTime.Now.ToString(TimestampFormat));
        text.AppendLine("Minkyu version: " + context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.VersionName);
        text.AppendLine("Diagnostic logging toggle: " + (diagnosticLoggingEnabled ? "ON" : "OFF"));
        text.AppendLine("Android: " + Build.VERSION.Release + " (SDK " + (int)Build.VERSION.SdkInt + ")");
        text.AppendLine("Device: " + Build.Manufacturer + " " + Build.Model);
        text.AppendLine("Game installed: " + (context.PackageManager?.GetLaunchIntentForPackage(GamePackage) != null));
        text.AppendLine();

        AppendSection(text, "Minkyu app log", ReadLogcat("main", sectionLimit, "Minkyu:I", "*:S"), sectionLimit);
        AppendSection(text, "Android crash buffer", ReadLogcat("crash", sectionLimit, "*:V"), sectionLimit);
        AppendSection(text, "MelonLoader log", ReadLatestMelonLog(forFile ? 192 * 1024 : 64 * 1024), sectionLimit);
        AppendSection(text, "Full game log", ReadLatestGameLog(forFile ? 192 * 1024 : 64 * 1024), sectionLimit);
        AppendSection(text, "Installed files", ListFiles(context), sectionLimit);

        var totalLimit = forFile ? 420_000 : 150_000;
        var report = Sanitize(text.ToString());
        return report.Length <= totalLimit ? report : report[..totalLimit] + "\n... trimmed ...";
    }

    internal static string WriteReportFile(Context context, bool diagnosticLoggingEnabled)
    {
        var path = ReportFilePath(context);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var report = CreateReport(context, forFile: true, diagnosticLoggingEnabled: diagnosticLoggingEnabled);
        var pending = path + ".pending";
        File.WriteAllText(pending, report, new UTF8Encoding(false));
        File.Move(pending, path, true);
        return path;
    }

    internal static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var redacted = SensitiveJsonField.Replace(input, "$1[REDACTED]$3");
        redacted = BearerToken.Replace(redacted, "$1[REDACTED]");
        redacted = EmailPattern.Replace(redacted, "[REDACTED_EMAIL]");
        return redacted;
    }

    private static string ReadLogcat(string bufferName, int sectionLimit, params string[] filters)
    {
        try
        {
            using var process = Java.Lang.Runtime.GetRuntime()?.Exec(["logcat", "-d", "-b", bufferName, "-t", "1000", "-v", "time", ..filters]);
            if (process == null)
                return "<logcat unavailable>";
            using var reader = new BufferedReader(new InputStreamReader(process.InputStream!));
            var buffer = new StringBuilder();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                buffer.AppendLine(line);
                if (buffer.Length > sectionLimit * 2)
                    buffer.Remove(0, buffer.Length - sectionLimit - 1);
            }

            return buffer.Length == 0 ? "<empty>" : buffer.ToString();
        }
        catch (Exception ex)
        {
            return "<logcat failed: " + ex.Message + ">";
        }
    }

    private static string ReadLatestMelonLog(int maxBytes)
    {
        var logsDir = "/storage/emulated/0/MelonLoader/" + GamePackage + "/MelonLoader/Logs";
        try
        {
            var root = new Java.IO.File(logsDir);
            if (root.Exists() && root.IsDirectory)
            {
                var newest = root.ListFiles()?
                    .Where(f => f.IsFile && f.Name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastModified())
                    .FirstOrDefault();
                if (newest != null)
                    return $"[File: {newest.Name}]\n" + ReadLogTail(newest.AbsolutePath, maxBytes);
            }
        }
        catch (Exception ex)
        {
            return "<could not read MelonLoader logs: " + ex.Message + ">";
        }

        foreach (var path in new[]
        {
            logsDir + "/MelonLoader.log",
            logsDir + "/Latest.log"
        })
        {
            try
            {
                if (File.Exists(path))
                    return ReadLogTail(path, maxBytes);
            }
            catch (Exception ex)
            {
                return "<could not read " + path + ": " + ex.Message + ">";
            }
        }

        return "<not found>";
    }

    private static string ReadLatestGameLog(int maxBytes)
    {
        try
        {
            var root = new Java.IO.File("/storage/emulated/0/Android/data/" + GamePackage + "/files/Logs");
            if (!root.Exists())
                return "<not found>";
            var newest = root.ListFiles()?
                .Where(f => f.IsFile)
                .OrderByDescending(f => f.LastModified())
                .FirstOrDefault();
            return newest == null ? "<not found>" : $"[File: {newest.Name}]\n" + ReadLogTail(newest.AbsolutePath, maxBytes);
        }
        catch (Exception ex)
        {
            return "<could not read game log: " + ex.Message + ">";
        }
    }

    private static string ListFiles(Context context)
    {
        var text = new StringBuilder();
        try
        {
            var files = context.FilesDir!.AbsolutePath;
            text.AppendLine("files: <app-private>");
            foreach (var path in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories).Take(200))
            {
                var relative = path[(files.Length + 1)..];
                if (relative.EndsWith(".pem", StringComparison.OrdinalIgnoreCase))
                    continue;
                text.AppendLine("  " + relative + "  " + new FileInfo(path).Length);
            }
        }
        catch (Exception ex)
        {
            text.AppendLine("<listing failed: " + ex.Message + ">");
        }

        return text.ToString();
    }

    private static string ReadLogTail(string path, int maxBytes)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var trimmed = input.Length > maxBytes;
        if (trimmed) input.Seek(-maxBytes, SeekOrigin.End);
        // Limit the read even when the game is still appending to the file.
        var bytes = new byte[maxBytes];
        var count = 0;
        int read;
        while (count < bytes.Length && (read = input.Read(bytes, count, bytes.Length - count)) > 0) count += read;
        var text = Encoding.UTF8.GetString(bytes, 0, count);
        if (trimmed)
        {
            var newline = text.IndexOf('\n');
            if (newline >= 0) text = text[(newline + 1)..];
            text = "... earlier entries trimmed ...\n" + text;
        }
        return text;
    }

    private static void AppendSection(StringBuilder text, string title, string body, int sectionLimit)
    {
        text.AppendLine("===== " + title + " =====");
        // Keep every section represented and retain the most recent log entries.
        if (body.Length > sectionLimit) body = "... earlier entries trimmed ...\n" + body[^sectionLimit..];
        text.AppendLine(string.IsNullOrWhiteSpace(body) ? "<empty>" : body);
        text.AppendLine();
    }
}
