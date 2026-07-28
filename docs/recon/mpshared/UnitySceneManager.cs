using System;
using System.Collections;
using GOILauncher.Multiplayer.Shared.Interfaces;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GOILauncher.Multiplayer.Shared.Game;

public class UnitySceneManager : MonoBehaviour, IUnitySceneManager
{
	public bool IsInGame { get; private set; }

	public static UnitySceneManager Instance { get; private set; }

	public event EventHandler GameSceneEntered;

	public event EventHandler GameSceneLeft;

	public event EventHandler GameRestarted;

	public static UnitySceneManager Init()
	{
		if (Instance != null)
		{
			return Instance;
		}
		GameObject gameObject = new GameObject("UnitySceneManager", typeof(UnitySceneManager));
		UnityEngine.Object.DontDestroyOnLoad(gameObject);
		return Instance = gameObject.GetComponent<UnitySceneManager>();
	}

	public void Awake()
	{
		Scene activeScene = SceneManager.GetActiveScene();
		SceneManager.sceneLoaded += OnSceneLoaded;
		IsInGame = activeScene.name == "Mian";
	}

	private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
	{
		bool isInGame = IsInGame;
		IsInGame = scene.name == "Mian";
		if (IsInGame)
		{
			StartCoroutine((!isInGame) ? OnGameSceneEntered() : OnGameRestarted());
		}
		else if (isInGame)
		{
			StartCoroutine(OnGameSceneLeft());
		}
	}

	private IEnumerator OnGameSceneEntered()
	{
		yield return null;
		yield return null;
		this.GameSceneEntered?.Invoke(this, EventArgs.Empty);
	}

	private IEnumerator OnGameSceneLeft()
	{
		yield return null;
		this.GameSceneLeft?.Invoke(this, EventArgs.Empty);
	}

	private IEnumerator OnGameRestarted()
	{
		yield return null;
		this.GameRestarted?.Invoke(this, EventArgs.Empty);
	}
}
