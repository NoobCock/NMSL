using System;
using System.Collections;
using System.Collections.Generic;
using GOILevelImporter;
using GOILevelImporter.Menu;
using Rewired;
using UnityEngine;
using UnityEngine.SceneManagement;

public class PlayerControl : MonoBehaviour
{
	public HingeJoint2D hj;

	public SliderJoint2D sj;

	public Transform tip;

	private Vector2 mw;

	private JointMotor2D motor;

	private JointMotor2D slider;

	public float deadzone;

	public Transform fakeCursor;

	public Transform potMesh;

	private Rigidbody2D fakeCursorRB;

	private Vector2 mouseInput;

	private float mouseVelocityAverage;

	private float oldAngle;

	private float mouseSensitivity = 1f;

	private float posEpsilon = 0.01f;

	private float angleEpsilon = 1f;

	private float pauseInputTimer;

	private bool mouseSnap;

	public bool trackpad;

	public AnimationCurve trackpadCurve;

	public AnimationCurve mouseCurve;

	public AnimationCurve stickCurve;

	private bool input_enabled;

	public bool loadedFromSave;

	public bool loadFinished;

	private Vector3 oldHammerPos;

	private float[] stuckBuffer;

	private PolygonCollider2D hammerCollider;

	private HammerCollisions hammerCollisions;

	private List<Collider2D> ghostedCols;

	private float stuckTimer;

	private Player player;

	private PoseControl pose;

	private ReflectionProbe probe;

	private Vector2 oldMouse;

	private float mobileScreenDPIAdjust;

	private bool skipfirstMoveInput;

	private int inputsToSkip;

	private bool menuPause;

	private int numWins;

	private bool toggleE;

	public float cursorRange { get; set; }

	private void Awake()
	{
		loadedFromSave = false;
		loadFinished = false;
	}

	private void Start()
	{
		inputsToSkip = 0;
		numWins = PlayerPrefs.GetInt("NumWins", 0);
		oldHammerPos = tip.position;
		stuckBuffer = new float[4];
		ghostedCols = new List<Collider2D>();
		stuckTimer = 0f;
		hammerCollider = tip.GetComponent<PolygonCollider2D>();
		hammerCollisions = tip.GetComponent<HammerCollisions>();
		mouseInput = Vector2.zero;
		motor = hj.motor;
		slider = sj.motor;
		motor.motorSpeed = 0f;
		slider.motorSpeed = 0f;
		try
		{
			cursorRange = (float)SettingsManager.cursorRange;
		}
		catch
		{
			cursorRange = 3.5f;
		}
		hj.motor = motor;
		sj.motor = slider;
		oldAngle = 0f;
		fakeCursorRB = fakeCursor.GetComponent<Rigidbody2D>();
		mouseVelocityAverage = 0f;
		Cursor.lockState = CursorLockMode.Locked;
		Cursor.visible = false;
		pauseInputTimer = 2f;
		Debug.Log("enabling input");
		mouseSnap = false;
		if (PlayerPrefs.HasKey("Trackpad"))
		{
			trackpad = PlayerPrefs.GetInt("Trackpad") == 1;
		}
		else
		{
			trackpad = true;
		}
		player = ReInput.players.GetPlayer(0);
	}

	private void OnApplicationFocus(bool focus)
	{
		if (focus)
		{
			StartCoroutine(LockCursor());
		}
	}

	private IEnumerator LockCursor()
	{
		yield return new WaitForSeconds(0.1f);
		Cursor.lockState = CursorLockMode.Locked;
	}

	private void GhostHammer(PolygonCollider2D otherCol)
	{
		ghostedCols.Add(otherCol);
		Physics2D.IgnoreCollision(hammerCollider, otherCol);
	}

	public void SetSensitivity(float newSensitivity)
	{
		mouseSensitivity = newSensitivity;
	}

	public void PauseInput(float timeToPause)
	{
		pauseInputTimer = timeToPause * 2f;
		if (timeToPause < 0f)
		{
			Debug.Log("disabling input");
		}
		else if (timeToPause == 0f)
		{
			Debug.Log("enabling input");
		}
	}

	public void StopAnimator()
	{
		try
		{
			if (pose == null)
			{
				pose = GetComponentInChildren<PoseControl>();
			}
			pose.StopAnimator();
		}
		catch
		{
		}
	}

	public void StartAnimator()
	{
		try
		{
			if (pose == null)
			{
				pose = GetComponentInChildren<PoseControl>();
			}
			pose.StartAnimator();
		}
		catch
		{
		}
	}

