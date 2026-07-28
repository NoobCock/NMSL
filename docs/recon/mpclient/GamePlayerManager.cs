using System;
using System.Collections;
using System.Collections.Generic;
using GOILauncher.Multiplayer.Client.Events;
using GOILauncher.Multiplayer.Client.Interfaces;
using GOILauncher.Multiplayer.Shared.Game;
using GOILauncher.Multiplayer.Shared.Interfaces;
using UnityEngine;

namespace GOILauncher.Multiplayer.Client;

public class GamePlayerManager : MonoBehaviour, IGamePlayerManager
{
	private IClientEventListener _listener;

	private readonly IUnitySceneManager _unitySceneManager = UnitySceneManager.Init();

	private readonly Dictionary<int, ClientPlayer> _inGamePlayers = new Dictionary<int, ClientPlayer>();

	private GameObject PlayerPrefab;

	private float _timer;

	public static GamePlayerManager Instance { get; private set; }

	public IClientEventListener Listener
	{
		set
		{
			_listener = value;
			_listener.ServerDisconnected += OnServerDisonnected;
			_listener.PlayerConnected += OnPlayerConnected;
			_listener.PlayerDisconnected += OnPlayerDisconnected;
			_listener.PlayerEntered += OnPlayerEntered;
			_listener.PlayerLeft += OnPlayerLeft;
			_listener.PlayerMoved += OnPlayerMoved;
		}
	}

	private ClientPlayer LocalPlayer { get; set; }

	public event EventHandler<PlayerMovedEventArgs> PlayerMoved;

	public GamePlayerManager()
	{
		_unitySceneManager.GameSceneEntered += OnGameSceneEntered;
		_unitySceneManager.GameSceneLeft += OnGameSceneLeft;
		_unitySceneManager.GameRestarted += OnGameRestarted;
	}

	public static GamePlayerManager Init(IClientEventListener listener, ClientPlayer localPlayer)
	{
		if (Instance != null)
		{
			return Instance;
		}
		GameObject gameObject = new GameObject("GamePlayerManager", typeof(GamePlayerManager));
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
		Instance = gameObject.GetComponent<GamePlayerManager>();
		Instance.Listener = listener;
		Instance.LocalPlayer = localPlayer;
		return Instance;
	}

	public void Start()
	{
		if (_unitySceneManager.IsInGame)
		{
			CreatePlayerPrefab();
		}
	}

	public void Update()
	{
		if (_unitySceneManager.IsInGame)
		{
			_timer += Time.deltaTime;
			if (_timer > 1f / 60f)
			{
				_timer -= 1f / 60f;
				this.PlayerMoved?.Invoke(this, new PlayerMovedEventArgs
				{
					Player = LocalPlayer,
					Move = LocalPlayer.Player.GetMove()
				});
			}
		}
	}

	public void ResetGame()
	{
		if (_unitySceneManager.IsInGame)
		{
			foreach (ClientPlayer value in _inGamePlayers.Values)
			{
				StartCoroutine(RemoveRemotePlayer(value));
			}
		}
		_inGamePlayers.Clear();
	}

	private void OnServerDisonnected(object sender, ServerDisconnectedEventArgs e)
	{
		ResetGame();
	}

	private void OnPlayerConnected(object sender, PlayerConnectedEventArgs e)
	{
		ClientPlayer player = e.Player;
		if (player.IsInGame)
		{
			_inGamePlayers.Add(player.Id, player);
			if (_unitySceneManager.IsInGame)
			{
				StartCoroutine(CreateRemotePlayer(player));
			}
		}
	}

	private void OnPlayerDisconnected(object sender, PlayerDisconnectedEventArgs e)
	{
		ClientPlayer player = e.Player;
		if (_inGamePlayers.Remove(player.Id) && _unitySceneManager.IsInGame)
		{
			StartCoroutine(RemoveRemotePlayer(player));
		}
	}

	private void OnPlayerEntered(object sender, PlayerEnteredEventArgs e)
	{
		ClientPlayer player = e.Player;
		_inGamePlayers.Add(player.Id, player);
		if (_unitySceneManager.IsInGame)
		{
			StartCoroutine(CreateRemotePlayer(player));
		}
	}

