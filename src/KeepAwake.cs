using System.Runtime.InteropServices;

namespace CaptureView;

/// <summary>
/// Houdt scherm en pc wakker zolang CaptureView open is. Speel je met een controller op de PS5, dan ziet
/// Windows geen muis of toetsenbord en zet het het scherm na de ingestelde tijd uit (zwart beeld).
/// SetThreadExecutionState geldt per thread: altijd vanaf de UI-thread aanroepen.
/// </summary>
static class KeepAwake
{
    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001, ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    public static void Apply(bool on)
    {
        uint r = SetThreadExecutionState(on ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
        Log.Write($"Scherm wakker houden: {(on ? "aan" : "uit")}{(r == 0 ? " (mislukt)" : "")}");
    }
}
