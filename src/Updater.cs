using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace CaptureView;

/// <summary>
/// Kijkt op GitHub (Releases van kevintjuh1-boop/CaptureView) of er een nieuwere versie is,
/// downloadt de nieuwe exe naast de huidige, wisselt ze om en start opnieuw.
/// Een draaiende exe mag op Windows wel hernoemd worden, alleen niet overschreven.
/// </summary>
public sealed class Updater
{
    const string Repo = "kevintjuh1-boop/CaptureView";
    const string AssetName = "CaptureView.exe";

    public static Version Current { get; } = ReadVersion();
    public Version? Available { get; private set; }
    public string State { get; private set; } = "";   // "", "Downloaden… 40%", "Mislukt: …"
    public bool Busy { get; private set; }
    public event Action? Changed;

    string? _downloadUrl;
    long _size;
    string? _sha256;

    static Version ReadVersion()
    {
        var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        int plus = info.IndexOf('+');
        return Version.TryParse(plus > 0 ? info[..plus] : info, out var v) ? v : new Version(0, 0, 0);
    }

    static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CaptureView-updater", Current.ToString(3)));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    /// <summary>Ruimt de oude exe van een vorige update op (die kon niet weg zolang hij draaide).</summary>
    /// <summary>Ruimt de gedownloade CaptureView.new.exe op na een geslaagde update.</summary>
    public static void CleanupNew() => Task.Run(async () =>
    {
        var path = NewPath();
        for (int i = 0; i < 20 && path != null && File.Exists(path); i++)
        {
            try { File.Delete(path); }
            catch { await Task.Delay(1000); } // het overzet-proces is mogelijk nog aan het afsluiten
        }
    });

    static string? ExePath() => Environment.ProcessPath;
    static string? NewPath() => ExePath() is { } p ? Path.ChangeExtension(p, ".new.exe") : null;

    /// <summary>
    /// Draait als CaptureView.new.exe --apply-update "doel" pid: wacht tot de oude versie dicht is, zet zichzelf
    /// eroverheen (eerst als .tmp, dan vervangen, met herhaalpogingen voor virusscanners) en start de nieuwe versie.
    /// De oude exe wordt nooit verwijderd voordat de nieuwe er volledig staat.
    /// </summary>
    public static void ApplyUpdate(string target, int pid)
    {
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); } catch { }
        var self = Environment.ProcessPath!;
        var tmp = target + ".tmp";
        bool ok = false;
        for (int i = 0; i < 40 && !ok; i++)
        {
            try
            {
                File.Copy(self, tmp, true);
                File.Move(tmp, target, true);
                ok = true;
            }
            catch (Exception ex)
            {
                if (i == 39) Log.Append("Update overzetten mislukt: " + ex.Message);
                Thread.Sleep(500);
            }
        }
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        if (ok) Log.Append("Update overgezet naar " + target);
        // Altijd de (nieuwe of nog oude) versie weer starten, zodat je nooit zonder programma zit.
        try { Process.Start(new ProcessStartInfo(target, ok ? "--updated" : "") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)! }); }
        catch { }
    }

    public async Task CheckAsync()
    {
        try
        {
            using var http = NewClient();
            using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            if (!resp.IsSuccessStatusCode) { Log.Write($"Update-check: HTTP {(int)resp.StatusCode}"); return; }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) return;

            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                _downloadUrl = asset.GetProperty("browser_download_url").GetString();
                _size = asset.GetProperty("size").GetInt64();
                _sha256 = asset.TryGetProperty("digest", out var d) && d.GetString() is { } dg && dg.StartsWith("sha256:") ? dg[7..] : null;
            }
            Log.Write($"Update-check: huidig {Current.ToString(3)}, nieuwste {latest.ToString(3)}");
            if (latest > Current && _downloadUrl != null)
            {
                Available = latest;
                Changed?.Invoke();
            }
        }
        catch (Exception ex) { Log.Write("Update-check mislukt: " + ex.Message); }
    }

    /// <summary>Downloaden, controleren, omwisselen. Geeft true als de nieuwe versie gestart is (dan moet dit programma sluiten).</summary>
    public async Task<bool> InstallAsync()
    {
        if (Busy || _downloadUrl == null || ExePath() is not { } exe) return false;
        Busy = true;
        var newPath = NewPath()!;
        try
        {
            SetState("Downloaden…");
            using (var http = NewClient())
            using (var resp = await http.GetAsync(_downloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(newPath);
                var buf = new byte[1 << 16];
                long done = 0; int lastPct = -1, n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    done += n;
                    int pct = _size > 0 ? (int)(done * 100 / _size) : 0;
                    if (pct / 5 != lastPct / 5) { lastPct = pct; SetState($"Downloaden… {pct}%"); }
                }
            }

            var info = new FileInfo(newPath);
            if (_size > 0 && info.Length != _size) throw new IOException($"download onvolledig ({info.Length} van {_size} bytes)");
            if (_sha256 != null)
            {
                await using var fs = File.OpenRead(newPath);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs));
                if (!hash.Equals(_sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("controlegetal klopt niet");
            }

            SetState("Installeren…");
            Log.Write($"Update gedownload: {Current.ToString(3)} -> {Available?.ToString(3)}, overzetten na afsluiten");
            var psi = new ProcessStartInfo(newPath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add(exe);
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Update mislukt: " + ex);
            try { if (File.Exists(newPath)) File.Delete(newPath); } catch { }
            SetState("Bijwerken mislukt: " + ex.Message);
            return false;
        }
        finally { Busy = false; }
    }

    void SetState(string s) { State = s; Changed?.Invoke(); }
}
