using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Admin management panel backend: rename, password reset (kicks sessions), account
/// deletion cascades + tombstone, timed bans with auto-lift, replay unflag/delete and the
/// audit trail written by every mutation.
/// </summary>
public sealed class AdminServiceTests
{
    private static string Sha(string plaintext)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plaintext))).ToLowerInvariant();

    private static bool HasAudit(HubFixture f, string action, string target)
        => f.Admin.ListAudit(0, 500).Rows.Any(a => a.Action == action && a.Target == target);

    // ---------- rename ----------

    [Fact]
    public void Rename_UpdatesDisplayName_PushesProfile_Audits()
    {
        using var f = new HubFixture();
        var (_, ch) = f.ConnectPlatform("alice");

        var (ok, error) = f.Admin.Rename("alice", "Alice the Great");
        Assert.True(ok, error);
        Assert.Equal("Alice the Great", f.Db.GetPlayerByUsername("alice")!.DisplayName);

        var push = ch.Last<ProfileUpdate>();
        Assert.NotNull(push);
        Assert.Equal("Alice the Great", push!.Profile.DisplayName);
        Assert.True(HasAudit(f, "rename", "alice"));
    }

    [Fact]
    public void Rename_RejectsInvalidNames()
    {
        using var f = new HubFixture();
        f.ConnectPlatform("alice");
        Assert.Equal("invalid_name", f.Admin.Rename("alice", "   ").Error);
        Assert.Equal("invalid_name", f.Admin.Rename("alice", new string('x', 41)).Error);
        Assert.Equal("not_found", f.Admin.Rename("nobody", "X").Error);
    }

    // ---------- password reset ----------

    [Fact]
    public void ResetPassword_KicksLiveSession_NewPasswordWorks_OldFails()
    {
        using var f = new HubFixture();
        var (_, ch) = f.ConnectPlatform("alice"); // registered with password hash "cafebabe"

        var (ok, error) = f.Admin.ResetPassword("alice", "hunter42");
        Assert.True(ok, error);

        // The live session was kicked.
        Assert.True(ch.Closed);
        var kicked = ch.Last<ErrorMsg>();
        Assert.NotNull(kicked);
        Assert.Equal("password_reset", kicked!.Code);

        // Old credentials are dead, the new password (client-side SHA-256) logs in.
        Assert.Equal("bad_credentials", f.Accounts.Login("alice", "cafebabe").Error);
        var (player, loginError) = f.Accounts.Login("alice", Sha("hunter42"));
        Assert.Null(loginError);
        Assert.NotNull(player);
        Assert.True(HasAudit(f, "password_reset", "alice"));
    }

    // ---------- delete account ----------

    [Fact]
    public void DeleteAccount_CascadesQueueMatchAndSessions_Tombstones()
    {
        using var f = new HubFixture();
        var (sa, chA) = f.ConnectPlatform("alice");
        var (sb, chB) = f.ConnectPlatform("bob");
        long aliceId = f.Db.GetPlayerByUsername("alice")!.Id;

        // Alice has a stored replay whose history row must survive the deletion.
        long replayId = f.Db.InsertReplay(aliceId, (byte)GameMode.Speedrun, "ctx", 60_000, 60_000, "", f.Clock.UnixMs);

        // Queue both into a match (WaitingAccept).
        f.Hub.OnMessage(sa, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.OnMessage(sb, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.Tick();
        Assert.NotNull(chB.Last<MatchFound>());

        var (ok, error) = f.Admin.DeleteAccount("alice");
        Assert.True(ok, error);

        // Match cancelled as aborted; the opponent was told.
        var cancelled = chB.Last<MatchCancelled>();
        Assert.NotNull(cancelled);
        Assert.Equal("aborted", cancelled!.Reason);
        Assert.Empty(f.Hub.ActiveMatches);
        Assert.Empty(f.Hub.QueueEntries);

        // Alice's session was closed with account_deleted.
        Assert.True(chA.Closed);
        Assert.Equal("account_deleted", chA.Last<ErrorMsg>()!.Code);

        // Tombstone: username recycled to deleted:<id>, login impossible, name freed up.
        Assert.Null(f.Db.GetPlayerByUsername("alice"));
        var tombstone = f.Db.GetPlayerById(aliceId);
        Assert.NotNull(tombstone);
        Assert.Equal($"deleted:{aliceId}", tombstone!.Username);
        Assert.True(tombstone.Banned);
        Assert.Equal("bad_credentials", f.Accounts.Login($"deleted:{aliceId}", "cafebabe").Error);

        // History rows keep resolving through the tombstone.
        var replay = f.Db.GetReplay(replayId);
        Assert.NotNull(replay);
        Assert.Equal($"deleted:{aliceId}", replay!.Username);

        Assert.True(HasAudit(f, "delete_account", "alice"));
    }

    [Fact]
    public void DeleteAccount_RemovesFromRoom()
    {
        using var f = new HubFixture();
        var (sa, chA) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(sa, new RoomJoinRequest { RoomId = 1 });
        Assert.True(chA.Last<RoomJoinResponse>()!.Ok);
        Assert.Equal(1, f.Hub.RoomStatuses[0].PlayerCount);

        Assert.True(f.Admin.DeleteAccount("alice").Ok);
        Assert.Equal(0, f.Hub.RoomStatuses[0].PlayerCount);
    }

    // ---------- ban / unban ----------

    [Fact]
    public void Ban_StoresReason_KeepsLogin_ProfileCcfst()
    {
        using var f = new HubFixture();
        var (s, ch) = f.ConnectPlatform("alice");

        Assert.True(f.Admin.Ban("alice", "griefing", durationMs: 0).Ok);
        // Platform session stays open (restricted); profile pushed as ccfst.
        Assert.False(ch.Closed);
        var profile = ch.Last<ProfileUpdate>()?.Profile;
        Assert.NotNull(profile);
        Assert.True(profile!.Banned);
        Assert.Equal("ccfst", profile.Division);

        var row = f.Db.GetPlayerByUsername("alice")!;
        Assert.True(row.Banned);
        Assert.Equal("griefing", row.BanReason);
        Assert.Equal(0, row.BanUntilUnixMs);

        // Re-login is allowed while banned.
        var (again, error) = f.Accounts.Login("alice", "cafebabe");
        Assert.Null(error);
        Assert.True(again!.Banned);
        Assert.Equal("ccfst", again.ToProfile().Division);

        // Ranked queue blocked; bot duel path remains open (not tested end-to-end here).
        f.Hub.OnMessage(s, new QueueJoinRequest());
        Assert.Equal("banned_bots_only", ch.Last<ErrorMsg>()!.Code);

        Assert.True(HasAudit(f, "ban", "alice"));
        Assert.True(f.Admin.Unban("alice").Ok);
        var lifted = f.Db.GetPlayerByUsername("alice")!;
        Assert.False(lifted.Banned);
        Assert.Equal("", lifted.BanReason);
        Assert.True(HasAudit(f, "unban", "alice"));
    }

    [Fact]
    public void TimedBan_ActiveUntilExpiry_AutoLiftsAtLogin()
    {
        using var f = new HubFixture();
        f.ConnectPlatform("alice");
        const long hourMs = 3_600_000;

        Assert.True(f.Admin.Ban("alice", "cooldown", durationMs: hourMs).Ok);
        var row = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(f.Clock.UnixMs + hourMs, row.BanUntilUnixMs);

        // Still inside the window: login succeeds but still banned.
        f.Clock.Advance(hourMs - 1);
        var (still, err1) = f.Accounts.Login("alice", "cafebabe");
        Assert.Null(err1);
        Assert.True(still!.Banned);

        // Past expiry: the login auto-lifts the ban.
        f.Clock.Advance(2);
        var (player, error) = f.Accounts.Login("alice", "cafebabe");
        Assert.Null(error);
        Assert.NotNull(player);
        Assert.False(player!.Banned);

        var fresh = f.Db.GetPlayerByUsername("alice")!;
        Assert.False(fresh.Banned);
        Assert.Equal("", fresh.BanReason);
        Assert.Equal(0, fresh.BanUntilUnixMs);
        Assert.True(HasAudit(f, "ban_autolift", "alice"));
    }

    // ---------- replay library ----------

    [Fact]
    public void UnflagReplay_ClearsFlag_AuditsOldReason()
    {
        using var f = new HubFixture();
        f.ConnectPlatform("alice");
        long aliceId = f.Db.GetPlayerByUsername("alice")!.Id;
        long id = f.Db.InsertReplay(aliceId, (byte)GameMode.Speedrun, "ctx", 16_000, 16_000, "", f.Clock.UnixMs,
            flagged: true, flagReason: "TELEPORT_UP x3");

        var (ok, error) = f.Admin.UnflagReplay(id);
        Assert.True(ok, error);
        var row = f.Db.GetReplay(id)!;
        Assert.False(row.Flagged);
        Assert.Equal("", row.FlagReason);

        var audit = f.Admin.ListAudit(0, 10).Rows.FirstOrDefault(a => a.Action == "replay_unflag");
        Assert.NotNull(audit);
        Assert.Contains("TELEPORT_UP x3", audit!.Detail);

        // Second unflag is refused.
        Assert.Equal("not_flagged", f.Admin.UnflagReplay(id).Error);
    }

    [Fact]
    public void DeleteReplay_RemovesRowAndFile_RefusedWhileInBotLibrary()
    {
        using var f = new HubFixture();
        f.ConnectPlatform("alice");
        long aliceId = f.Db.GetPlayerByUsername("alice")!.Id;
        long id = f.Db.InsertReplay(aliceId, (byte)GameMode.Speedrun, "ctx", 90_000, 90_000, "", f.Clock.UnixMs);
        string path = f.Replays.Save(id, new byte[] { 1, 2, 3 });
        f.Db.UpdateReplayPath(id, path);

        // Guard: a bot-library entry pins the replay.
        long botId = f.Db.InsertBotReplay(id, "pinned", 0, "alice", f.Clock.UnixMs);
        Assert.Equal("bot_library_entry", f.Admin.DeleteReplay(id).Error);
        Assert.NotNull(f.Db.GetReplay(id));

        f.Db.DeleteBotReplay(botId);
        var (ok, error) = f.Admin.DeleteReplay(id);
        Assert.True(ok, error);
        Assert.Null(f.Db.GetReplay(id));
        Assert.False(File.Exists(path));
        Assert.True(HasAudit(f, "replay_delete", $"replay {id}"));
    }

    [Fact]
    public void ListReplays_Filters_ByPlayerModeAndFlag()
    {
        using var f = new HubFixture();
        f.ConnectPlatform("alice");
        f.ConnectPlatform("bob");
        long aliceId = f.Db.GetPlayerByUsername("alice")!.Id;
        long bobId = f.Db.GetPlayerByUsername("bob")!.Id;
        f.Db.InsertReplay(aliceId, (byte)GameMode.Speedrun, "a1", 60_000, 60_000, "", f.Clock.UnixMs);
        f.Db.InsertReplay(aliceId, (byte)GameMode.Duel, "a2", -1, 30_000, "", f.Clock.UnixMs, flagged: true, flagReason: "X");
        f.Db.InsertReplay(bobId, (byte)GameMode.Speedrun, "b1", 50_000, 50_000, "", f.Clock.UnixMs);

        Assert.Equal(3, f.Admin.ListReplays("", 255, flaggedOnly: false, 0, 100).Total);
        Assert.Equal(2, f.Admin.ListReplays("ali", 255, flaggedOnly: false, 0, 100).Total);
        Assert.Equal(2, f.Admin.ListReplays("", (byte)GameMode.Speedrun, flaggedOnly: false, 0, 100).Total);

        var flagged = f.Admin.ListReplays("", 255, flaggedOnly: true, 0, 100);
        var single = Assert.Single(flagged.Rows);
        Assert.Equal("a2", single.ContextId);
    }
}
