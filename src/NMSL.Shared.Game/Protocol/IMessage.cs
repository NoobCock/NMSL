using System.IO;

namespace NMSL.Shared.Protocol
{
    public interface IMessage
    {
        MsgType Type { get; }
        void WriteBody(BinaryWriter w);
        void ReadBody(BinaryReader r);
    }
}
