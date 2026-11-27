namespace CaptureView;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var single = new Mutex(true, "CaptureView.SingleInstance", out bool first);
        if (!first) return; // de kaart kan maar door één venster tegelijk gelezen worden

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception);

        Application.Run(new MainForm(AppSettings.Load()));
    }

    static void ShowError(Exception? ex)
    {
        try
        {
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CaptureView", "error.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.AppendAllText(log, $"[{DateTime.Now:s}] {ex}\n\n");
        }
        catch { }
        MessageBox.Show(ex?.Message ?? "Onbekende fout", "CaptureView", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
