using System.Collections.Generic;
using System.IO;

namespace NMSL.Shared.Protocol
{
    public class UpdateOffer
    {
        public UpdateComponent Component;
        public bool Available;
        public string Version = "";
        public long Size;
        public string Sha256 = "";

        public void Write(BinaryWriter w)
        {
            w.Write((byte)Component);
            w.Write(Available);
            w.WriteStr(Version);
            w.Write(Size);
            w.WriteStr(Sha256);
        }

        public static UpdateOffer Read(BinaryReader r)
        {
            return new UpdateOffer
            {
                Component = (UpdateComponent)r.ReadByte(),
                Available = r.ReadBoolean(),
                Version = r.ReadString(),
                Size = r.ReadInt64(),
                Sha256 = r.ReadString(),
            };
        }
    }

    public class UpdateCheckRequest : IMessage
    {
        public string ClientVersion = "";
        public string ModVersion = "";
        public MsgType Type { get { return MsgType.UpdateCheckRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(ClientVersion); w.WriteStr(ModVersion); }
        public void ReadBody(BinaryReader r) { ClientVersion = r.ReadString(); ModVersion = r.ReadString(); }
    }

    public class UpdateCheckResponse : IMessage
    {
        public List<UpdateOffer> Offers = new List<UpdateOffer>();
        public MsgType Type { get { return MsgType.UpdateCheckResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Offers.Count);
            foreach (var o in Offers) o.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            int n = r.ReadCount();
            Offers = new List<UpdateOffer>(n);
            for (int i = 0; i < n; i++) Offers.Add(UpdateOffer.Read(r));
        }
    }

    public class UpdateDownloadRequest : IMessage
    {
        public UpdateComponent Component;
        public string Version = "";
        public MsgType Type { get { return MsgType.UpdateDownloadRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Component); w.WriteStr(Version); }
        public void ReadBody(BinaryReader r) { Component = (UpdateComponent)r.ReadByte(); Version = r.ReadString(); }
    }

    public class UpdateDownloadBegin : IMessage
    {
        public bool Ok;
        public string Error = "";
        public UpdateComponent Component;
        public string Version = "";
        public long Size;
        public string Sha256 = "";
        public int ChunkSize = 256 * 1024;
        public MsgType Type { get { return MsgType.UpdateDownloadBegin; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write((byte)Component);
            w.WriteStr(Version);
            w.Write(Size);
            w.WriteStr(Sha256);
            w.Write(ChunkSize);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            Component = (UpdateComponent)r.ReadByte();
            Version = r.ReadString();
            Size = r.ReadInt64();
            Sha256 = r.ReadString();
            ChunkSize = r.ReadInt32();
        }
    }

    public class UpdateChunkRequest : IMessage
    {
        public UpdateComponent Component;
        public string Version = "";
        public long Offset;
        public MsgType Type { get { return MsgType.UpdateChunkRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Component); w.WriteStr(Version); w.Write(Offset); }
        public void ReadBody(BinaryReader r) { Component = (UpdateComponent)r.ReadByte(); Version = r.ReadString(); Offset = r.ReadInt64(); }
    }

    public class UpdateChunk : IMessage
    {
        public UpdateComponent Component;
        public string Version = "";
        public long Offset;
        public byte[] Data = new byte[0];
        public MsgType Type { get { return MsgType.UpdateChunk; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write((byte)Component);
            w.WriteStr(Version);
            w.Write(Offset);
            w.WriteBytes(Data);
        }

        public void ReadBody(BinaryReader r)
        {
            Component = (UpdateComponent)r.ReadByte();
            Version = r.ReadString();
            Offset = r.ReadInt64();
            Data = r.ReadByteArray();
        }
    }

    public class UpdateDownloadEnd : IMessage
    {
        public bool Ok;
        public string Error = "";
        public UpdateComponent Component;
        public string Version = "";
        public MsgType Type { get { return MsgType.UpdateDownloadEnd; } }
        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write((byte)Component);
            w.WriteStr(Version);
        }
        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            Component = (UpdateComponent)r.ReadByte();
            Version = r.ReadString();
        }
    }
}
