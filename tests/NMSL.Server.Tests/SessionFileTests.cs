using NMSL.Shared;
using NMSL.Shared.Session;
using Xunit;

namespace NMSL.Server.Tests;

public class SessionFileTests
{
    [Fact]
    public void SaveThenLoad_RoundtripsAllFields()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "session.ini");
        var info = new SessionInfo
        {
            ServerHost = "192.168.1.50",
            ServerPort = 24555,
            GameToken = "tok_abc123",
            Mode = GameMode.Duel,
            ContextId = "match-42",
            PlayerName = "alice",
        };
        SessionFile.Save(info, path);

        var loaded = SessionFile.TryLoad(path);
        Assert.NotNull(loaded);
        Assert.Equal("192.168.1.50", loaded.ServerHost);
        Assert.Equal(24555, loaded.ServerPort);
        Assert.Equal("tok_abc123", loaded.GameToken);
        Assert.Equal(GameMode.Duel, loaded.Mode);
        Assert.Equal("match-42", loaded.ContextId);
        Assert.Equal("alice", loaded.PlayerName);
        Assert.True(loaded.WrittenUnixMs > 0, "WrittenUnixMs should be stamped on save");
    }

    [Fact]
    public void TryLoad_MissingFile_ReturnsNull()
    {
        using var dir = new TempDir();
        Assert.Null(SessionFile.TryLoad(Path.Combine(dir.Path, "nope.ini")));
    }

    [Fact]
    public void Delete_RemovesFile()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "session.ini");
        SessionFile.Save(new SessionInfo { GameToken = "t" }, path);
        Assert.True(File.Exists(path));
        SessionFile.Delete(path);
        Assert.False(File.Exists(path));
    }
}
