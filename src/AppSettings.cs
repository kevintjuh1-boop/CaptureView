using System.Text.Json;

namespace CaptureView;

/// <summary>Instellingen die tussen sessies bewaard blijven (%APPDATA%\CaptureView\settings.json).</summary>
public sealed class AppSettings
{
    /// <summary>Deel van de naam van de videobron. Leeg = eerste kaart die op een capture-kaart lijkt.</summary>
    public string VideoDevice { get; set; } = "C1-1 USB3 Video";

    /// <summary>Naam (of deel ervan) van de geluidsingang. Leeg = automatisch de kaart zoeken.</summary>
    public string AudioDevice { get; set; } = "C1-1 USB3 Audio";

    /// <summary>Naam van het afspeelapparaat. Leeg = standaardapparaat van Windows.</summary>
    public string AudioOutputDevice { get; set; } = "";

    /// <summary>"auto" of de sleutel van een beeldstand (bijv. "1920x1080@60:NV12").</summary>
    public string VideoMode { get; set; } = "auto";

    public bool Muted { get; set; }
    public float Volume { get; set; } = 1.0f;

    /// <summary>Extra vertraging van het geluid in ms, om het gelijk te trekken met het beeld.</summary>
    public int AudioDelayMs { get; set; }

    public bool StatusBarVisible { get; set; } = true;

    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 720;
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Scherm niet laten uitgaan zolang CaptureView open is (controller-input telt voor Windows niet).</summary>
    public bool KeepScreenAwake { get; set; } = true;
    public bool Fullscreen { get; set; }

    /// <summary>"Nog een keer": laatste seconden in het geheugen bijhouden (NVENC) en op R vertraagd afspelen.</summary>
    public bool ReplayEnabled { get; set; } = true;
    public double ReplaySeconds { get; set; } = 10;
    public double ReplaySpeed { get; set; } = 0.5;
    /// <summary>Automatische hoogtepunten (geluidspieken) als mp4 in Video's\CaptureView bewaren.</summary>
    public bool HighlightsEnabled { get; set; } = true;
    /// <summary>1 = alleen de allergrootste knallen … 10 = veel momenten. 5 is al behoudend; standaard 4.</summary>
    public int HighlightSensitivity { get; set; } = 4;
    /// <summary>Maximaal zoveel automatische clips per uur (handmatig telt niet mee).</summary>
    public int HighlightMaxPerHour { get; set; } = 6;
    public int HighlightMaxClips { get; set; } = 20;
    public int HighlightMaxDiskMB { get; set; } = 4000;

    /// <summary>Sessiekaart (PNG) bij afsluiten of na lang geen signaal.</summary>
    public bool SessionCardEnabled { get; set; } = true;
    /// <summary>Na zoveel minuten zonder signaal is de sessie voorbij.</summary>
    public int SessionCardIdleMinutes { get; set; } = 5;
    /// <summary>Kortere sessies krijgen geen kaart.</summary>
    public int SessionCardMinMinutes { get; set; } = 2;
    public string LastGameName { get; set; } = "";

    /// <summary>Ctrl+Alt+R werkt ook als CaptureView niet de focus heeft.</summary>
    public bool GlobalHotkeys { get; set; } = true;

    /// <summary>Verscherpen door de video-processor van de videokaart: 0 = uit … 100 = maximaal.</summary>
    public int Sharpness { get; set; }
    /// <summary>Helderheid, contrast en verzadiging: -50 … +50, 0 = ongewijzigd.</summary>
    public int Brightness { get; set; }
    public int Contrast { get; set; }
    public int Saturation { get; set; }
    /// <summary>Kleurbereik van de invoer: false = beperkt (16-235, standaard voor HDMI), true = volledig (0-255).</summary>
    public bool FullRange { get; set; }

    /// <summary>Met Windows starten, in het systeemvak wachten en verschijnen zodra er beeld is.</summary>
    public bool StartWithWindows { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CaptureView", "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { /* kapot bestand: begin opnieuw */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* niet erg als opslaan mislukt */ }
    }
}
