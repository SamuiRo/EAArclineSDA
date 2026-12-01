using Arcline.SteamGuard.Steam;
using Avalonia.Threading;

namespace Arcline.SDA.Desktop.Services;

/// <summary>
/// Answers SteamKit2's login questions with dialogs (marshalled to the UI thread).
/// Pass <see cref="Token"/> to <c>LoginAsync</c> and dispose this object when the login finishes
/// (it closes the "waiting for approval" window if one is open).
/// </summary>
/// <param name="linkingNewAuthenticator">
/// True in the "Add authenticator" flow. Being asked for a device code or app approval then means the account already
/// has a mobile authenticator, and the user is told so up front together with what happens next (moving it via SMS).
/// </param>
public sealed class GuiLoginPrompts(Dialogs dialogs, bool linkingNewAuthenticator = false) : ILoginPrompts, IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private IDisposable? _waiting;

    /// <summary>Cancelled when the user stops waiting for approval in the Steam app.</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>Set when Steam asked for a code from (or approval in) an existing authenticator during this login.</summary>
    public bool ExistingAuthenticatorDetected { get; private set; }

    public Task<string?> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var r = await dialogs.CodeEntryAsync("Steam Guard",
                (previousCodeWasIncorrect ? "That code was wrong or expired. Enter the NEWEST code" : "Enter the code") +
                $" Steam sent to {email}.\n\nIt can take a minute to arrive; check the spam folder too.",
                [new Dialogs.EntryField("Code from the e-mail")]);
            return r?[0];
        });

    public Task<string?> GetDeviceCodeAsync(bool previousCodeWasIncorrect) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (linkingNewAuthenticator && !ExistingAuthenticatorDetected)
            {
                ExistingAuthenticatorDetected = true;
                if (!await ExplainExistingAuthenticatorAsync()) return null;
            }
            var r = await dialogs.CodeEntryAsync("Steam Guard", previousCodeWasIncorrect
                ? "That code was wrong. Enter the CURRENT code from your existing authenticator (codes change every 30 seconds):"
                : "Enter the current Steam Guard code from your existing authenticator (e.g. the Steam app):",
                [new Dialogs.EntryField("5-character code")]);
            return r?[0].ToUpperInvariant();
        });

    public Task<bool> PreferAppApprovalAsync() =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (linkingNewAuthenticator && !ExistingAuthenticatorDetected)
            {
                ExistingAuthenticatorDetected = true;
                if (!await ExplainExistingAuthenticatorAsync()) { _cts.Cancel(); return true; } // cancel: stop the login cleanly
            }
            var choice = await dialogs.ChooseAsync("Steam Guard",
                "This account is protected by the Steam mobile app.\n\n" +
                "You can approve this sign-in in the app with one tap (Steam app > shield icon), or type the code the app shows.",
                "Approve in the Steam app", "Enter a code instead");
            if (choice < 0) { _cts.Cancel(); return true; }
            if (choice == 1) return false;
            _waiting = dialogs.ShowWaiting("Waiting for approval",
                "Open the Steam app on your phone and approve the sign-in request.\nThis window closes by itself once you approve.",
                () => _cts.Cancel());
            return true;
        });

    private Task<bool> ExplainExistingAuthenticatorAsync() => dialogs.ConfirmAsync("Account already has an authenticator",
        "This account is already protected by a Steam Guard mobile authenticator (for example the Steam app on your phone).\n\n" +
        "Arcline can take it over:\n" +
        "  1. sign in, approving in the Steam app or with a code from it,\n" +
        "  2. confirm with a code Steam sends to the phone number on the account (SMS, or Viber/Telegram/WhatsApp).\n\n" +
        "After that the old authenticator stops working and Arcline becomes the authenticator.\n\n" +
        "If you have this account's maFile, cancel and use \"Import maFile\" instead: nothing changes on Steam then.",
        "Continue", "Cancel");

    public void Dispose()
    {
        _waiting?.Dispose();
        _waiting = null;
        _cts.Dispose();
    }
}
