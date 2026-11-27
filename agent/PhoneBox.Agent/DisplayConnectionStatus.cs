namespace PhoneBox.Agent;

public enum DisplayConnectionState { Disconnected, Connecting, Connected, Error }

public static class DisplayConnectionStatus
{
    public static DisplayConnectionState State { get; private set; } = DisplayConnectionState.Disconnected;
    public static string? LastError { get; private set; }

    public static void Set(DisplayConnectionState s, string? err = null)
    {
        State = s; LastError = err;
    }
}
