using System;
using System.Collections.Generic;
using GOILauncher.Multiplayer.Client.Events;
using GOILauncher.Multiplayer.Client.Interfaces;
using GOILauncher.Multiplayer.Shared.Events;
using GOILauncher.Multiplayer.Shared.Extensions;
using GOILauncher.Multiplayer.Shared.Game;
using GOILauncher.Multiplayer.Shared.Interfaces;
using GOILauncher.Multiplayer.Shared.Net;
using GOILauncher.Multiplayer.Shared.Packets;
using LiteNetLib;
using UnityEngine;

namespace GOILauncher.Multiplayer.Client;

public class UnityGameClient : MonoBehaviour, IGameClient, IClientEventListener, IClientEventProcessor
{
	private readonly INetClient _client = new NetClient();

	private readonly IUnitySceneManager _unitySceneManager = UnitySceneManager.Init();

	private IGamePlayerManager _gamePlayerManager;

	private readonly ClientPlayer _localPlayer = new ClientPlayer
	{
		Platform = Application.platform
	};

	private string _host;

	private int _port;

	private int _retryCount;

	public static UnityGameClient Instance { get; private set; }

	public Dictionary<int, ClientPlayer> Players { get; } = new Dictionary<int, ClientPlayer>();

	public int Ping => _client.Ping;

	public event EventHandler<ServerConnectedEventArgs> ServerConnected;

	public event EventHandler<GOILauncher.Multiplayer.Client.Events.ServerDisconnectedEventArgs> ServerDisconnected;

	public event EventHandler<PlayerConnectedEventArgs> PlayerConnected;

	public event EventHandler<PlayerDisconnectedEventArgs> PlayerDisconnected;

	public event EventHandler<PlayerEnteredEventArgs> PlayerEntered;

	public event EventHandler<PlayerLeftEventArgs> PlayerLeft;

	public event EventHandler<PlayerMovedEventArgs> PlayerMoved;

	public event EventHandler<ChatMessageReceivedEventArgs> ChatMessageReceived;

	public static UnityGameClient Init()
	{
		if (Instance != null)
		{
			return Instance;
		}
		GameObject gameObject = new GameObject("UnityGameClient", typeof(UnityGameClient));
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
		return Instance = gameObject.GetComponent<UnityGameClient>();
	}

	public void Awake()
	{
		_gamePlayerManager = GamePlayerManager.Init(this, _localPlayer);
		_gamePlayerManager.PlayerMoved += OnPlayerMoved;
		EventBasedNetListener listener = _client.Listener;
		_client.ServerDisconnected += OnServerDisconnected;
		listener.NetworkReceiveEvent += OnNetworkReceived;
		_unitySceneManager.GameSceneEntered += OnGameSceneEntered;
		_unitySceneManager.GameSceneLeft += OnGameSceneLeft;
	}

	public void Update()
	{
		_client.Poll();
	}

	public void Start(string host, int port, string playerName)
	{
		if (!_client.IsRunning)
		{
			_host = host;
			_port = port;
			_localPlayer.Name = playerName;
			_localPlayer.IsInGame = _unitySceneManager.IsInGame;
			_client.Start(host, port);
		}
	}

	public void Reset()
	{
		Players.Clear();
	}

	public void Stop()
	{
		if (_client.IsRunning)
		{
			_client.Stop();
			this.ServerDisconnected?.Invoke(this, new GOILauncher.Multiplayer.Client.Events.ServerDisconnectedEventArgs
			{
				Reason = "主动断开连接"
			});
		}
		Reset();
	}

	public void SendChatMessage(string message)
	{
		if (_client.IsRunning)
		{
			ChatMessagePacket packet = new ChatMessagePacket
			{
				PlayerId = _localPlayer.Id,
				Message = message
			};
			_client.Send(packet, DeliveryMethod.ReliableOrdered);
		}
	}

	public void OnNetworkReceived(NetPeer server, NetPacketReader reader, DeliveryMethod deliveryMethod)
	{
		switch (reader.GetPacketType())
		{
		case PacketType.ServerConnected:
		{
			ServerConnectedPacket packet5 = reader.Get<ServerConnectedPacket>();
			OnServerConnected(server, packet5);
			break;
		}
		case PacketType.PlayerConnected:
		{
			PlayerConnectedPacket packet4 = reader.Get<PlayerConnectedPacket>();
			OnPlayerConnected(server, packet4);
			break;
		}
		case PacketType.PlayerDisconnected:
		{
			PlayerDisconnectedPacket packet3 = reader.Get<PlayerDisconnectedPacket>();
			OnPlayerDisconnected(server, packet3);
			break;
		}
		case PacketType.PlayerEntered:
		{
			PlayerEnteredPacket packet2 = reader.Get<PlayerEnteredPacket>();
			OnPlayerEntered(server, packet2);
			break;
		}
		case PacketType.PlayerLeft:
		{
			PlayerLeftPacket playerLeftPacket = reader.Get<PlayerLeftPacket>();
			OnPlayerLeft(server, playerLeftPacket);
			break;
		}
		case PacketType.PlayerMove:
		{
			PlayerMovePacket playerMovePacket = reader.Get<PlayerMovePacket>();
			OnPlayerMoved(server, playerMovePacket);
			break;
		}
		case PacketType.ChatMessage:
		{
			ChatMessagePacket packet = reader.Get<ChatMessagePacket>();
			OnChatMessageReceived(server, packet);
			break;
		}
		default:
			Console.WriteLine("Unknown packet type");
			break;
		}
		reader.Recycle();
	}

