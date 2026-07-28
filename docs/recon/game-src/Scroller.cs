using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

public class Scroller : MonoBehaviour
{
	private RectTransform canvas;

	private RectTransform myRect;

	public bool inGame;

	private float scrollDelta;

	private float fadeAlpha;

	private AudioSource aud;

	public Texture2D fadeTex;

	public Narrator narrator;

	public AudioClip endgameClip;

	public AudioClip menuClip;

	private float startSpaceRect;

	private void Start()
	{
		if (canvas == null)
		{
			canvas = base.transform.parent.GetComponentInParent<RectTransform>();
		}
		myRect = GetComponent<RectTransform>();
		fadeAlpha = 0f;
		aud = GetComponent<AudioSource>();
		if (SceneManager.GetActiveScene().name == "Mian")
		{
			aud.clip = endgameClip;
		}
		else
		{
			aud.clip = menuClip;
		}
		scrollDelta = 0.0071f;
		GameObject gameObject = GameObject.Find("Narrator");
		if (gameObject != null)
		{
			narrator = gameObject.GetComponent<Narrator>();
			PlayerPrefs.SetFloat("LastTime", narrator.timePlayedThisGame);
		}
	}

	private void Update()
	{
		Vector3 position = base.transform.position;
		position.y += scrollDelta * 60f * Time.deltaTime * (120f / ModFixedUpdateFreqTweaker.FixedUpdateFreq) * Mathf.Sin((90f + SettingsManager.sideWayDegrees) * ((float)Math.PI / 180f));
		position.x += scrollDelta * 60f * Time.deltaTime * (120f / ModFixedUpdateFreqTweaker.FixedUpdateFreq) * Mathf.Cos((90f + SettingsManager.sideWayDegrees) * ((float)Math.PI / 180f));
		base.transform.position = position;
		startSpaceRect += scrollDelta * 60f * Time.deltaTime;
		if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Space))
		{
			StartCoroutine("FadeOut");
		}
		else if (startSpaceRect >= 68.83864f || (myRect.TransformPoint(myRect.rect.min).y > canvas.TransformPoint(canvas.rect.max).y && startSpaceRect >= 67.83864f))
		{
			StartCoroutine("FadeOut");
		}
	}

	private IEnumerator FadeOut()
	{
		for (float f = 1f; f >= -0.001f; f -= 0.01f)
		{
			fadeAlpha = 1f - f;
			aud.volume = f;
			yield return null;
		}
		QuitToTitle();
	}

	private void QuitToTitle()
	{
		aud.Stop();
		if (SceneManager.GetActiveScene().name == "Mian")
		{
			PlayerPrefs.DeleteKey("NumSaves");
			PlayerPrefs.DeleteKey("SaveGame0");
			PlayerPrefs.DeleteKey("SaveGame1");
			int num = PlayerPrefs.GetInt("NumWins");
			num++;
			PlayerPrefs.SetInt("NumWins", num);
			Debug.Log("Game Done, deleting saves");
			PlayerPrefs.Save();
			SceneManager.LoadScene("Reward Loader");
		}
		else
		{
			SceneManager.LoadScene("Loader");
		}
	}

	private void OnGUI()
	{
		if (!(fadeAlpha <= 0f))
		{
			GUI.color = new Color(1f - Mathf.Pow(fadeAlpha, 0.25f), 0f, 0f, fadeAlpha);
			GUI.depth = -1000;
			GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), fadeTex);
		}
	}
}
