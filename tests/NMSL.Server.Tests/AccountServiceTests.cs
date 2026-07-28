using NMSL.Server.Core;
using Xunit;

namespace NMSL.Server.Tests;

public class AccountServiceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Db _db;
    private readonly AccountService _svc;

    public AccountServiceTests()
    {
        _db = new Db(Path.Combine(_dir.Path, "accounts.db"));
        _svc = new AccountService(_db, new FakeClock());
    }

    public void Dispose()
    {
        _db.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public void Register_Succeeds_WithStartRating()
    {
        var (player, error) = _svc.Register("alice", "Alice A", "deadbeef");
        Assert.Null(error);
        Assert.NotNull(player);
        Assert.True(player.Id > 0);
        Assert.Equal("alice", player.Username);
        Assert.Equal("Alice A", player.DisplayName);
        Assert.Equal(1000, player.Elo);
        Assert.Equal(-1, player.BestSpeedrunMs);
        // The stored hash must not be the client-side hash.
        Assert.NotEqual("deadbeef", player.PassHash.ToLowerInvariant());
        Assert.NotEmpty(player.PassSalt);
    }

    [Fact]
    public void Register_DuplicateName_IsRejected_CaseInsensitive()
    {
        Assert.Null(_svc.Register("alice", "", "aa").Error);
        Assert.Equal("name_taken", _svc.Register("alice", "", "bb").Error);
        Assert.Equal("name_taken", _svc.Register("ALICE", "", "bb").Error);
    }

    [Theory]
    [InlineData("ab")]             // too short
    [InlineData("a_very_long_username_x")] // too long (21)
    [InlineData("bad name")]       // space
    [InlineData("naïve")]          // non-ascii
    [InlineData("")]
    public void Register_InvalidUsername_IsRejected(string username)
        => Assert.Equal("invalid_username", _svc.Register(username, "", "aa").Error);

    [Fact]
    public void Login_Succeeds_WithCorrectPassword()
    {
        _svc.Register("bob", "", "s3cret-sha256-hex");
        var (player, error) = _svc.Login("bob", "s3cret-sha256-hex");
        Assert.Null(error);
        Assert.Equal("bob", player!.Username);
    }

    [Fact]
    public void Login_WrongPassword_IsRejected()
    {
        _svc.Register("bob", "", "rightpass");
        Assert.Equal("bad_credentials", _svc.Login("bob", "wrongpass").Error);
    }

    [Fact]
    public void Login_UnknownUser_IsRejected()
        => Assert.Equal("bad_credentials", _svc.Login("ghost", "x").Error);

    [Fact]
    public void Login_Banned_IsAllowed_WithBannedFlag()
    {
        var (player, _) = _svc.Register("cheater", "", "pw");
        _db.SetBanned(player!.Id, true);
        var (banned, error) = _svc.Login("cheater", "pw");
        Assert.Null(error);
        Assert.NotNull(banned);
        Assert.True(banned.Banned);
        Assert.Equal("ccfst", banned.ToProfile().Division);
        _db.SetBanned(player.Id, false);
        var (ok, err2) = _svc.Login("cheater", "pw");
        Assert.Null(err2);
        Assert.False(ok!.Banned);
        Assert.Equal("Furniture", ok.ToProfile().Division);
    }

    [Fact]
    public void SaltsDiffer_BetweenAccounts()
    {
        var a = _svc.Register("user_one", "", "same").Player!;
        var b = _svc.Register("user_two", "", "same").Player!;
        Assert.NotEqual(a.PassSalt, b.PassSalt);
        Assert.NotEqual(a.PassHash, b.PassHash);
    }
}
