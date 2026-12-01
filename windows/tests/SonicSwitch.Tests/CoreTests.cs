using SonicSwitch.Core;

namespace SonicSwitch.Tests;

public class ShortcutImportTests
{
    [Fact]
    public void ParsesNecliConnectArguments()
    {
        var o = Necli.ParseConnectArguments("connect -s 192.0.2.1:443 -u \"Jean Dupont\" -p secret -d corp");
        Assert.Equal("192.0.2.1:443", o["s"]);
        Assert.Equal("Jean Dupont", o["u"]);
        Assert.Equal("secret", o["p"]);
        Assert.Equal("corp", o["d"]);
        Assert.Empty(Necli.ParseConnectArguments("connect -s"));
    }
}

public class ProfileTests
{
    [Theory]
    [InlineData(" vpn.exemple.fr:4433 ", "vpn.exemple.fr:4433")]
    [InlineData("https://vpn.exemple.fr/", "vpn.exemple.fr")]
    [InlineData("vpn.exemple.fr:443", "vpn.exemple.fr")]
    [InlineData("192.0.2.1:4433", "192.0.2.1:4433")]
    public void NormalizesServer(string input, string expected) =>
        Assert.Equal(expected, new VpnProfile { Name = "a", Username = "u", Server = input }.Validated().Server);

    [Theory]
    [InlineData("")]
    [InlineData("vpn.exemple.fr/path")]
    [InlineData("user:pw@vpn.exemple.fr")]
    [InlineData("http://vpn.exemple.fr")]
    [InlineData("vpn exemple.fr")]
    [InlineData("vpn.exemple.fr?x=1")]
    public void RejectsInvalidServer(string input) =>
        Assert.Throws<VpnException>(() => new VpnProfile { Name = "a", Username = "u", Server = input }.Validated());

    [Fact]
    public void RequiresNameAndUserAndDefaultsDomain()
    {
        Assert.Throws<VpnException>(() => new VpnProfile { Username = "u", Server = "s" }.Validated());
        Assert.Throws<VpnException>(() => new VpnProfile { Name = "a", Server = "s" }.Validated());
        Assert.Equal("LocalDomain", new VpnProfile { Name = "a", Username = "u", Server = "s" }.Validated().Domain);
    }

    [Fact]
    public void SortsFavoritesFirst()
    {
        var sorted = VpnProfile.Sorted([new() { Name = "b" }, new() { Name = "z", Favorite = true }, new() { Name = "A" }]);
        Assert.Equal(["z", "A", "b"], sorted.Select(p => p.Name));
    }
}

public class NecliTests
{
    [Fact]
    public void ParsesStatus()
    {
        Assert.Equal(VpnState.Disconnected, Necli.ParseStatus("Status: Disconnected\r\n"));
        Assert.Equal(VpnState.Connected, Necli.ParseStatus("Status: Connected\r\nReceived: 12"));
        Assert.Equal(VpnState.Unknown, Necli.ParseStatus("garbage"));
    }

    [Fact]
    public void BuildsConnectArgumentsAsSeparateValues()
    {
        var p = new VpnProfile { Server = "vpn:4433", Username = "u ser", Domain = "Local Domain" };
        Assert.Equal(["connect", "-s", "vpn:4433", "-u", "u ser", "-p", "p\"w d", "-d", "Local Domain"],
                     Necli.ConnectArguments(p, "p\"w d"));
    }

    [Theory]
    [InlineData("Connected successfully.", NecliEventKind.Connected)]
    [InlineData("Connecting...", NecliEventKind.None)]
    [InlineData("The server is not reachable. The server may be down", NecliEventKind.Failed)]
    [InlineData("incorrect user/password.", NecliEventKind.Failed)]
    [InlineData("One or more errors were found in the Secure Sockets Layer (SSL) certificate sent by the server!", NecliEventKind.Failed)]
    [InlineData("Please input the One Time Password:", NecliEventKind.CodeRequested)]
    [InlineData("Please input the Token code:", NecliEventKind.CodeRequested)]
    [InlineData("Failed to do OTP authentication.", NecliEventKind.Failed)]
    public void ClassifiesOutput(string line, NecliEventKind kind) => Assert.Equal(kind, Necli.Classify(line).Kind);

    [Fact]
    public void ParsesProfileTableAndSkipsOverflowRows()
    {
        // Captured from NetExtender 10.2.341 (test data only).
        const string output =
            "                Name              Server         Domain       UserName\r\n" +
            "     1DD81729F32F738     192.0.2.10:4433     TestDomain       testuser\r\n" +
            "     1DD81726AD81BC9         127.0.0.1:9       testuser               \r\n" +
            "     1DD81729F3D9608vpn-long-name.example.invalidLong Domain Nameuser.with.long.name\r\n";
        var profiles = Necli.ParseProfiles(output);
        Assert.Equal(2, profiles.Count);
        Assert.Equal(("192.0.2.10:4433", "TestDomain", "testuser", "192.0.2.10:4433 (testuser)"),
                     (profiles[0].Server, profiles[0].Domain, profiles[0].Username, profiles[0].Name));
        Assert.Equal(("127.0.0.1:9", "", "127.0.0.1:9"), (profiles[1].Server, profiles[1].Username, profiles[1].Name));
        Assert.Empty(Necli.ParseProfiles("                Name              Server         Domain       UserName\r\n"));
    }
}

