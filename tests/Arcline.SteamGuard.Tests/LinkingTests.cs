using System.Net;
using System.Security.Cryptography;
using System.Text;
using Arcline.SteamGuard.Crypto;
using Arcline.SteamGuard.Steam;
using Arcline.SteamGuard.Storage;

namespace Arcline.SteamGuard.Tests;

/// <summary>Adding an authenticator: where the code went, resending, Steam's rate limit, and diagnostics without secrets.</summary>
public class LinkingTests
{
    private sealed class FakeApi(Func<string, int, (string Body, int EResult)> respond) : HttpMessageHandler
    {
        public int AddCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("AddAuthenticator", StringComparison.Ordinal) && !path.Contains("Finalize", StringComparison.Ordinal)) AddCalls++;
            var (json, eresult) = path == "/ITwoFactorService/QueryTime/v1/"
                ? ($"{{\"response\":{{\"server_time\":\"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\"}}}}", 1)
                : respond(path, AddCalls);
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            resp.Headers.TryAddWithoutValidation("x-eresult", eresult.ToString());
            return Task.FromResult(resp);
        }
    }

    private static string NewAuthenticator(string revocation) =>
        "{\"response\":{\"status\":1,\"shared_secret\":\"" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(20)) +
        "\",\"identity_secret\":\"" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(20)) +
        "\",\"revocation_code\":\"" + revocation + "\",\"serial_number\":\"1\",\"server_time\":\"1731900000\",\"account_name\":\"acc\"," +
        "\"confirm_type\":1,\"phone_number_hint\":\"67\"}}";

    private static AuthenticatorLinker Linker(FakeApi fake)
    {
        var http = new SteamHttp(fake);
        return new AuthenticatorLinker(http, new SteamTime(http), TestData.Account().Session!);
    }

    [Fact]
    public async Task Add_ReportsWhereTheCodeWent()
    {
        var linker = Linker(new FakeApi((_, _) => (NewAuthenticator("R11111"), 1)));
        Assert.Equal(AuthenticatorLinker.LinkResult.AwaitingFinalization, await linker.AddAsync());
        Assert.Equal("67", linker.PhoneHint);
        Assert.Contains("ending in 67", linker.CodeDestination);
        Assert.Contains("Viber", linker.CodeDestination);
    }

    [Fact]
    public async Task Resend_IssuesNewPendingAuthenticator_WithNewRevocationCode()
    {
        var fake = new FakeApi((path, adds) => (NewAuthenticator(adds == 1 ? "R11111" : "R22222"), 1));
        var linker = Linker(fake);
        await linker.AddAsync();
        var firstSecret = linker.LinkedAccount!.SharedSecret;

        Assert.Null(await linker.ResendActivationCodeAsync());
        Assert.Equal(2, fake.AddCalls);
        Assert.Equal("R22222", linker.LinkedAccount!.RevocationCode);
        Assert.NotEqual(firstSecret, linker.LinkedAccount.SharedSecret);
    }

    [Fact]
    public async Task RateLimit_IsRecognised_OnAddResendAndFinalize()
    {
        var limited = Linker(new FakeApi((_, _) => ("{\"response\":{}}", 84)));
        Assert.Equal(AuthenticatorLinker.LinkResult.RateLimited, await limited.AddAsync());

        var fake = new FakeApi((path, adds) => path.Contains("Finalize", StringComparison.Ordinal) || adds > 1
            ? ("{\"response\":{}}", 84)
            : (NewAuthenticator("R11111"), 1));
        var linker = Linker(fake);
        await linker.AddAsync();
        Assert.Equal(AuthenticatorLinker.RateLimitMessage, await linker.ResendActivationCodeAsync());
        Assert.Equal(AuthenticatorLinker.FinalizeResult.RateLimited, await linker.FinalizeAsync("ABCDE"));
    }

    [Fact]
    public async Task Diagnostics_NeverContainSecretsOrCodes()
    {
        var messages = new List<string>();
        void Collect(string m) { lock (messages) messages.Add(m); }
        Diagnostics.Message += Collect;
        try
        {
            var linker = Linker(new FakeApi((path, _) => path.Contains("Finalize", StringComparison.Ordinal)
                ? ("{\"response\":{\"status\":89,\"success\":false}}", 1)
                : (NewAuthenticator("R77777"), 1)));
            await linker.AddAsync();
            Assert.Equal(AuthenticatorLinker.FinalizeResult.BadCode, await linker.FinalizeAsync("SECRETCODE"));
            var acc = linker.LinkedAccount!;
            List<string> snapshot;
            lock (messages) snapshot = messages.ToList();
            Assert.Contains(snapshot, m => m.StartsWith("AddAuthenticator:", StringComparison.Ordinal));
            Assert.Contains(snapshot, m => m.StartsWith("FinalizeAddAuthenticator:", StringComparison.Ordinal) && m.Contains("status=89", StringComparison.Ordinal));
            Assert.All(snapshot, m =>
            {
                Assert.DoesNotContain(acc.SharedSecret!, m);
                Assert.DoesNotContain(acc.IdentitySecret!, m);
                Assert.DoesNotContain("R77777", m);
                Assert.DoesNotContain("SECRETCODE", m);
                Assert.DoesNotContain("67", m); // not even the phone hint
            });
        }
        finally { Diagnostics.Message -= Collect; }
    }

    [Fact]
    public async Task LoginPrompts_DefaultToCodes_NotAppApproval()
    {
        ILoginPrompts prompts = new CodesOnly();
        Assert.False(await prompts.PreferAppApprovalAsync());
    }

    private sealed class CodesOnly : ILoginPrompts
    {
        public Task<string?> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) => Task.FromResult<string?>("x");
        public Task<string?> GetDeviceCodeAsync(bool previousCodeWasIncorrect) => Task.FromResult<string?>("x");
    }

    [Fact]
    public async Task PendingAccount_CanBeFinalizedLater_WithItsOwnSecretsAndDevice()
    {
        var pending = TestData.Account();
        pending.FullyEnrolled = false;
        var fake = new FakeApi((path, _) => path.Contains("Finalize", StringComparison.Ordinal)
            ? ("{\"response\":{\"status\":2,\"success\":true,\"want_more\":false}}", 1)
            : ("{}", 1));
        var http = new SteamHttp(fake);
        var linker = AuthenticatorLinker.ForPendingAccount(http, new SteamTime(http), pending);

        Assert.Equal(pending.DeviceId, linker.DeviceId);
        Assert.Same(pending, linker.LinkedAccount);
        Assert.Equal(AuthenticatorLinker.FinalizeResult.Success, await linker.FinalizeAsync("ABCDE"));
        Assert.True(pending.FullyEnrolled);
    }

    [Fact]
    public void Vault_PendingActivationFlag_IsPersisted_AndOmittedWhenFalse()
    {
        var dir = TestData.TempDir();
        using (var v = MaFileVault.Create(dir, "pending flag pass", MaFileEnvelope.MinIterations))
        {
            v.Save(TestData.Account(5, "p"));
            v.SetPendingActivation(5, true);
        }
        Assert.Contains("pending_activation", File.ReadAllText(Path.Combine(dir, "vault.json")));
        using (var v = MaFileVault.Open(dir))
        {
            Assert.True(v.GetEntry(5)!.PendingActivation);
            v.SetPendingActivation(5, false);
        }
        Assert.DoesNotContain("pending_activation", File.ReadAllText(Path.Combine(dir, "vault.json")));
    }

    [Fact]
    public void Vault_Reorder_IsPersisted_AndKeepsUnlistedAccounts()
    {
        var dir = TestData.TempDir();
        using (var v = MaFileVault.Create(dir, "reorder test pass", MaFileEnvelope.MinIterations))
        {
            v.Save(TestData.Account(1, "a"));
            v.Save(TestData.Account(2, "b"));
            v.Save(TestData.Account(3, "c"));
            v.Reorder([3, 1]);
        }
        using var vault = MaFileVault.Open(dir);
        Assert.Equal([3UL, 1UL, 2UL], vault.Entries.Select(e => e.SteamId).ToArray());
    }
}