	public void PlayOpeningAnimation()
	{
		try
		{
			GetComponentInChildren<PoseControl>().PlayOpeningAnimation();
		}
		catch
		{
		}
		finally
		{
			if (SettingsManager.fastStart)
			{
				PauseInput(SettingsManager.fastStartTime);
			}
			else
			{
				PauseInput(6f);
			}
		}
	}

	public void HammerReturn()
	{
		if (!(tip.position.y - 0.4f < base.transform.position.y))
		{
			mouseSnap = true;
			fakeCursorRB.MovePosition(tip.position);
		}
	}

	public void Pause()
	{
		menuPause = true;
	}

	public void UnPause()
	{
		inputsToSkip = 10;
		menuPause = false;
	}

	private void Update()
	{
		if (LevelLoader.Async)
		{
			return;
		}
		if (numWins > 0 && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKey(KeyCode.R))
		{
			if (!Base.isDefault)
			{
				Time.timeScale = 0f;
				Physics2D.simulationMode = SimulationMode2D.Script;
				LevelLoader.Async = true;
				LevelTransitionScreen.Instance.FadeOut();
				PlayerPrefs.DeleteKey("targetScene");
			}
			PlayerPrefs.DeleteKey("NumSaves");
			PlayerPrefs.DeleteKey("SaveGame0");
			PlayerPrefs.DeleteKey("SaveGame1");
			PlayerPrefs.Save();
			if (!Base.isDefault)
			{
				LevelLoader.Instance.LoadLevelAsync(SceneManager.LoadSceneAsync("Mian"));
			}
			else
			{
				SceneManager.LoadScene("Mian");
			}
		}
		fakeCursor.position = new Vector3(fakeCursor.position.x, fakeCursor.position.y, tip.position.z - 1f);
		if (ModCustomEmotes.IsEmotePlayable && Input.GetKeyDown(KeyCode.E) && !ModCustomEmotes.IsEmotePlaying)
		{
			toggleE = true;
			ModCustomEmotes.HasAudClip = ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].HasAudClip;
			ModCustomEmotes.EmoteAudClip = ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].EmoteAudClip;
			ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].Play();
		}
		try
		{
			if (!ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].IsEmoteAnimationPlaying() || (Emote.isLooping && !toggleE && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) && Input.GetKeyDown(KeyCode.E)))
			{
				ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].ReturnToOriginalDio();
			}
			toggleE = false;
			if (ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].IsEmoteAnimationPlaying())
			{
				ModCustomEmotes.emotes[ModCustomEmotes.EmoteOption - 1].addZOffset(potMesh.localPosition);
			}
		}
		catch (Exception)
		{
		}
		if (ModOrangeGolf.isEnabled || ModCupGolf.isEnabled)
		{
			loadFinished = false;
			return;
		}
		if (!ModOrangeGolf.isEnabled || !ModCupGolf.isEnabled)
		{
			loadFinished = true;
		}
		float num = 0f;
		float num2 = 0f;
		if (!loadFinished)
		{
			return;
		}
		if (mouseSnap)
		{
			mouseSnap = false;
		}
		else
		{
			if (trackpad)
			{
				oldMouse = mouseInput;
				mouseInput = new Vector2(player.GetAxis("mouseX") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) - player.GetAxis("mouseY") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), player.GetAxis("mouseX") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + player.GetAxis("mouseY") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) * mouseSensitivity;
				mouseInput *= trackpadCurve.Evaluate(mouseInput.magnitude);
				mouseInput = Vector2.Lerp(oldMouse, mouseInput, 0.5f);
			}
			else
			{
				oldMouse = mouseInput;
				mouseInput = new Vector2(player.GetAxis("mouseX") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) - player.GetAxis("mouseY") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), player.GetAxis("mouseX") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + player.GetAxis("mouseY") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) * mouseSensitivity;
				mouseInput *= mouseCurve.Evaluate(mouseInput.magnitude);
				mouseInput = Vector2.Lerp(oldMouse, mouseInput, 0.5f);
			}
			Vector2 vector = new Vector2(player.GetAxis("StickLX"), player.GetAxis("StickLY"));
			Vector2 vector2 = new Vector2(player.GetAxis("StickRX"), player.GetAxis("StickRY"));
			Vector2 vector3 = Vector2.zero;
			if (vector.sqrMagnitude > 0.01f || vector2.sqrMagnitude > 0.01f)
			{
				vector3 = (vector + vector2) * stickCurve.Evaluate(vector.magnitude + vector2.magnitude);
			}
			if (vector3.sqrMagnitude > mouseInput.sqrMagnitude)
			{
				mouseInput.x = vector3.x;
				mouseInput.y = vector3.y;
			}
			else if (pauseInputTimer < 0f)
			{
				mouseInput *= 0f;
				fakeCursorRB.MovePosition(tip.position);
				mouseVelocityAverage = 0f;
				mw = tip.position;
			}
			else if (inputsToSkip > 0 && mouseInput.sqrMagnitude > 0f)
			{
				mouseInput *= 0f;
				oldMouse = Vector2.zero;
				fakeCursorRB.MovePosition(tip.position);
				mouseVelocityAverage = 0f;
				mw = tip.position;
				inputsToSkip--;
			}
			else
			{
				mw = fakeCursorRB.position;
			}
			mouseVelocityAverage = Mathf.Lerp(mouseVelocityAverage, Mathf.Max(0.1f * mouseInput.magnitude, 0.001f), 0.05f) + 0.005f;
			Vector2 vector4 = fakeCursorRB.position + mouseInput * mouseVelocityAverage;
			if (((Vector2)base.transform.position - vector4).magnitude > cursorRange)
			{
				vector4 = (Vector2)base.transform.position + (vector4 - (Vector2)base.transform.position).normalized * cursorRange;
			}
			Vector2 vector5 = (Vector2)tip.position - mw;
			Vector2 normalized = ((Vector2)tip.position - (Vector2)hj.transform.position).normalized;
			new Vector2(0f - normalized.y, normalized.x);
			num2 = Vector2.Dot(normalized, vector5.normalized);
			num = vector5.magnitude * num2;
			oldHammerPos = tip.position;
			vector4 += 0.05f * vector5 * 10f * Mathf.Clamp(0.2f - Mathf.Min(mouseVelocityAverage, 0.2f), 0f, 0.2f);
			fakeCursorRB.MovePosition(vector4);
			fakeCursorRB.velocity = vector4 - fakeCursorRB.position;
		}
		Vector2 vector6 = (Vector2)hj.transform.position - mw;
		float num3 = 0f - Mathf.DeltaAngle(57.29578f * Mathf.Atan2((0f - vector6.x) * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + vector6.y * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), vector6.x * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + vector6.y * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) - 180f - hj.referenceAngle, hj.jointAngle);
		num3 = Mathf.Sign(num3) * Mathf.Max(Mathf.Abs(num3 / 2f), Mathf.Abs(num3 * num3));
		num3 *= Mathf.Clamp01(Mathf.Abs(num3) / angleEpsilon);
		motor.motorSpeed = Mathf.Clamp((num3 * 3f + (num3 - oldAngle) * 0f) * Mathf.Pow(Mathf.Clamp01(vector6.magnitude / deadzone), 2f), -800f, 800f);
		hj.motor = motor;
		float num4 = 16f - Mathf.Max(sj.reactionTorque * 0.001f, 5f);
		float num5 = Mathf.Pow(num2, 4f);
		slider.motorSpeed = Mathf.Clamp((0f - num) * Mathf.Abs(num) * num4 * num5, -50f, 50f);
		sj.motor = slider;
		oldAngle = num3;
	}

	private void FixedUpdate()
	{
		float num = 0f;
		float num2 = 0f;
		if (!loadFinished)
		{
			return;
		}
		if (mouseSnap)
		{
			mouseSnap = false;
		}
		else
		{
			if (trackpad)
			{
				oldMouse = mouseInput;
				mouseInput = new Vector2(player.GetAxis("mouseX") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) - player.GetAxis("mouseY") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), player.GetAxis("mouseX") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + player.GetAxis("mouseY") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) * mouseSensitivity;
				mouseInput *= trackpadCurve.Evaluate(mouseInput.magnitude);
				mouseInput = Vector2.Lerp(oldMouse, mouseInput, 0.5f);
			}
			else
			{
				oldMouse = mouseInput;
				mouseInput = new Vector2(player.GetAxis("mouseX") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) - player.GetAxis("mouseY") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), player.GetAxis("mouseX") * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + player.GetAxis("mouseY") * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) * mouseSensitivity;
				mouseInput *= mouseCurve.Evaluate(mouseInput.magnitude);
				mouseInput = Vector2.Lerp(oldMouse, mouseInput, 0.5f);
			}
			Vector2 vector = new Vector2(player.GetAxis("StickLX"), player.GetAxis("StickLY"));
			Vector2 vector2 = new Vector2(player.GetAxis("StickRX"), player.GetAxis("StickRY"));
			Vector2 vector3 = Vector2.zero;
			if (vector.sqrMagnitude > 0.01f || vector2.sqrMagnitude > 0.01f)
			{
				vector3 = (vector + vector2) * stickCurve.Evaluate(vector.magnitude + vector2.magnitude);
			}
			if (vector3.sqrMagnitude > mouseInput.sqrMagnitude)
			{
				mouseInput.x = vector3.x;
				mouseInput.y = vector3.y;
			}
			if (pauseInputTimer > 0f)
			{
				pauseInputTimer -= Time.fixedDeltaTime * 2f;
				if (pauseInputTimer < 0f)
				{
					pauseInputTimer = 0f;
				}
				float num3 = Mathf.Clamp01(2f * (1f - pauseInputTimer) - 1f);
				oldMouse *= num3;
				mouseInput *= num3;
				fakeCursor.GetComponent<SpriteRenderer>().color = new Color(1f, 0.9f, 0.8f, num3 * 0.2f);
				fakeCursorRB.MovePosition(tip.position);
				mouseVelocityAverage = 0f;
				mw = tip.position;
			}
			else if (pauseInputTimer < 0f)
			{
				mouseInput *= 0f;
				fakeCursorRB.MovePosition(tip.position);
				mouseVelocityAverage = 0f;
				mw = tip.position;
			}
			else if (inputsToSkip > 0 && mouseInput.sqrMagnitude > 0f)
			{
				mouseInput *= 0f;
				oldMouse = Vector2.zero;
				fakeCursorRB.MovePosition(tip.position);
				mouseVelocityAverage = 0f;
				mw = tip.position;
				inputsToSkip--;
			}
			else
			{
				mw = fakeCursorRB.position;
			}
			mouseVelocityAverage = Mathf.Lerp(mouseVelocityAverage, Mathf.Max(0.1f * mouseInput.magnitude, 0.001f), 0.05f) + 0.005f;
			Vector2 vector4 = fakeCursorRB.position + mouseInput * mouseVelocityAverage;
			if (((Vector2)base.transform.position - vector4).magnitude > cursorRange)
			{
				vector4 = (Vector2)base.transform.position + (vector4 - (Vector2)base.transform.position).normalized * cursorRange;
			}
			Vector2 vector5 = (Vector2)tip.position - mw;
			Vector2 lhs = (tip.position - hj.transform.position).normalized;
			new Vector2(0f - lhs.y, lhs.x);
			num2 = Vector2.Dot(lhs, vector5.normalized);
			num = vector5.magnitude * num2;
			oldHammerPos = tip.position;
			vector4 += 0.05f * vector5 * 10f * Mathf.Clamp(0.2f - Mathf.Min(mouseVelocityAverage, 0.2f), 0f, 0.2f);
			fakeCursorRB.MovePosition(vector4);
			fakeCursorRB.velocity = vector4 - fakeCursorRB.position;
		}
		Vector2 vector6 = (Vector2)hj.transform.position - mw;
		float num4 = 0f - Mathf.DeltaAngle(57.29578f * Mathf.Atan2((0f - vector6.x) * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + vector6.y * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)), vector6.x * Mathf.Cos(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f)) + vector6.y * Mathf.Sin(SettingsManager.sideWayDegrees * ((float)Math.PI / 180f))) - 180f - hj.referenceAngle, hj.jointAngle);
		num4 = Mathf.Sign(num4) * Mathf.Max(Mathf.Abs(num4 / 2f), Mathf.Abs(num4 * num4));
		num4 *= Mathf.Clamp01(Mathf.Abs(num4) / angleEpsilon);
		motor.motorSpeed = Mathf.Clamp((num4 * 3f + (num4 - oldAngle) * 0f) * Mathf.Pow(Mathf.Clamp01(vector6.magnitude / deadzone), 2f), -800f, 800f);
		hj.motor = motor;
		float num5 = 16f - Mathf.Max(sj.reactionTorque * 0.001f, 5f);
		float num6 = Mathf.Pow(num2, 4f);
		slider.motorSpeed = Mathf.Clamp((0f - num) * Mathf.Abs(num) * num5 * num6, -50f, 50f);
		sj.motor = slider;
		oldAngle = num4;
	}
}
