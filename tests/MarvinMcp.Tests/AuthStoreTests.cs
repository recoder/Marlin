using MarvinMcp.Auth;
using Microsoft.Data.Sqlite;

namespace MarvinMcp.Tests;

public sealed class AuthStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "marvin-mcp-tests", Guid.NewGuid().ToString("N"));
    private readonly AuthStore _store;

    public AuthStoreTests()
    {
        _store = new AuthStore(Path.Combine(_dir, "marvin.db"));
        _store.Initialize();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Clients_UpsertAndRead()
    {
        _store.UpsertClient(new ClientRecord("c1", "First", ["https://a.test/cb"], "dynamic", 10));
        _store.UpsertClient(new ClientRecord("c1", "Renamed", ["https://a.test/cb", "https://a.test/cb2"], "dynamic", 10));

        var client = _store.GetClient("c1");
        Assert.NotNull(client);
        Assert.Equal("Renamed", client!.ClientName);
        Assert.Equal(["https://a.test/cb", "https://a.test/cb2"], client.RedirectUris);
        Assert.Equal("dynamic", client.Source);
        Assert.Null(_store.GetClient("missing"));
    }

    [Fact]
    public void Grants_AreListedAndRevoked()
    {
        _store.UpsertClient(new ClientRecord("c1", "Laptop client", ["https://a.test/cb"], "dynamic", 0));
        _store.CreateGrant("g1", "home", "c1", [1, 2], [3, 4], 1_000);
        _store.CreateGrant("g2", null, "c1", [1, 2], null, 2_000);
        _store.AddAccessToken("a1", "g1", "c1", "code1", 9_999_999);
        _store.AddRefreshToken("r1", "g1", "c1", "code1", 9_999_999);
        _store.CreateAuthCode(new AuthCodeRecord("unused", "c1", "https://a.test/cb", "challenge", "resource", "g1", 9_999_999, null));
        _store.CreateAuthCode(new AuthCodeRecord("used", "c1", "https://a.test/cb", "challenge", "resource", "g1", 9_999_999, null));
        Assert.True(_store.TryMarkAuthCodeUsed("used", 500));

        Assert.Equal("home", _store.GetGrant("g1")!.Label);
        Assert.Equal([1, 2], _store.GetGrant("g1")!.ApiTokenEncrypted);
        Assert.Equal([3, 4], _store.GetGrant("g1")!.FullTokenEncrypted);
        Assert.Null(_store.GetGrant("g2")!.FullTokenEncrypted);

        var rows = _store.ListConnections();
        Assert.Equal(2, rows.Count);
        Assert.Equal(new ConnectionListItem("g1", "home", "Laptop client", true, 1_000, false), rows[0]);
        Assert.Equal(new ConnectionListItem("g2", null, "Laptop client", false, 2_000, false), rows[1]);

        Assert.True(_store.RevokeConnection("g1", 5_000));
        Assert.False(_store.RevokeConnection("g1", 5_001));
        Assert.False(_store.RevokeConnection("missing", 5_001));

        Assert.Equal(5_000, _store.GetGrant("g1")!.RevokedAt);
        Assert.Equal(5_000, _store.GetAccessToken("a1")!.RevokedAt);
        Assert.Equal(5_000, _store.GetRefreshToken("r1")!.RevokedAt);
        Assert.Null(_store.GetAuthCode("unused"));
        Assert.NotNull(_store.GetAuthCode("used"));
        Assert.Null(_store.GetGrant("g2")!.RevokedAt);
    }

    [Fact]
    public void AuthCodes_AreSingleUse()
    {
        _store.CreateAuthCode(new AuthCodeRecord("hash", "c1", "https://a.test/cb", "challenge", "resource", "g1", 100, null));
        Assert.True(_store.TryMarkAuthCodeUsed("hash", 50));
        Assert.False(_store.TryMarkAuthCodeUsed("hash", 51));
        Assert.Equal(50, _store.GetAuthCode("hash")!.UsedAt);
    }

    [Fact]
    public void RevokeIssuedByCode_OnlyTouchesThatCode()
    {
        _store.CreateGrant("g1", null, "c1", [1], null, 1);
        _store.AddAccessToken("a1", "g1", "c1", "code1", 100);
        _store.AddAccessToken("a2", "g1", "c1", "code2", 100);
        _store.AddRefreshToken("r1", "g1", "c1", "code1", 100);

        _store.RevokeIssuedByCode("code1", 50);

        Assert.Equal(50, _store.GetAccessToken("a1")!.RevokedAt);
        Assert.Equal(50, _store.GetRefreshToken("r1")!.RevokedAt);
        Assert.Null(_store.GetAccessToken("a2")!.RevokedAt);
        Assert.NotNull(_store.GetGrant("g1"));
    }

    [Fact]
    public void RefreshRotation_IsMarkedOnce()
    {
        _store.AddRefreshToken("r1", "g1", "c1", null, 100);
        Assert.True(_store.MarkRefreshRotated("r1", 60));
        Assert.False(_store.MarkRefreshRotated("r1", 61));
        Assert.Equal(60, _store.GetRefreshToken("r1")!.RotatedAt);
        Assert.False(_store.MarkRefreshRotated("missing", 61));
    }
}
