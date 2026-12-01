namespace CaptureView;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--apply-update" && int.TryParse(args[2], out int pid))
        {
            Updater.ApplyUpdate(args[1], pid);
            return;
        }

        using var single = new Mutex(true, "CaptureView.SingleInstance", out bool first);
        if (!first)
        {
            // Net bijgewerkt: de oude versie is nog aan het afsluiten, even wachten.
            if (!args.Contains("--updated")) return; // de kaart kan maar door één venster tegelijk gelezen worden
            try { if (!single.WaitOne(15000)) return; }
            catch (AbandonedMutexException) { }
        }
        Updater.CleanupNew();

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception);

        Application.Run(new MainForm(AppSettings.Load(), startInTray: args.Contains("--tray")));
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