	private void OnPlayerLeft(object sender, PlayerLeftEventArgs e)
	{
		ClientPlayer player = e.Player;
		int id = player.Id;
		if (_inGamePlayers.Remove(id) && _unitySceneManager.IsInGame)
		{
			StartCoroutine(RemoveRemotePlayer(player));
		}
	}

	private void OnPlayerMoved(object sender, PlayerMovedEventArgs e)
	{
		if (_unitySceneManager.IsInGame && _inGamePlayers.TryGetValue(e.Player.Id, out var value))
		{
			value.Player?.SetNextMove(e.Move);
		}
	}

	private void OnGameSceneEntered(object sender, EventArgs e)
	{
		CreatePlayerPrefab();
		foreach (ClientPlayer value in _inGamePlayers.Values)
		{
			StartCoroutine(CreateRemotePlayer(value));
		}
	}

	private void OnGameSceneLeft(object sender, EventArgs e)
	{
	}

	private void OnGameRestarted(object sender, EventArgs e)
	{
		CreatePlayerPrefab();
		foreach (ClientPlayer value in _inGamePlayers.Values)
		{
			StartCoroutine(CreateRemotePlayer(value));
		}
	}

	private void CreatePlayerPrefab()
	{
		GameObject gameObject = GameObject.Find("Player");
		PlayerPrefab = UnityEngine.Object.Instantiate(gameObject);
		PlayerPrefab.name = "PlayerPrefab";
		PlayerPrefab.GetComponent<PlayerControl>().enabled = false;
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponent<MipmapBias>());
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponent<Saviour>());
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponent<Screener>());
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponentInChildren<PotSounds>());
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponentInChildren<HammerCollisions>());
		UnityEngine.Object.Destroy(PlayerPrefab.GetComponentInChildren<PlayerSounds>());
		UnityEngine.Object.Destroy(PlayerPrefab.transform.Find("PotCollider/Sensor").gameObject);
		PoseControl component = PlayerPrefab.transform.Find("dude/mixamorig:Hips").GetComponent<PoseControl>();
		component.anim.Update(6f);
		component.potAnim.Update(6f);
		component.anim.Update(6f);
		component.potAnim.Update(6f);
		Camera[] componentsInChildren = PlayerPrefab.GetComponentsInChildren<Camera>();
		foreach (Camera obj in componentsInChildren)
		{
			UnityEngine.Object.Destroy(obj);
		}
		Rigidbody2D[] componentsInChildren2 = PlayerPrefab.GetComponentsInChildren<Rigidbody2D>();
		foreach (Rigidbody2D rigidbody2D in componentsInChildren2)
		{
			rigidbody2D.isKinematic = true;
		}
		Collider2D[] componentsInChildren3 = PlayerPrefab.GetComponentsInChildren<Collider2D>();
		foreach (Collider2D obj2 in componentsInChildren3)
		{
			UnityEngine.Object.Destroy(obj2);
		}
		PlayerPrefab.SetActive(value: false);
		LocalPlayer.Player = gameObject.AddComponent<LocalPlayer>();
	}

	private IEnumerator CreateRemotePlayer(ClientPlayer player)
	{
		if (player != null)
		{
			GameObject remotePlayerGameObject = UnityEngine.Object.Instantiate(PlayerPrefab);
			remotePlayerGameObject.SetActive(value: true);
			remotePlayerGameObject.name = $"[{player.Id}][{player.Platform}]{player.Name}";
			RemotePlayer remotePlayer = remotePlayerGameObject.AddComponent<RemotePlayer>();
			remotePlayer.Id = player.Id;
			remotePlayer.Name = player.Name;
			remotePlayer.Platform = player.Platform;
			remotePlayer.ApplyMove(player.InitMove);
			player.Player = remotePlayer;
			Debug.Log($"生成远程玩家：[{player.Id}][{player.Platform}]{player.Name}");
		}
		yield break;
	}

	private IEnumerator RemoveRemotePlayer(ClientPlayer player)
	{
		if (player?.Player != null)
		{
			UnityEngine.Object.Destroy(player.Player.Player.gameObject);
			player.Player = null;
		}
		yield break;
	}
}