public class StorageTests
{
    [Fact]
    public void ProfileStoreRoundTrips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SonicSwitchTests-" + Guid.NewGuid());
        try
        {
            var store = new ProfileStore(dir);
            Assert.Empty(store.Load());
            var p = new VpnProfile { Name = "a", Server = "s", Username = "u", Domain = "d", Favorite = true };
            store.Save([p]);
            Assert.Equal([p], store.Load());
            Assert.DoesNotContain("password", File.ReadAllText(store.FilePath), StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void VaultSavesReadsAndDeletes()
    {
        var vault = new PasswordVault("SonicSwitchTest:");
        var id = Guid.NewGuid();
        try
        {
            Assert.Null(vault.Read(id));
            vault.Save("pé+%&w", id);
            Assert.True(vault.Contains(id));
            Assert.Equal("pé+%&w", vault.Read(id));
            vault.Save("autre", id);
            Assert.Equal("autre", vault.Read(id));
        }
        finally { vault.Delete(id); }
        Assert.False(vault.Contains(id));
        vault.Delete(id); // deleting a missing secret is not an error
    }
}

public class ConnectorTests
{
    sealed class FakeTransport : IVpnTransport
    {
        public VpnState State = VpnState.Disconnected;
        public bool IgnoreDisconnect, FailConnect;
        public readonly List<string> Calls = [];
        public Task EnsureClientAvailableAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<VpnState> StatusAsync(CancellationToken ct) => Task.FromResult(State);
        public Task DisconnectAsync(CancellationToken ct)
        {
            Calls.Add("disconnect");
            if (!IgnoreDisconnect) State = VpnState.Disconnected;
            return Task.CompletedTask;
        }
        public async Task ConnectAsync(VpnProfile p, string pw, Func<string, Task<string?>> askCode, CancellationToken ct)
        {
            Calls.Add($"connect {p.Server} {p.Username} {pw} {p.Domain} code={await askCode("Token code:")}");
            if (FailConnect) throw new VpnException("NetExtender : incorrect user/password.");
            State = VpnState.Connected;
        }
    }

    static readonly VpnProfile A = new() { Name = "A", Server = "a.example:4433", Username = "u" };
    static readonly VpnProfile B = new() { Name = "B", Server = "b.example", Username = "v", Domain = "Corp" };
    static VpnConnector Make(FakeTransport t) =>
        new(t, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(10));
    static Task Connect(VpnConnector c, VpnProfile p, string? pw = "pw") =>
        c.ConnectAsync(p, pw, _ => Task.FromResult<string?>("123456"), _ => { }, CancellationToken.None);

    [Fact]
    public async Task SwitchesByDisconnectingFirst()
    {
        var t = new FakeTransport();
        var c = Make(t);
        await Connect(c, A);
        await Connect(c, B);
        Assert.Equal(["connect a.example:4433 u pw LocalDomain code=123456", "disconnect", "connect b.example v pw Corp code=123456"], t.Calls);
        Assert.Equal(B.Id, c.ActiveProfile);
    }

    [Fact]
    public async Task SkipsWhenProfileAlreadyActive()
    {
        var t = new FakeTransport();
        var c = Make(t);
        await Connect(c, A);
        await Connect(c, A);
        Assert.Single(t.Calls);
    }

    [Fact]
    public async Task DoesNotConnectWhenPreviousTunnelStays()
    {
        var t = new FakeTransport { State = VpnState.Connected, IgnoreDisconnect = true };
        await Assert.ThrowsAsync<VpnException>(() => Connect(Make(t), A));
        Assert.Equal(["disconnect"], t.Calls);
    }

    [Fact]
    public async Task RefusesUnknownStateAndMissingPassword()
    {
        var t = new FakeTransport { State = VpnState.Unknown };
        await Assert.ThrowsAsync<VpnException>(() => Connect(Make(t), A));
        await Assert.ThrowsAsync<VpnException>(() => Connect(Make(new FakeTransport()), A, pw: null));
        Assert.Empty(t.Calls);
    }

    [Fact]
    public async Task ReportsFailureAndForgetsActiveProfileOnDisconnect()
    {
        var t = new FakeTransport();
        var c = Make(t);
        await Connect(c, A);
        t.FailConnect = true;
        var e = await Assert.ThrowsAsync<VpnException>(() => Connect(c, B));
        Assert.Contains("incorrect", e.Message);
        Assert.Null(c.ActiveProfile);
    }
}
