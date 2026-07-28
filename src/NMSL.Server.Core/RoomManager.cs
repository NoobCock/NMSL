using NMSL.Shared.Dto;

namespace NMSL.Server.Core;

/// <summary>One free-roam room member. PeerId is the slot index, stable for the whole stay.</summary>
internal sealed class RoomMember
{
    public long PlayerId;
    public string Username = "";
    public int Elo;
    public byte PeerId;
    /// <summary>The platform connection that joined the room.</summary>
    public ClientSession? PlatformConn;
    /// <summary>The in-game mod connection, once its GameHello arrives.</summary>
    public ClientSession? GameConn;
    /// <summary>The one-time join token, kept so a leave can invalidate it when still unused.</summary>
    public string GameToken = "";
}

/// <summary>
/// A persistent free-roam room (v5). All mutation happens under the hub's global lock;
/// the pos fan-out hot path never locks — it only reads the immutable <see cref="Fanout"/>
/// snapshot, which is rebuilt on every membership or game-connection change.
/// </summary>
internal sealed class Room
{
    private readonly RoomMember?[] _slots;

    public Room(int id, RoomConfig cfg)
    {
        Id = id;
        Config = cfg;
        Name = cfg.Name;
        MaxPlayers = Math.Clamp(cfg.MaxPlayers, 1, 255);
        PosRateHz = cfg.PosRateHz;
        CollisionEnabled = cfg.CollisionEnabled;
        _slots = new RoomMember?[MaxPlayers];
    }

    /// <summary>The config this room was built from (kept so admin edits can sync ServerConfig.Rooms).</summary>
    public RoomConfig Config { get; }

    public int Id { get; }
    public string Name { get; }
    public int MaxPlayers { get; }
    public byte PosRateHz { get; }
    public bool CollisionEnabled { get; }

    /// <summary>Game connections of the current members; the lock-free fan-out iterates this stable array.</summary>
    public volatile ClientSession[] Fanout = Array.Empty<ClientSession>();

    public int MemberCount { get; private set; }

    public bool IsFull => MemberCount >= MaxPlayers;

    public IEnumerable<RoomMember> Members
    {
        get
        {
            foreach (var m in _slots)
                if (m != null)
                    yield return m;
        }
    }

    public RoomMember? MemberOf(long playerId)
    {
        foreach (var m in _slots)
            if (m != null && m.PlayerId == playerId)
                return m;
        return null;
    }

    /// <summary>Seats a new member in the lowest free slot; null when full.</summary>
    public RoomMember? Add(long playerId, string username, int elo, ClientSession platformConn)
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] == null)
            {
                var m = new RoomMember
                {
                    PlayerId = playerId,
                    Username = username,
                    Elo = elo,
                    PeerId = (byte)i,
                    PlatformConn = platformConn,
                };
                _slots[i] = m;
                MemberCount++;
                return m;
            }
        }
        return null;
    }

    /// <summary>Frees the member's slot. Idempotent: false when the member is already gone.</summary>
    public bool Remove(RoomMember m)
    {
        if (_slots[m.PeerId] != m)
            return false;
        _slots[m.PeerId] = null;
        MemberCount--;
        return true;
    }

    /// <summary>Rebuild the fan-out snapshot; call after every membership/game-conn change (under the hub lock).</summary>
    public void RebuildFanout()
    {
        var list = new List<ClientSession>(MemberCount);
        foreach (var m in _slots)
            if (m?.GameConn is { } gc)
                list.Add(gc);
        Fanout = list.ToArray();
    }

    public RoomInfo ToInfo() => new()
    {
        Id = Id,
        Name = Name,
        PlayerCount = (byte)MemberCount,
        MaxPlayers = (byte)MaxPlayers,
        PosRateHz = PosRateHz,
        CollisionEnabled = CollisionEnabled,
    };
}

/// <summary>
/// The configured free-roam rooms. Ids start at 1 in config order and stay stable for a
/// room's whole lifetime; admin add/remove (under the hub lock) hands out fresh ids so a
/// removed room's id is never recycled.
/// </summary>
internal sealed class RoomManager
{
    private readonly List<Room> _rooms = new();
    private int _nextId = 1;

    public RoomManager(IEnumerable<RoomConfig> configs)
    {
        foreach (var cfg in configs)
            _rooms.Add(new Room(_nextId++, cfg));
    }

    public IReadOnlyList<Room> Rooms => _rooms;

    public Room? Get(int id) => _rooms.FirstOrDefault(r => r.Id == id);

    /// <summary>Adds a room live (admin). Caller keeps ServerConfig.Rooms in sync.</summary>
    public Room Add(RoomConfig cfg)
    {
        var room = new Room(_nextId++, cfg);
        _rooms.Add(room);
        return room;
    }

    /// <summary>Removes a room live (admin); the caller must evict members first.</summary>
    public bool Remove(int id)
        => _rooms.RemoveAll(r => r.Id == id) > 0;

    /// <summary>Rebuilds a room from a new config under the same id (admin edit; members already evicted).</summary>
    public bool Replace(int id, RoomConfig cfg)
    {
        int index = _rooms.FindIndex(r => r.Id == id);
        if (index < 0)
            return false;
        _rooms[index] = new Room(id, cfg);
        return true;
    }

    /// <summary>One room membership per account, so a player-id lookup is unambiguous.</summary>
    public bool TryFindMember(long playerId, out Room room, out RoomMember member)
    {
        foreach (var r in _rooms)
        {
            if (r.MemberOf(playerId) is { } m)
            {
                room = r;
                member = m;
                return true;
            }
        }
        room = null!;
        member = null!;
        return false;
    }
}
