namespace CaptureView;

/// <summary>Eenvoudig logbestand in %APPDATA%\CaptureView\capture.log (wordt bij elke start overschreven).</summary>
static class Log
{
    static readonly object Gate = new();
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CaptureView", "capture.log");
    static bool _started;

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n";
                if (!_started) { File.WriteAllText(FilePath, line); _started = true; }
                else File.AppendAllText(FilePath, line);
            }
        }
        catch { }
    }
}
