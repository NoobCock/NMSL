using System.IO;

namespace NMSL.Shared.Protocol
{
    public class Ping : IMessage
    {
        public long UnixMs;
        public MsgType Type { get { return MsgType.Ping; } }
        public void WriteBody(BinaryWriter w) { w.Write(UnixMs); }
        public void ReadBody(BinaryReader r) { UnixMs = r.ReadInt64(); }
    }

    public class Pong : IMessage
    {
        public long UnixMs;
        public MsgType Type { get { return MsgType.Pong; } }
        public void WriteBody(BinaryWriter w) { w.Write(UnixMs); }
        public void ReadBody(BinaryReader r) { UnixMs = r.ReadInt64(); }
    }

    public class ErrorMsg : IMessage
    {
        public string Code = "";
        public string Message = "";
        public MsgType Type { get { return MsgType.Error; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Code); w.WriteStr(Message); }
        public void ReadBody(BinaryReader r) { Code = r.ReadString(); Message = r.ReadString(); }
    }

    /// <summary>v2: server-originated notice (admin broadcast, maintenance warnings).</summary>
    public class ServerNotice : IMessage
    {
        public NoticeLevel Level = NoticeLevel.Info;
        public string Text = "";
        public MsgType Type { get { return MsgType.ServerNotice; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Level); w.WriteStr(Text); }
        public void ReadBody(BinaryReader r) { Level = (NoticeLevel)r.ReadByte(); Text = r.ReadString(); }
    }

    /// <summary>v10: player or in-game client submits a chat line.</summary>
    public class ChatSend : IMessage
    {
        public string Text = "";
        public MsgType Type { get { return MsgType.ChatSend; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Text); }
        public void ReadBody(BinaryReader r) { Text = r.ReadString(); }
    }

    /// <summary>
    /// v10: fan-out chat line. <see cref="IsServer"/> marks admin/system broadcasts
    /// (From is usually "SERVER").
    /// </summary>
    public class ChatMessage : IMessage
    {
        public string From = "";
        public string Text = "";
        public bool IsServer;
        public long UnixMs;
        public MsgType Type { get { return MsgType.ChatMessage; } }

        public void WriteBody(BinaryWriter w)
        {
            w.WriteStr(From);
            w.WriteStr(Text);
            w.Write(IsServer);
            w.Write(UnixMs);
        }

        public void ReadBody(BinaryReader r)
        {
            From = r.ReadString();
            Text = r.ReadString();
            IsServer = r.ReadBoolean();
            UnixMs = r.ReadInt64();
        }
    }
}
