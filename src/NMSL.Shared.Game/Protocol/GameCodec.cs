using System.IO;
using System.Text;

namespace NMSL.Shared.Protocol
{
    /// <summary>
    /// Codec for common + game + free-roam peer messages only.
    /// Platform login/queue/challenge types are NOT constructible here — they live
    /// in NMSL.Shared (full Codec) for Client/Server. The mod only references
    /// NMSL.Shared.Game so those types are absent from the BepInEx payload.
    /// </summary>
    public static class GameCodec
    {
        public static byte[] Encode(IMessage message)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write((byte)message.Type);
                message.WriteBody(w);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static IMessage Decode(byte[] payload)
        {
            using (var ms = new MemoryStream(payload))
            using (var r = new BinaryReader(ms, Encoding.UTF8))
            {
                var type = (MsgType)r.ReadByte();
                IMessage message = Create(type);
                message.ReadBody(r);
                return message;
            }
        }

        public static IMessage Create(MsgType type)
        {
            switch (type)
            {
                case MsgType.Ping: return new Ping();
                case MsgType.Pong: return new Pong();
                case MsgType.Error: return new ErrorMsg();
                case MsgType.ServerNotice: return new ServerNotice();
                case MsgType.ChatSend: return new ChatSend();
                case MsgType.ChatMessage: return new ChatMessage();

                case MsgType.GameHello: return new GameHello();
                case MsgType.GameHelloAck: return new GameHelloAck();
                case MsgType.GameReady: return new GameReadyMsg();
                case MsgType.MatchLoadStatus: return new MatchLoadStatus();
                case MsgType.CountdownStart: return new CountdownStart();
                case MsgType.Go: return new GoMsg();
                case MsgType.RunAttemptReset: return new RunAttemptReset();
                case MsgType.PosUpdate: return new PosUpdate();
                case MsgType.OpponentPos: return new OpponentPos();
                case MsgType.ProgressUpdate: return new ProgressUpdate();
                case MsgType.OpponentProgress: return new OpponentProgress();
                case MsgType.RunFinished: return new RunFinished();
                case MsgType.OpponentFinished: return new OpponentFinished();
                case MsgType.RunFinishedAck: return new RunFinishedAck();
                case MsgType.MatchEnd: return new MatchEnd();
                case MsgType.RunAborted: return new RunAborted();
                case MsgType.ReplayUpload: return new ReplayUpload();
                case MsgType.ReplayUploadAck: return new ReplayUploadAck();
                case MsgType.SpeedrunResultAck: return new SpeedrunResultAck();

                case MsgType.RoomRoster: return new RoomRoster();
                case MsgType.RoomPeerPos: return new RoomPeerPos();
                case MsgType.RoomPeerLeft: return new RoomPeerLeft();

                case MsgType.ChallengeResult: return new ChallengeResultMsg();

                default:
                    throw new InvalidDataException(
                        "Message type not available in game codec: " + (byte)type
                        + " (platform messages require NMSL.Shared full Codec).");
            }
        }
    }
}