	public void OnServerConnected(NetPeer peer, ServerConnectedPacket packet)
	{
		int playerId = packet.PlayerId;
		_localPlayer.Id = playerId;
		Players.Add(playerId, _localPlayer);
		PlayerConnectedPacket packet2 = new PlayerConnectedPacket
		{
			PlayerId = playerId,
			PlayerName = _localPlayer.Name,
			Platform = _localPlayer.Platform,
			IsInGame = _unitySceneManager.IsInGame,
			InitMove = (_unitySceneManager.IsInGame ? _localPlayer.Player.GetMove() : new Move())
		};
		_client.Send(packet2, DeliveryMethod.ReliableOrdered);
		this.ServerConnected?.Invoke(this, new ServerConnectedEventArgs
		{
			PlayerId = playerId
		});
		Debug.Log($"成功连接到服务器:{peer.EndPoint.Address}:{peer.EndPoint.Port}");
	}

	private void OnServerDisconnected(object sender, GOILauncher.Multiplayer.Shared.Events.ServerDisconnectedEventArgs e)
	{
		Stop();
		if (_retryCount < 1)
		{
			_retryCount++;
			_client.Start(_host, _port);
			Debug.LogError($"与服务器断开连接：{e.Reason}，第{_retryCount}次重连...");
		}
		else
		{
			Debug.LogError("与服务器断开连接：" + e.Reason);
		}
		this.ServerDisconnected?.Invoke(this, new GOILauncher.Multiplayer.Client.Events.ServerDisconnectedEventArgs
		{
			Reason = e.Reason
		});
	}

	private void OnPlayerConnected(NetPeer _, PlayerConnectedPacket packet)
	{
		int playerId = packet.PlayerId;
		ClientPlayer clientPlayer = new ClientPlayer
		{
			Id = playerId,
			Name = packet.PlayerName,
			Platform = packet.Platform,
			IsInGame = packet.IsInGame,
			InitMove = packet.InitMove
		};
		Players.Add(playerId, clientPlayer);
		this.PlayerConnected?.Invoke(this, new PlayerConnectedEventArgs
		{
			Player = clientPlayer
		});
		Debug.Log($"[{playerId}][{packet.Platform}]{packet.PlayerName}加入房间。");
	}

	private void OnPlayerDisconnected(NetPeer _, PlayerDisconnectedPacket packet)
	{
		int playerId = packet.PlayerId;
		if (Players.TryGetValue(playerId, out var value))
		{
			Players.Remove(playerId);
			this.PlayerDisconnected?.Invoke(this, new PlayerDisconnectedEventArgs
			{
				Player = value
			});
		}
	}

	private void OnPlayerEntered(NetPeer _, PlayerEnteredPacket packet)
	{
		int playerId = packet.PlayerId;
		ClientPlayer clientPlayer = Players[playerId];
		clientPlayer.IsInGame = true;
		clientPlayer.InitMove = packet.InitMove;
		this.PlayerEntered?.Invoke(this, new PlayerEnteredEventArgs
		{
			Player = clientPlayer
		});
		Debug.Log("[" + clientPlayer.Name + "]进入游戏。");
	}

	private void OnPlayerLeft(NetPeer _, PlayerLeftPacket playerLeftPacket)
	{
		int playerId = playerLeftPacket.PlayerId;
		ClientPlayer clientPlayer = Players[playerId];
		clientPlayer.IsInGame = false;
		this.PlayerLeft?.Invoke(this, new PlayerLeftEventArgs
		{
			Player = clientPlayer
		});
		Debug.Log("[" + clientPlayer.Name + "]离开游戏。");
	}

	private void OnPlayerMoved(NetPeer _, PlayerMovePacket playerMovePacket)
	{
		int playerId = playerMovePacket.PlayerId;
		ClientPlayer player = Players[playerId];
		this.PlayerMoved?.Invoke(this, new PlayerMovedEventArgs
		{
			Player = player,
			Move = playerMovePacket.Move
		});
	}

	public void OnChatMessageReceived(NetPeer peer, ChatMessagePacket packet)
	{
		int playerId = packet.PlayerId;
		ClientPlayer clientPlayer = Players[playerId];
		string message = packet.Message;
		this.ChatMessageReceived?.Invoke(this, new ChatMessageReceivedEventArgs
		{
			Player = clientPlayer,
			Message = message
		});
		Debug.Log($"[{playerId}][{clientPlayer.Name}]: {message}");
	}

	private void OnPlayerMoved(object sender, PlayerMovedEventArgs e)
	{
		PlayerMovePacket packet = new PlayerMovePacket
		{
			PlayerId = _localPlayer.Id,
			Move = e.Move
		};
		_client.Send(packet, DeliveryMethod.Unreliable);
	}

	private void OnGameSceneEntered(object sender, EventArgs e)
	{
		PlayerEnteredPacket packet = new PlayerEnteredPacket
		{
			PlayerId = _localPlayer.Id,
			InitMove = _localPlayer.Player.GetMove()
		};
		_client.Send(packet, DeliveryMethod.ReliableOrdered);
	}

	private void OnGameSceneLeft(object sender, EventArgs e)
	{
		PlayerLeftPacket packet = new PlayerLeftPacket
		{
			PlayerId = _localPlayer.Id
		};
		_client.Send(packet, DeliveryMethod.ReliableOrdered);
	}
}
