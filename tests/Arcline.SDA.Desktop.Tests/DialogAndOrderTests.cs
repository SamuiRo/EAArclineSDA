using System.Security.Cryptography;
using Arcline.SDA.Desktop.Services;
using Arcline.SDA.Desktop.ViewModels;
using Arcline.SDA.Desktop.Views;
using Arcline.SteamGuard.Models;
using Arcline.SteamGuard.Storage;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Arcline.SDA.Desktop.Tests;

public class DialogAndOrderTests
{
    private static async Task<Window> WaitForDialog(Window owner)
    {
        for (var i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (owner.OwnedWindows.Count > 0) return owner.OwnedWindows[0];
            await Task.Delay(10);
        }
        throw new TimeoutException("dialog did not open");
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static Button ButtonNamed(Window w, string startsWith) =>
        w.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string ?? "").StartsWith(startsWith, StringComparison.Ordinal));

    private static async Task Settle()
    {
        for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    [AvaloniaFact]
    public async Task CodeEntry_EmptyIsBlocked_WrongCodeKeepsInput_ResendShowsMessage_RightCodeCloses()
    {
        var owner = new Window();
        owner.Show();
        var dialogs = new Dialogs(() => owner);
        var submits = new List<string>();
        var resends = 0;

        var task = dialogs.CodeEntryAsync("Code", "Enter it", [new Dialogs.EntryField("code")],
            submit: v => { submits.Add(v[0]); return Task.FromResult(v[0] == "GOOD1" ? null : "wrong code"); },
            resend: () => { resends++; return Task.FromResult(new Dialogs.ResendResult(true, "sent again")); });

        var dlg = await WaitForDialog(owner);
        await Settle();
        var box = dlg.GetVisualDescendants().OfType<TextBox>().Single();
        var confirm = ButtonNamed(dlg, "Confirm");

        Assert.False(confirm.IsEnabled);        // empty: cannot submit, nothing resets
        Click(confirm);
        await Settle();
        Assert.Empty(submits);
        Assert.True(dlg.IsVisible);

        box.Text = "BAD99";
        await Settle();
        Assert.True(confirm.IsEnabled);
        Click(confirm);
        await Settle();
        Assert.Equal(["BAD99"], submits);
        Assert.True(dlg.IsVisible);             // still open after a wrong code
        Assert.Equal("BAD99", box.Text);        // and the input is kept
        Assert.Contains(dlg.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == "wrong code");

        Click(ButtonNamed(dlg, "Resend code"));
        await Settle();
        Assert.Equal(1, resends);
        Assert.Contains(dlg.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == "sent again");
        Assert.False(ButtonNamed(dlg, "Resend code").IsEnabled); // cooldown

        box.Text = "GOOD1";
        await Settle();
        Click(confirm);
        var result = await task;
        Assert.NotNull(result);
        Assert.Equal(["GOOD1"], result);
    }

    [AvaloniaFact]
    public async Task CodeEntry_Cancel_ReturnsNull()
    {
        var owner = new Window();
        owner.Show();
        var task = new Dialogs(() => owner).CodeEntryAsync("Code", "Enter it", [new Dialogs.EntryField("code")]);
        var dlg = await WaitForDialog(owner);
        Click(ButtonNamed(dlg, "Cancel"));
        Assert.Null(await task);
    }

    [AvaloniaFact]
    public void Accounts_CanBeMovedAndSorted_AndTheOrderIsSaved()
    {
        var dir = Path.Combine(Path.GetTempPath(), "arcline-ui-tests", Guid.NewGuid().ToString("N"));
        var vault = MaFileVault.Create(dir, "ui-test-passphrase", 100_000);
        foreach (var (id, name) in new[] { (1UL, "charlie"), (2UL, "alpha"), (3UL, "bravo") })
        {
            vault.Save(new SteamGuardAccount
            {
                AccountName = name,
                SharedSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(20)),
                IdentitySecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(20)),
                DeviceId = "android:test",
                Session = new SessionData { SteamId = id, AccessToken = "x.y.z", RefreshToken = "x.y.z" },
            });
        }
        var w = new MainWindow();
        var vm = new AccountsViewModel(vault, new Dialogs(() => w), () => { }, _ => { });
        w.Content = new AccountsView { DataContext = vm };
        w.Show();
        vm.Start();
        Dispatcher.UIThread.RunJobs();
        string Names() => string.Join(",", vm.Accounts.Select(a => a.Name));

        Assert.Equal("charlie,alpha,bravo", Names());
        vm.Selected = vm.Accounts[2];
        vm.MoveUpCommand.Execute(null);
        Assert.Equal("charlie,bravo,alpha", Names());
        Assert.Equal("bravo", vm.Selected!.Name);       // selection follows the moved account
        vm.MoveToTopCommand.Execute(null);
        Assert.Equal("bravo,charlie,alpha", Names());
        vm.MoveAccount(vm.Accounts[0], vm.Accounts[2]); // drag "bravo" onto "alpha"
        Assert.Equal("charlie,alpha,bravo", Names());
        vm.SortByNameCommand.Execute(null);
        Assert.Equal("alpha,bravo,charlie", Names());
        Assert.Equal("alpha,bravo,charlie", string.Join(",", MaFileVault.Open(dir).Entries.Select(e => e.AccountName)));
        vm.Dispose();
        w.Close();
    }
}
