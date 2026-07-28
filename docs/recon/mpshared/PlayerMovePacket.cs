using GOILauncher.Multiplayer.Shared.Game;
using LiteNetLib.Utils;

namespace GOILauncher.Multiplayer.Shared.Packets;

public class PlayerMovePacket : IPacket, INetSerializable
{
	public PacketType PacketType => PacketType.PlayerMove;

	public int PlayerId { get; set; }

	public Move Move { get; set; }

	public void Serialize(NetDataWriter writer)
	{
		writer.Put(PlayerId);
		writer.Put(Move);
	}

	public void Deserialize(NetDataReader reader)
	{
		PlayerId = reader.GetInt();
		Move = reader.Get<Move>();
	}
}
