using Microsoft.Win32;

namespace CaptureView;

/// <summary>Met Windows starten: HKCU\…\Run → "CaptureView.exe --tray" (geen beheerdersrechten nodig).</summary>
static class AutoStart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "CaptureView";

    public static void Apply(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else if (k.GetValue(Name) != null) k.DeleteValue(Name);
            Log.Write(on ? "Met Windows starten: aan" : "Met Windows starten: uit");
        }
        catch (Exception ex) { Log.Write("Met Windows starten instellen mislukt: " + ex.Message); }
    }
}

/// <summary>Een clip uit Video's\CaptureView voor de galerij.</summary>
static class ClipLibrary
{
    public static IReadOnlyList<SettingsPanel.ClipItem> List(int max = 40)
    {
        try
        {
            if (!Directory.Exists(GameSession.Root)) return [];
            var culture = new System.Globalization.CultureInfo("nl-NL");
            return new DirectoryInfo(GameSession.Root).EnumerateFiles("*.mp4", SearchOption.AllDirectories)
                .OrderByDescending(f => f.LastWriteTime)
                .Take(max)
                .Select(f =>
                {
                    var t = f.LastWriteTime;
                    string day = t.Date == DateTime.Today ? "vandaag" : t.Date == DateTime.Today.AddDays(-1) ? "gisteren" : t.ToString("ddd d MMM", culture);
                    string detail = f.Name.Contains("handmatig") ? "handmatig" : "automatisch";
                    return new SettingsPanel.ClipItem(f.FullName, $"{day}  {t:HH:mm:ss}", detail);
                })
                .ToList();
        }
        catch (Exception ex) { Log.Write("Clips lezen: " + ex.Message); return []; }
    }
}
