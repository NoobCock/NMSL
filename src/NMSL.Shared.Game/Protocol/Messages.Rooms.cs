using System.Collections.Generic;
using System.IO;
using NMSL.Shared.Dto;

namespace NMSL.Shared.Protocol
{
    public class RoomListRequest : IMessage
    {
        public MsgType Type { get { return MsgType.RoomListRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class RoomListResponse : IMessage
    {
        public List<RoomInfo> Rooms = new List<RoomInfo>();
        public MsgType Type { get { return MsgType.RoomListResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Rooms.Count);
            foreach (var room in Rooms) room.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            int n = r.ReadCount();
            Rooms = new List<RoomInfo>(n);
            for (int i = 0; i < n; i++) Rooms.Add(RoomInfo.Read(r));
        }
    }

    public class RoomJoinRequest : IMessage
    {
        public int RoomId;
        public MsgType Type { get { return MsgType.RoomJoinRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(RoomId); }
        public void ReadBody(BinaryReader r) { RoomId = r.ReadInt32(); }
    }

    /// <summary>On Ok the client writes a FreeRoam session file and launches the game.</summary>
    public class RoomJoinResponse : IMessage
    {
        public bool Ok;
        /// <summary>"no_such_room", "room_full", "already_in_room".</summary>
        public string Error = "";
        public RoomInfo Room; // null when !Ok
        public string GameToken = "";
        public string ServerHost = "";
        public int ServerPort = ProtocolInfo.DefaultServerPort;
        public MsgType Type { get { return MsgType.RoomJoinResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(Room != null);
            if (Room != null) Room.Write(w);
            w.WriteStr(GameToken);
            w.WriteStr(ServerHost);
            w.Write(ServerPort);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            if (r.ReadBoolean()) Room = RoomInfo.Read(r);
            GameToken = r.ReadString();
            ServerHost = r.ReadString();
            ServerPort = r.ReadInt32();
        }
    }

    /// <summary>Platform-side leave: invalidates the token and drops the game connection.</summary>
    public class RoomLeaveRequest : IMessage
    {
        public MsgType Type { get { return MsgType.RoomLeaveRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class RoomPeerEntry
    {
        public byte PeerId;
        public string Username = "";
        public int Elo;
        /// <summary>v11: server division label for hold-Tab roster cards.</summary>
        public string Division = "";

        public void Write(BinaryWriter w)
        {
            w.Write(PeerId);
            w.WriteStr(Username);
            w.Write(Elo);
            w.WriteStr(Division);
        }

        public static RoomPeerEntry Read(BinaryReader r)
        {
            var e = new RoomPeerEntry();
            e.PeerId = r.ReadByte();
            e.Username = r.ReadString();
            e.Elo = r.ReadInt32();
            e.Division = r.ReadString();
            return e;
        }
    }

    /// <summary>Server → game on join and on every membership change: everyone in the
    /// room EXCEPT the receiver (peers only).</summary>
    public class RoomRoster : IMessage
    {
        public int RoomId;
        public List<RoomPeerEntry> Peers = new List<RoomPeerEntry>();
        public MsgType Type { get { return MsgType.RoomRoster; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(RoomId);
            w.Write(Peers.Count);
            foreach (var p in Peers) p.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            RoomId = r.ReadInt32();
            int n = r.ReadCount();
            Peers = new List<RoomPeerEntry>(n);
            for (int i = 0; i < n; i++) Peers.Add(RoomPeerEntry.Read(r));
        }
    }

    /// <summary>Fan-out of one peer's PosUpdate to everyone else in the room.</summary>
    public class RoomPeerPos : IMessage
    {
        public byte PeerId;
        /// <summary>Sender's own stream clock (seconds) for interpolation.</summary>
        public float T;
        public float PotX, PotY, PotRotDeg, HammerX, HammerY;
        public MsgType Type { get { return MsgType.RoomPeerPos; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(PeerId); w.Write(T);
            w.Write(PotX); w.Write(PotY); w.Write(PotRotDeg); w.Write(HammerX); w.Write(HammerY);
        }

        public void ReadBody(BinaryReader r)
        {
            PeerId = r.ReadByte(); T = r.ReadSingle();
            PotX = r.ReadSingle(); PotY = r.ReadSingle(); PotRotDeg = r.ReadSingle();
            HammerX = r.ReadSingle(); HammerY = r.ReadSingle();
        }
    }

    public class RoomPeerLeft : IMessage
    {
        public byte PeerId;
        public MsgType Type { get { return MsgType.RoomPeerLeft; } }
        public void WriteBody(BinaryWriter w) { w.Write(PeerId); }
        public void ReadBody(BinaryReader r) { PeerId = r.ReadByte(); }
    }
}
