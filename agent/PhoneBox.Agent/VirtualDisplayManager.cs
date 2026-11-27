namespace PhoneBox.Agent;

/// <summary>
/// Manages an optional virtual display driver (e.g. Parsec VDD).
/// Does not install anything; only detects presence.
/// </summary>
public static class VirtualDisplayManager
{
    public static bool IsDriverAvailable()
    {
        // Parsec VDD registers a display adapter; detection via monitor count > 1 is a heuristic.
        return Screen.AllScreens.Length > 1;
    }

    public static int VirtualDisplayIndex
    {
        get
        {
            // Heuristic: last monitor is the virtual one if more than one.
            return Screen.AllScreens.Length > 1 ? Screen.AllScreens.Length - 1 : 0;
        }
    }
}
