using System.IO;
using System.Text;

namespace NMSL.Shared.Protocol
{
    /// <summary>
    /// Full platform + game codec for Client/Server. Static ctor rewires
    /// <see cref="Framing"/> away from the game-only factory.
    /// </summary>
    public static class Codec
    {
        static Codec()
        {
            Framing.UseCodec(Encode, Decode);
        }

        /// <summary>Touch the type so the static ctor runs before the first frame.</summary>
        public static void EnsureReady()
        {
            // no-op: static ctor already ran
        }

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
            // Prefer game factory for shared types (single implementation).
            try
            {
                return GameCodec.Create(type);
            }
            catch (InvalidDataException)
            {
                // fall through to platform-only types
            }

            switch (type)
            {
                case MsgType.RegisterRequest: return new RegisterRequest();
                case MsgType.LoginRequest: return new LoginRequest();
                case MsgType.LoginResult: return new LoginResult();
                case MsgType.LogoutRequest: return new LogoutRequest();
                case MsgType.ProfileUpdate: return new ProfileUpdate();
                case MsgType.SetAvatarRequest: return new SetAvatarRequest();
                case MsgType.SetAvatarResponse: return new SetAvatarResponse();
                case MsgType.UploadAvatarRequest: return new UploadAvatarRequest();
                case MsgType.UploadAvatarResponse: return new UploadAvatarResponse();
                case MsgType.GetAvatarRequest: return new GetAvatarRequest();
                case MsgType.GetAvatarResponse: return new GetAvatarResponse();

                case MsgType.QueueJoinRequest: return new QueueJoinRequest();
                case MsgType.QueueLeaveRequest: return new QueueLeaveRequest();
                case MsgType.QueueStatus: return new QueueStatus();
                case MsgType.MatchFound: return new MatchFound();
                case MsgType.MatchAccept: return new MatchAccept();
                case MsgType.MatchDecline: return new MatchDecline();
                case MsgType.MatchLaunch: return new MatchLaunch();
                case MsgType.MatchCancelled: return new MatchCancelled();
                case MsgType.MatchResult: return new MatchResultMsg();

                case MsgType.LeaderboardRequest: return new LeaderboardRequest();
                case MsgType.LeaderboardResponse: return new LeaderboardResponse();
                case MsgType.MatchHistoryRequest: return new MatchHistoryRequest();
                case MsgType.MatchHistoryResponse: return new MatchHistoryResponse();
                case MsgType.ReplayListRequest: return new ReplayListRequest();
                case MsgType.ReplayListResponse: return new ReplayListResponse();
                case MsgType.ReplayDownloadRequest: return new ReplayDownloadRequest();
                case MsgType.ReplayDownloadResponse: return new ReplayDownloadResponse();
                case MsgType.SpeedrunStartRequest: return new SpeedrunStartRequest();
                case MsgType.SpeedrunStartResponse: return new SpeedrunStartResponse();
                case MsgType.OnlineListRequest: return new OnlineListRequest();
                case MsgType.OnlineListResponse: return new OnlineListResponse();
                case MsgType.BotDuelRequest: return new BotDuelRequest();
                case MsgType.BotDuelResponse: return new BotDuelResponse();

                case MsgType.RoomListRequest: return new RoomListRequest();
                case MsgType.RoomListResponse: return new RoomListResponse();
                case MsgType.RoomJoinRequest: return new RoomJoinRequest();
                case MsgType.RoomJoinResponse: return new RoomJoinResponse();
                case MsgType.RoomLeaveRequest: return new RoomLeaveRequest();

                case MsgType.ChallengeCreateRequest: return new ChallengeCreateRequest();
                case MsgType.ChallengeCreateResponse: return new ChallengeCreateResponse();
                case MsgType.ChallengeListRequest: return new ChallengeListRequest();
                case MsgType.ChallengeListResponse: return new ChallengeListResponse();
                case MsgType.ChallengeRespondRequest: return new ChallengeRespondRequest();
                case MsgType.ChallengeRespondResponse: return new ChallengeRespondResponse();
                case MsgType.ChallengeNotify: return new ChallengeNotify();
                case MsgType.ChallengeResult: return new ChallengeResultMsg();

                case MsgType.UpdateCheckRequest: return new UpdateCheckRequest();
                case MsgType.UpdateCheckResponse: return new UpdateCheckResponse();
                case MsgType.UpdateDownloadRequest: return new UpdateDownloadRequest();
                case MsgType.UpdateDownloadBegin: return new UpdateDownloadBegin();
                case MsgType.UpdateChunk: return new UpdateChunk();
                case MsgType.UpdateChunkRequest: return new UpdateChunkRequest();
                case MsgType.UpdateDownloadEnd: return new UpdateDownloadEnd();

                default:
                    throw new InvalidDataException("Unknown message type: " + (byte)type);
            }
        }
    }
}
