namespace PhoneBox.Agent;

/// <summary>
/// Documented Parsec VDD integration point. Does not install or invoke the driver.
/// </summary>
public static class ParsecVddInterface
{
    // Parsec VDD exposes a user-mode API via parsec-vdd.dll (parsec_vdd_add, parsec_vdd_remove).
    // This stub documents the intended calls; actual P/Invoke requires the driver installed.
    public static bool IsAvailable() => VirtualDisplayManager.IsDriverAvailable();
}
