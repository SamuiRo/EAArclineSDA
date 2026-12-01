namespace Arcline.SteamGuard;

/// <summary>
/// Step-by-step diagnostic messages from Steam flows (login, linking, moving an authenticator): Steam's status codes
/// and what was asked for, so "the code never arrived" can be investigated afterwards.
/// Never contains secrets, codes, tokens or passwords. Apps decide where it goes (the desktop app writes it to its log).
/// </summary>
public static class Diagnostics
{
    public static event Action<string>? Message;

    internal static void Write(string message) => Message?.Invoke(message);
}
