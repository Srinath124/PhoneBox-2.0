namespace PhoneBox.Agent;

/// <summary>
/// Manages an optional virtual display driver (e.g. Parsec VDD).
/// Does not install anything; only detects presence.
/// </summary>
public static class VirtualDisplayManager
{
    public static bool IsDriverAvailable()
    {
        return ParsecVddInterface.IsAvailable();
    }

    public static int VirtualDisplayIndex
    {
        get
        {
            // When driver available, the virtual display is the last monitor.
            return (Screen.AllScreens.Length > 1) ? Screen.AllScreens.Length - 1 : 0;
        }
    }
}
