using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GOITas;

public class Manager : MonoBehaviour
{
	private float[] PlaybackValues = new float[2];

	public InputRecord ManagerCurrentInput;

	public List<InputRecord> InputRecords;

	public int InputIndex;

	public int FrameToNext;

	public static Manager Instance;

	public Rigidbody2D[] rbs;

	public FileStream PlaybackStream { get; set; }

	public FileStream PlaybackResultStream { get; set; }

	public int CurrentFrame { get; set; }

	public InputRecord TASCurrentInput { get; set; }

	public InputRecord m_CurrentInput { get; set; }

	public int RuntoLineNo { get; set; }

	public int WalktoLineNo { get; set; }

	public int TotalFrameCountOfInputFile { get; set; }

	public bool m_bPlayingBack { get; set; }

	public bool m_bPlaybackReady { get; set; }

	public bool m_bPaused { get; set; }

	public bool DidFrameStep { get; set; }

	public int currentFrameRate { get; set; }

	public float oldFixedDelta { get; set; }

	public float oldMaximumDelta { get; set; }

	private bool m_bShowOSD { get; set; }

	public Rect m_OSDPosition { get; set; }

	public bool Recording { get; set; }

	public Saviour sc { get; set; }

	public StringBuilder sb { get; set; }

	public GameObject player { get; set; }

	public List<string> LinesToFlush { get; set; }

	public List<string> PropCupFlush { get; set; }

	public List<string> PropOrangeFlush { get; set; }

	public List<string> PropHatFlush { get; set; }

	public List<SaveState> playbackStates { get; set; }

	public List<PropSaveState> cupStates { get; set; }

	public List<PropSaveState> orangeStates { get; set; }

	public List<PropSaveState> hatStates { get; set; }

	public SaveState lastState { get; set; }

	public int stateIndex { get; set; }

	public bool StatePlaybackActive { get; set; }

	public bool statePlaybackMode { get; set; }

	public static GameObject managerObjectInstance { get; set; }

	public bool gotoToggled { get; set; }

	public bool savestateBreakpoint { get; set; }

	public uint lineNoState { get; set; }

	public Rigidbody2D playerRB { get; set; }

	private Rect tutorialRect { get; set; }

	private Vector3 lastPosition { get; set; }

	private Vector3 stateVelocity { get; set; }

	public int lastGotoLineNo { get; set; }

	public int lastSaveStateLineNo { get; set; }

	private bool recordCup { get; set; }

	private bool recordOrange { get; set; }

	private bool recordHat { get; set; }

	private bool propPlayback { get; set; }

	public static void DebugLog(string contents)
	{
		File.AppendAllText("TASDebugLog.txt", contents);
	}

	public void Awake()
	{
		Instance = this;
		DebugLog("New manager created.\n");
	}

	public void Start()
	{
		//IL_003f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0128: Unknown result type (might be due to invalid IL or missing references)
		propPlayback = false;
		lastSaveStateLineNo = -1;
		lastGotoLineNo = -1;
		recordCup = true;
		recordOrange = true;
		recordHat = true;
		tutorialRect = new Rect(-12f, 7f, 4f, 15f);
		gotoToggled = false;
		savestateBreakpoint = false;
		statePlaybackMode = false;
		StatePlaybackActive = false;
		stateIndex = 0;
		playbackStates = new List<SaveState>();
		cupStates = new List<PropSaveState>();
		orangeStates = new List<PropSaveState>();
		hatStates = new List<PropSaveState>();
		Recording = false;
		LinesToFlush = new List<string>();
		PropCupFlush = new List<string>();
		PropOrangeFlush = new List<string>();
		PropHatFlush = new List<string>();
		player = GameObject.Find("Player");
		rbs = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
		sb = new StringBuilder(5000);
		sc = Object.FindObjectOfType<Saviour>();
		m_bShowOSD = true;
		m_OSDPosition = new Rect(50f, 50f, 400f, 500f);
		oldFixedDelta = Time.fixedDeltaTime;
		oldMaximumDelta = Time.maximumDeltaTime;
		currentFrameRate = 0;
		SetFrameRate();
		WalktoLineNo = -1;
		RuntoLineNo = -1;
		m_bPlayingBack = false;
		m_bPlaybackReady = false;
		TotalFrameCountOfInputFile = 0;
		FileInfo fileInfo = new FileInfo("GOI.rec");
		FileInfo fileInfo2 = new FileInfo("TASConfig.rec");
		if (!fileInfo.Exists)
		{
			File.Create("GOI.rec").Close();
		}
		if (!fileInfo2.Exists)
		{
			File.Create("TASConfig.rec").Close();
		}
		PlaybackStream = null;
		PlaybackResultStream = null;
		ManagerCurrentInput = new InputRecord();
		InputRecords = new List<InputRecord>();
	}

	public void CheckManagerInputs()
	{
		if (Input.GetKeyDown((KeyCode)291))
		{
			m_bShowOSD = !m_bShowOSD;
		}
		if (Input.GetKeyDown((KeyCode)282))
		{
			m_bPaused = !m_bPaused;
			if (!m_bPaused)
			{
				Time.timeScale = 1f;
				Time.maximumDeltaTime = oldMaximumDelta;
				oldMaximumDelta = Time.maximumDeltaTime;
				return;
			}
			Time.maximumDeltaTime = Time.fixedDeltaTime;
		}
		if (Input.GetKeyDown((KeyCode)283))
		{
			FlushWriterAndSaveRecording();
		}
		if (Input.GetKeyDown((KeyCode)284))
		{
			statePlaybackMode = !statePlaybackMode;
			m_bPlayingBack = false;
			Recording = false;
			if (statePlaybackMode)
			{
				StatePlaybackActive = false;
			}
			else if (!statePlaybackMode)
			{
				LinesToFlush.Clear();
				PropCupFlush.Clear();
				PropOrangeFlush.Clear();
				PropHatFlush.Clear();
			}
		}
		if (Input.GetKeyDown((KeyCode)285) && !statePlaybackMode)
		{
			propPlayback = false;
			ReadPropConfig();
			InitPlayback(bReload: false);
			LinesToFlush.Clear();
			PropCupFlush.Clear();
			PropOrangeFlush.Clear();
			PropHatFlush.Clear();
		}
		if (Input.GetKeyDown((KeyCode)286))
		{
			Camera main = Camera.main;
			main.orthographicSize *= 2f;
			PlayerPrefs.DeleteKey("NumSaves");
			PlayerPrefs.DeleteKey("SaveGame0");
			PlayerPrefs.DeleteKey("SaveGame1");
			PlayerPrefs.Save();
			SceneManager.LoadScene("Mian");
			SetFrameRate();
			if (!statePlaybackMode)
			{
				propPlayback = false;
				ReadPropConfig();
				InitPlayback();
				LinesToFlush.Clear();
				PropCupFlush.Clear();
				PropOrangeFlush.Clear();
				PropHatFlush.Clear();
			}
			else
			{
				StatePlaybackActive = !StatePlaybackActive;
				if (StatePlaybackActive)
				{
					stateIndex = 0;
					cupStates.Clear();
					orangeStates.Clear();
					hatStates.Clear();
					playbackStates.Clear();
					ReadStateFile();
					ReadPropConfig();
					if (propPlayback)
					{
						ReadPropStates();
					}
					player = GameObject.Find("Player");
					sc = Object.FindObjectOfType<Saviour>();
					playerRB = player.GetComponent<Rigidbody2D>();
					rbs = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
				}
			}
		}
		if (m_bPaused)
		{
			if (Input.GetKeyDown((KeyCode)93) || Input.GetKey((KeyCode)91))
			{
				Time.timeScale = 1f;
				DidFrameStep = true;
			}
			else
			{
				Time.timeScale = 0f;
			}
		}
	}

	public static SaveState FixMe(bool instantiateFix, Rigidbody2D[] rbs, uint ln)
	{
		//IL_004c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0051: Unknown result type (might be due to invalid IL or missing references)
		//IL_0070: Unknown result type (might be due to invalid IL or missing references)
		//IL_0075: Unknown result type (might be due to invalid IL or missing references)
		SaveState saveState = new SaveState();
		saveState.rbLinearVelocities = (Vector2[])(object)new Vector2[rbs.Length];
		saveState.rbAngularVelocities = new float[rbs.Length];
		saveState.rbPositions = (Vector2[])(object)new Vector2[rbs.Length];
		saveState.rbAngles = new float[rbs.Length];
		for (int i = 0; i < rbs.Length; i++)
		{
			saveState.rbLinearVelocities[i] = rbs[i].velocity;
			saveState.rbAngularVelocities[i] = rbs[i].angularVelocity;
			saveState.rbPositions[i] = rbs[i].position;
			saveState.rbAngles[i] = rbs[i].rotation;
		}
		return saveState;
	}

	public void ReadPropConfig()
	{
		List<string> list = File.ReadAllLines("TASConfig.rec").ToList();
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].ToLower() == "prop_playback")
			{
				propPlayback = true;
			}
		}
	}

	public void ReadPropStates()
	{
		//IL_0083: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e2: Unknown result type (might be due to invalid IL or missing references)
		//IL_015c: Unknown result type (might be due to invalid IL or missing references)
		//IL_018c: Unknown result type (might be due to invalid IL or missing references)
		//IL_01bb: Unknown result type (might be due to invalid IL or missing references)
		//IL_0234: Unknown result type (might be due to invalid IL or missing references)
		//IL_0263: Unknown result type (might be due to invalid IL or missing references)
		//IL_0290: Unknown result type (might be due to invalid IL or missing references)
		try
		{
			List<string> list = File.ReadAllLines("cup.rec").ToList();
			List<string> list2 = File.ReadAllLines("orange.rec").ToList();
			List<string> list3 = File.ReadAllLines("hat.rec").ToList();
			PropSaveState propSaveState = new PropSaveState();
			PropSaveState propSaveState2 = new PropSaveState();
			PropSaveState propSaveState3 = new PropSaveState();
			for (int i = 0; i < list2.Count; i++)
			{
				string[] array = list2[i].Split(',');
				propSaveState2.position = new Vector3(float.Parse(array[0]), float.Parse(array[1]), float.Parse(array[2]));
				propSaveState2.qrot = new Quaternion(float.Parse(array[3]), float.Parse(array[4]), float.Parse(array[5]), float.Parse(array[6]));
				propSaveState2.rotation = float.Parse(array[7]);
				propSaveState2.velocity = new Vector2(float.Parse(array[8]), float.Parse(array[9]));
				propSaveState2.angularVelocity = float.Parse(array[10]);
				orangeStates.Add(propSaveState2);
			}
			for (int j = 0; j < list3.Count; j++)
			{
				string[] array2 = list3[j].Split(',');
				propSaveState3.position = new Vector3(float.Parse(array2[0]), float.Parse(array2[1]), float.Parse(array2[2]));
				propSaveState3.qrot = new Quaternion(float.Parse(array2[3]), float.Parse(array2[4]), float.Parse(array2[5]), float.Parse(array2[6]));
				propSaveState3.rotation = float.Parse(array2[7]);
				propSaveState3.velocity = new Vector2(float.Parse(array2[8]), float.Parse(array2[9]));
				propSaveState3.angularVelocity = float.Parse(array2[10]);
				hatStates.Add(propSaveState3);
			}
			for (int k = 0; k < list.Count; k++)
			{
				string[] array3 = list[k].Split(',');
				propSaveState.position = new Vector3(float.Parse(array3[0]), float.Parse(array3[1]), float.Parse(array3[2]));
				propSaveState.qrot = new Quaternion(float.Parse(array3[3]), float.Parse(array3[4]), float.Parse(array3[5]), float.Parse(array3[6]));
				propSaveState.rotation = float.Parse(array3[7]);
				propSaveState.velocity = new Vector2(float.Parse(array3[8]), float.Parse(array3[9]));
				propSaveState.angularVelocity = float.Parse(array3[10]);
				cupStates.Add(propSaveState);
			}
		}
		catch (Exception ex)
		{
			DebugLog($"ReadProp states crashed because {ex.Message}");
		}
	}

	public void RecordPropStates()
	{
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c6: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d9: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ec: Unknown result type (might be due to invalid IL or missing references)
		//IL_0120: Unknown result type (might be due to invalid IL or missing references)
		//IL_0130: Unknown result type (might be due to invalid IL or missing references)
		//IL_0219: Unknown result type (might be due to invalid IL or missing references)
		//IL_022c: Unknown result type (might be due to invalid IL or missing references)
		//IL_023f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0252: Unknown result type (might be due to invalid IL or missing references)
		//IL_0265: Unknown result type (might be due to invalid IL or missing references)
		//IL_0278: Unknown result type (might be due to invalid IL or missing references)
		//IL_028b: Unknown result type (might be due to invalid IL or missing references)
		//IL_02c1: Unknown result type (might be due to invalid IL or missing references)
		//IL_02d2: Unknown result type (might be due to invalid IL or missing references)
		//IL_03bc: Unknown result type (might be due to invalid IL or missing references)
		//IL_03cf: Unknown result type (might be due to invalid IL or missing references)
		//IL_03e2: Unknown result type (might be due to invalid IL or missing references)
		//IL_03f5: Unknown result type (might be due to invalid IL or missing references)
		//IL_0408: Unknown result type (might be due to invalid IL or missing references)
		//IL_041b: Unknown result type (might be due to invalid IL or missing references)
		//IL_042e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0464: Unknown result type (might be due to invalid IL or missing references)
		//IL_0475: Unknown result type (might be due to invalid IL or missing references)
		Transform val = GameObject.Find("Props").transform.Find("Coffee+Cup+Takeaway");
		Transform val2 = GameObject.Find("Props").transform.Find("Orange");
		Transform val3 = GameObject.Find("Props").transform.Find("SnowHat");
		if (recordCup)
		{
			if ((Object)(object)val != (Object)null)
			{
				Rigidbody2D component = ((Component)val).GetComponent<Rigidbody2D>();
				string value = $"{val.position.x},{val.position.y},{val.position.z},{val.rotation.x},{val.rotation.y},{val.rotation.z},{val.rotation.w},";
				string value2 = $"{component.rotation},";
				string value3 = $"{component.velocity.x},{component.velocity.y},";
				string value4 = $"{component.angularVelocity}";
				sb.Append(value);
				sb.Append(value2);
				sb.Append(value3);
				sb.Append(value4);
				PropCupFlush.Add(sb.ToString());
				sb.Length = 0;
			}
			else
			{
				sb.Append("empty");
				PropCupFlush.Add(sb.ToString());
				sb.Length = 0;
			}
		}
		if (recordOrange)
		{
			if ((Object)(object)val2 != (Object)null)
			{
				Rigidbody2D component2 = ((Component)val2).GetComponent<Rigidbody2D>();
				string value5 = $"{val2.position.x},{val2.position.y},{val2.position.z},{val2.rotation.x},{val2.rotation.y},{val2.rotation.z},{val2.rotation.w},";
				string value6 = $"{component2.rotation},";
				string value7 = $"{component2.velocity.x},{component2.velocity.y},";
				string value8 = $"{component2.angularVelocity}";
				sb.Append(value5);
				sb.Append(value6);
				sb.Append(value7);
				sb.Append(value8);
				PropOrangeFlush.Add(sb.ToString());
				sb.Length = 0;
			}
			else
			{
				sb.Append("empty");
				PropOrangeFlush.Add(sb.ToString());
				sb.Length = 0;
			}
		}
		if (recordHat)
		{
			if ((Object)(object)val3 != (Object)null)
			{
				Rigidbody2D component3 = ((Component)val2).GetComponent<Rigidbody2D>();
				string value9 = $"{val3.position.x},{val3.position.y},{val3.position.z},{val3.rotation.x},{val3.rotation.y},{val3.rotation.z},{val3.rotation.w},";
				string value10 = $"{component3.rotation},";
				string value11 = $"{component3.velocity.x},{component3.velocity.y},";
				string value12 = $"{component3.angularVelocity}";
				sb.Append(value9);
				sb.Append(value10);
				sb.Append(value11);
				sb.Append(value12);
				PropHatFlush.Add(sb.ToString());
				sb.Length = 0;
			}
			else
			{
				sb.Append("empty");
				PropHatFlush.Add(sb.ToString());
				sb.Length = 0;
			}
		}
	}

	public void ReadStateFile()
	{
		//IL_0203: Unknown result type (might be due to invalid IL or missing references)
		//IL_020b: Unknown result type (might be due to invalid IL or missing references)
		//IL_038b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0390: Unknown result type (might be due to invalid IL or missing references)
		//IL_03a0: Unknown result type (might be due to invalid IL or missing references)
		//IL_03a5: Unknown result type (might be due to invalid IL or missing references)
		//IL_03b5: Unknown result type (might be due to invalid IL or missing references)
		//IL_03ba: Unknown result type (might be due to invalid IL or missing references)
		//IL_03ca: Unknown result type (might be due to invalid IL or missing references)
		//IL_03cf: Unknown result type (might be due to invalid IL or missing references)
		//IL_03df: Unknown result type (might be due to invalid IL or missing references)
		//IL_03e4: Unknown result type (might be due to invalid IL or missing references)
		//IL_03f4: Unknown result type (might be due to invalid IL or missing references)
		//IL_03f9: Unknown result type (might be due to invalid IL or missing references)
		//IL_04a5: Unknown result type (might be due to invalid IL or missing references)
		//IL_04aa: Unknown result type (might be due to invalid IL or missing references)
		//IL_04ba: Unknown result type (might be due to invalid IL or missing references)
		//IL_04bf: Unknown result type (might be due to invalid IL or missing references)
		//IL_04cf: Unknown result type (might be due to invalid IL or missing references)
		//IL_04d4: Unknown result type (might be due to invalid IL or missing references)
		//IL_04e4: Unknown result type (might be due to invalid IL or missing references)
		//IL_04e9: Unknown result type (might be due to invalid IL or missing references)
		//IL_04f9: Unknown result type (might be due to invalid IL or missing references)
		//IL_04fe: Unknown result type (might be due to invalid IL or missing references)
		//IL_050e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0513: Unknown result type (might be due to invalid IL or missing references)
		//IL_051a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0523: Unknown result type (might be due to invalid IL or missing references)
		if ((Object)(object)sc == (Object)null || (Object)(object)player == (Object)null || rbs == null)
		{
			sc = Object.FindObjectOfType<Saviour>();
			player = GameObject.Find("Player");
			playerRB = player.GetComponent<Rigidbody2D>();
			rbs = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
			if ((Object)(object)sc == (Object)null || (Object)(object)player == (Object)null || rbs == null)
			{
				DebugLog("One of our requirements is null??");
			}
		}
		try
		{
			List<string> list = File.ReadAllLines("GOIState.rec").ToList();
			int num = list.IndexOf(list.Find((string x) => x.StartsWith("!")));
			int num2 = list.IndexOf(list.Find((string y) => y.StartsWith("~")));
			if (num != -1 && num != 0)
			{
				string value = list[num].Replace("!", "");
				list[num] = value;
				list.RemoveRange(0, num);
				gotoToggled = true;
				savestateBreakpoint = false;
				lastGotoLineNo = num;
			}
			else if (num2 != -1)
			{
				string value2 = list[num2].Replace("~", "");
				list[num2] = value2;
				lastSaveStateLineNo = num2;
				list.RemoveRange(0, num2);
				savestateBreakpoint = true;
			}
			for (int num3 = 0; num3 < list.Count; num3++)
			{
				if (!list[num3].StartsWith("#") && !list[num3].StartsWith(";") && !string.IsNullOrEmpty(list[num3]))
				{
					uint ln = (uint)(gotoToggled ? num3 : (num3 + num));
					SaveState saveState = FixMe(instantiateFix: true, rbs, ln);
					string[] array = list[num3].Split(',');
					Vector3 playerPos = default(Vector3);
					Quaternion playerRot = default(Quaternion);
					playerPos.x = float.Parse(array[0]);
					playerPos.y = float.Parse(array[1]);
					playerPos.z = float.Parse(array[2]);
					playerRot.x = float.Parse(array[3]);
					playerRot.y = float.Parse(array[4]);
					playerRot.z = float.Parse(array[5]);
					playerRot.w = float.Parse(array[6]);
					Vector2[] array2 = (Vector2[])(object)new Vector2[6];
					Vector2[] array3 = (Vector2[])(object)new Vector2[6];
					float[] array4 = new float[6];
					float[] array5 = new float[6];
					int num4 = 7;
					for (int num5 = 0; num5 < 6; num5++)
					{
						array2[num5].x = float.Parse(array[num4++]);
						array2[num5].y = float.Parse(array[num4++]);
					}
					for (int num6 = 0; num6 < 6; num6++)
					{
						array3[num6].x = float.Parse(array[num4++]);
						array3[num6].y = float.Parse(array[num4++]);
					}
					for (int num7 = 0; num7 < 6; num7++)
					{
						array5[num7] = float.Parse(array[num4++]);
					}
					for (int num8 = 0; num8 < 6; num8++)
					{
						array4[num8] = float.Parse(array[num4++]);
					}
					saveState.rbPositions[0] = array2[0];
					saveState.rbPositions[1] = array2[1];
					saveState.rbPositions[2] = array2[2];
					saveState.rbPositions[3] = array2[3];
					saveState.rbPositions[4] = array2[4];
					saveState.rbPositions[5] = array2[5];
					saveState.rbAngles[0] = array4[0];
					saveState.rbAngles[1] = array4[1];
					saveState.rbAngles[2] = array4[2];
					saveState.rbAngles[3] = array4[3];
					saveState.rbAngles[4] = array4[4];
					saveState.rbAngles[5] = array4[5];
					saveState.rbAngularVelocities[0] = array5[0];
					saveState.rbAngularVelocities[1] = array5[1];
					saveState.rbAngularVelocities[2] = array5[2];
					saveState.rbAngularVelocities[3] = array5[3];
					saveState.rbAngularVelocities[4] = array5[4];
					saveState.rbAngularVelocities[5] = array5[5];
					saveState.rbLinearVelocities[0] = array3[0];
					saveState.rbLinearVelocities[1] = array3[1];
					saveState.rbLinearVelocities[2] = array3[2];
					saveState.rbLinearVelocities[3] = array3[3];
					saveState.rbLinearVelocities[4] = array3[4];
					saveState.rbLinearVelocities[5] = array3[5];
					saveState.playerPos = playerPos;
					saveState.playerRot = playerRot;
					playbackStates.Add(saveState);
				}
			}
		}
		catch (Exception ex)
		{
			DebugLog($"ReadStateFile caught exception {ex.Message}\n");
		}
	}

	public bool ReadInputFile()
	{
		try
		{
			InputRecords.Clear();
			if (!new FileInfo("GOI.rec").Exists)
			{
				DebugLog("The recording file does not exist.\r\n");
				return false;
			}
			int num = 0;
			if (PlaybackStream == null)
			{
				PlaybackStream = new FileStream("GOI.rec", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			}
			PlaybackStream.Seek(0L, SeekOrigin.Begin);
			using (StreamReader streamReader = new StreamReader(PlaybackStream))
			{
				while (!streamReader.EndOfStream)
				{
					string text = streamReader.ReadLine();
					if (text.IndexOf("Runto", StringComparison.OrdinalIgnoreCase) == 0)
					{
						RuntoLineNo = num;
						num++;
						continue;
					}
					if (text.IndexOf("Walkto", StringComparison.OrdinalIgnoreCase) == 0)
					{
						WalktoLineNo = num;
						num++;
						continue;
					}
					InputRecord inputRecord = new InputRecord(text, ++num, 0);
					if (inputRecord.Frames != 0)
					{
						InputRecords.Add(inputRecord);
						TotalFrameCountOfInputFile += inputRecord.Frames;
					}
				}
			}
			PlaybackStream.Dispose();
			PlaybackStream = null;
			return true;
		}
		catch (Exception ex)
		{
			DebugLog("Couldn't read input file: " + ex.ToString());
			return false;
		}
	}

	private void InitPlayback(bool bReload = true)
	{
		PlaybackValues[0] = 0f;
		PlaybackValues[1] = 0f;
		TotalFrameCountOfInputFile = 0;
		RuntoLineNo = -1;
		WalktoLineNo = -1;
		Recording = true;
		if (m_bPlayingBack && bReload)
		{
			Recording = false;
			m_bPlayingBack = false;
			m_bPlaybackReady = false;
			return;
		}
		if (!ReadInputFile())
		{
			DebugLog("Failed to read input file.");
			return;
		}
		m_bPlayingBack = true;
		CurrentFrame = 0;
		InputIndex = 0;
		if (InputRecords.Count > 0)
		{
			TASCurrentInput = InputRecords[0];
			FrameToNext = TASCurrentInput.Frames;
			m_bPlaybackReady = true;
		}
		else
		{
			TASCurrentInput = new InputRecord();
			FrameToNext = 1;
			m_bPlaybackReady = false;
			m_bPlayingBack = false;
		}
	}

	public int ReloadPlayback()
	{
		int currentFrame = CurrentFrame;
		InitPlayback(bReload: false);
		CurrentFrame = currentFrame;
		while (CurrentFrame > FrameToNext)
		{
			if (InputIndex + 1 >= InputRecords.Count)
			{
				InputIndex++;
				return InputRecords.Count;
			}
			TASCurrentInput = InputRecords[++InputIndex];
			FrameToNext += TASCurrentInput.Frames;
		}
		return InputRecords.Count;
	}

	public void FlushWriterAndSaveRecording()
	{
		if (Recording)
		{
			DebugLog("Can't flush writer because we are recording?");
			return;
		}
		using (FileStream fileStream = new FileStream("GOIState.rec", FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
		{
			if (fileStream.Length > 0)
			{
				fileStream.Seek(0L, SeekOrigin.End);
			}
			using StreamWriter streamWriter = new StreamWriter(fileStream);
			foreach (string item in LinesToFlush)
			{
				streamWriter.WriteLine(item);
			}
		}
		using (FileStream fileStream2 = new FileStream("cup.rec", FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
		{
			if (fileStream2.Length > 0)
			{
				fileStream2.Seek(0L, SeekOrigin.End);
			}
			using StreamWriter streamWriter2 = new StreamWriter(fileStream2);
			foreach (string item2 in PropCupFlush)
			{
				streamWriter2.WriteLine(item2);
			}
		}
		using (FileStream fileStream3 = new FileStream("orange.rec", FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
		{
			if (fileStream3.Length > 0)
			{
				fileStream3.Seek(0L, SeekOrigin.End);
			}
			using StreamWriter streamWriter3 = new StreamWriter(fileStream3);
			foreach (string item3 in PropOrangeFlush)
			{
				streamWriter3.WriteLine(item3);
			}
		}
		using (FileStream fileStream4 = new FileStream("hat.rec", FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
		{
			if (fileStream4.Length > 0)
			{
				fileStream4.Seek(0L, SeekOrigin.End);
			}
			using StreamWriter streamWriter4 = new StreamWriter(fileStream4);
			foreach (string item4 in PropHatFlush)
			{
				streamWriter4.WriteLine(item4);
			}
		}
		LinesToFlush.Clear();
		PropCupFlush.Clear();
		PropOrangeFlush.Clear();
		PropHatFlush.Clear();
	}

	public void DoRecord()
	{
		//IL_0084: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00be: Unknown result type (might be due to invalid IL or missing references)
		//IL_00db: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f8: Unknown result type (might be due to invalid IL or missing references)
		//IL_0115: Unknown result type (might be due to invalid IL or missing references)
		//IL_0132: Unknown result type (might be due to invalid IL or missing references)
		if ((Object)(object)sc == (Object)null || (Object)(object)player == (Object)null || rbs == null)
		{
			sc = Object.FindObjectOfType<Saviour>();
			player = GameObject.Find("Player");
			rbs = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
		}
		if (!Recording)
		{
			return;
		}
		try
		{
			SaveState saveState = sc.Save();
			string value = $"{player.transform.position.x},{player.transform.position.y},{player.transform.position.z},{player.transform.rotation.x},{player.transform.rotation.y},{player.transform.rotation.z},{player.transform.rotation.w},";
			string value2 = $"{saveState.rbPositions[0].x},{saveState.rbPositions[0].y},";
			string value3 = $"{saveState.rbPositions[1].x},{saveState.rbPositions[1].y},";
			string value4 = $"{saveState.rbPositions[2].x},{saveState.rbPositions[2].y},";
			string value5 = $"{saveState.rbPositions[3].x},{saveState.rbPositions[3].y},";
			string value6 = $"{saveState.rbPositions[4].x},{saveState.rbPositions[4].y},";
			string value7 = $"{saveState.rbPositions[5].x},{saveState.rbPositions[5].y},";
			string value8 = $"{saveState.rbLinearVelocities[0].x},{saveState.rbLinearVelocities[0].y},";
			string value9 = $"{saveState.rbLinearVelocities[1].x},{saveState.rbLinearVelocities[1].y},";
			string value10 = $"{saveState.rbLinearVelocities[2].x},{saveState.rbLinearVelocities[2].y},";
			string value11 = $"{saveState.rbLinearVelocities[3].x},{saveState.rbLinearVelocities[3].y},";
			string value12 = $"{saveState.rbLinearVelocities[4].x},{saveState.rbLinearVelocities[4].y},";
			string value13 = $"{saveState.rbLinearVelocities[5].x},{saveState.rbLinearVelocities[5].y},";
			string value14 = $"{saveState.rbAngularVelocities[0]},";
			string value15 = $"{saveState.rbAngularVelocities[1]},";
			string value16 = $"{saveState.rbAngularVelocities[2]},";
			string value17 = $"{saveState.rbAngularVelocities[3]},";
			string value18 = $"{saveState.rbAngularVelocities[4]},";
			string value19 = $"{saveState.rbAngularVelocities[5]},";
			string value20 = $"{saveState.rbAngles[0]},";
			string value21 = $"{saveState.rbAngles[1]},";
			string value22 = $"{saveState.rbAngles[2]},";
			string value23 = $"{saveState.rbAngles[3]},";
			string value24 = $"{saveState.rbAngles[4]},";
			string value25 = $"{saveState.rbAngles[5]},";
			string value26 = $"{saveState.hingePos},";
			string value27 = $"{saveState.hingeVel},";
			string value28 = $"{saveState.sliderVel},";
			string value29 = $"{saveState.sliderPos}";
			sb.Append(value);
			sb.Append(value2);
			sb.Append(value3);
			sb.Append(value4);
			sb.Append(value5);
			sb.Append(value6);
			sb.Append(value7);
			sb.Append(value8);
			sb.Append(value9);
			sb.Append(value10);
			sb.Append(value11);
			sb.Append(value12);
			sb.Append(value13);
			sb.Append(value14);
			sb.Append(value15);
			sb.Append(value16);
			sb.Append(value17);
			sb.Append(value18);
			sb.Append(value19);
			sb.Append(value20);
			sb.Append(value21);
			sb.Append(value22);
			sb.Append(value23);
			sb.Append(value24);
			sb.Append(value25);
			sb.Append(value26);
			sb.Append(value27);
			sb.Append(value28);
			sb.Append(value29);
			LinesToFlush.Add(sb.ToString());
			sb.Length = 0;
			if (propPlayback)
			{
				RecordPropStates();
			}
		}
		catch (Exception ex)
		{
			DebugLog($"DoRecord caught exception {ex.Message}\n");
		}
	}

	public void DoStatePlayback()
	{
		//IL_0027: Unknown result type (might be due to invalid IL or missing references)
		//IL_0037: Unknown result type (might be due to invalid IL or missing references)
		//IL_004f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0055: Unknown result type (might be due to invalid IL or missing references)
		//IL_005a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0064: Unknown result type (might be due to invalid IL or missing references)
		//IL_007a: Unknown result type (might be due to invalid IL or missing references)
		//IL_02bd: Unknown result type (might be due to invalid IL or missing references)
		//IL_02d4: Unknown result type (might be due to invalid IL or missing references)
		//IL_02ff: Unknown result type (might be due to invalid IL or missing references)
		//IL_021d: Unknown result type (might be due to invalid IL or missing references)
		//IL_022e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0240: Unknown result type (might be due to invalid IL or missing references)
		//IL_0252: Unknown result type (might be due to invalid IL or missing references)
		//IL_0264: Unknown result type (might be due to invalid IL or missing references)
		//IL_0276: Unknown result type (might be due to invalid IL or missing references)
		//IL_044c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0463: Unknown result type (might be due to invalid IL or missing references)
		//IL_048e: Unknown result type (might be due to invalid IL or missing references)
		//IL_03ac: Unknown result type (might be due to invalid IL or missing references)
		//IL_03bd: Unknown result type (might be due to invalid IL or missing references)
		//IL_03cf: Unknown result type (might be due to invalid IL or missing references)
		//IL_03e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_03f3: Unknown result type (might be due to invalid IL or missing references)
		//IL_0405: Unknown result type (might be due to invalid IL or missing references)
		//IL_061d: Unknown result type (might be due to invalid IL or missing references)
		//IL_062e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0640: Unknown result type (might be due to invalid IL or missing references)
		//IL_0652: Unknown result type (might be due to invalid IL or missing references)
		//IL_0664: Unknown result type (might be due to invalid IL or missing references)
		//IL_0676: Unknown result type (might be due to invalid IL or missing references)
		//IL_0683: Unknown result type (might be due to invalid IL or missing references)
		//IL_069e: Unknown result type (might be due to invalid IL or missing references)
		//IL_06ba: Unknown result type (might be due to invalid IL or missing references)
		//IL_04fe: Unknown result type (might be due to invalid IL or missing references)
		//IL_0516: Unknown result type (might be due to invalid IL or missing references)
		//IL_054d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0558: Unknown result type (might be due to invalid IL or missing references)
		//IL_0562: Unknown result type (might be due to invalid IL or missing references)
		//IL_058a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0596: Unknown result type (might be due to invalid IL or missing references)
		//IL_05a0: Unknown result type (might be due to invalid IL or missing references)
		//IL_05ca: Unknown result type (might be due to invalid IL or missing references)
		//IL_05d6: Unknown result type (might be due to invalid IL or missing references)
		//IL_05e0: Unknown result type (might be due to invalid IL or missing references)
		//IL_06e9: Unknown result type (might be due to invalid IL or missing references)
		//IL_071d: Unknown result type (might be due to invalid IL or missing references)
		player = GameObject.Find("Player");
		rbs = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
		if (lastPosition != player.transform.position)
		{
			stateVelocity = (player.transform.position - lastPosition) / Time.fixedDeltaTime;
			lastPosition = player.transform.position;
		}
		if (!StatePlaybackActive)
		{
			return;
		}
		Transform val = GameObject.Find("Props").transform.Find("Coffee+Cup+Takeaway");
		Transform val2 = GameObject.Find("Props").transform.Find("Orange");
		Transform val3 = GameObject.Find("Props").transform.Find("SnowHat");
		PropSaveState propSaveState = null;
		PropSaveState propSaveState2 = null;
		PropSaveState propSaveState3 = null;
		Rigidbody2D component = ((Component)val).GetComponent<Rigidbody2D>();
		Rigidbody2D component2 = ((Component)val2).GetComponent<Rigidbody2D>();
		Rigidbody2D component3 = ((Component)val3).GetComponent<Rigidbody2D>();
		if (playbackStates.Count <= 0)
		{
			StatePlaybackActive = false;
			DebugLog("No states to playback!\n");
			return;
		}
		if (stateIndex == playbackStates.Count)
		{
			StatePlaybackActive = false;
			DebugLog("State playback finished.\n");
			return;
		}
		SaveState saveState = playbackStates[stateIndex];
		if (propPlayback)
		{
			propSaveState = cupStates[stateIndex];
			propSaveState2 = orangeStates[stateIndex];
			propSaveState3 = hatStates[stateIndex];
		}
		if (gotoToggled)
		{
			if (propPlayback)
			{
				propSaveState = cupStates[lastGotoLineNo];
				propSaveState2 = orangeStates[lastGotoLineNo];
				propSaveState3 = hatStates[lastGotoLineNo];
			}
			SleepAll();
			if (propPlayback)
			{
				((Component)val).gameObject.SetActive(false);
				((Component)val2).gameObject.SetActive(false);
				((Component)val3).gameObject.SetActive(false);
				((Component)val).transform.position = propSaveState.position;
				((Component)val).transform.rotation = propSaveState.qrot;
				((Component)val2).transform.position = propSaveState2.position;
				((Component)val2).transform.rotation = propSaveState2.qrot;
				((Component)val3).transform.position = propSaveState3.position;
				((Component)val3).transform.rotation = propSaveState3.qrot;
				((Component)val).gameObject.SetActive(true);
				((Component)val2).gameObject.SetActive(true);
				((Component)val3).gameObject.SetActive(true);
			}
			player.SetActive(false);
			player.transform.position = saveState.playerPos;
			player.transform.rotation = saveState.playerRot;
			player.SetActive(true);
			((Component)Camera.main).SendMessage("Teleport", (object)player.transform.position);
			WakeAll(stopVelocity: false);
			Time.timeScale = 0f;
		}
		else if (savestateBreakpoint)
		{
			if (propPlayback)
			{
				propSaveState = cupStates[lastSaveStateLineNo];
				propSaveState2 = orangeStates[lastSaveStateLineNo];
				propSaveState3 = hatStates[lastSaveStateLineNo];
			}
			SleepAll();
			if (propPlayback)
			{
				((Component)val).gameObject.SetActive(false);
				((Component)val2).gameObject.SetActive(false);
				((Component)val3).gameObject.SetActive(false);
				((Component)val).transform.position = propSaveState.position;
				((Component)val).transform.rotation = propSaveState.qrot;
				((Component)val2).transform.position = propSaveState2.position;
				((Component)val2).transform.rotation = propSaveState2.qrot;
				((Component)val3).transform.position = propSaveState3.position;
				((Component)val3).transform.rotation = propSaveState3.qrot;
				((Component)val).gameObject.SetActive(true);
				((Component)val2).gameObject.SetActive(true);
				((Component)val3).gameObject.SetActive(true);
			}
			player.SetActive(false);
			player.transform.position = saveState.playerPos;
			player.transform.rotation = saveState.playerRot;
			player.SetActive(true);
			((Component)Camera.main).SendMessage("Teleport", (object)player.transform.position);
			WakeAll(stopVelocity: false);
			Time.timeScale = 0f;
		}
		if (gotoToggled || savestateBreakpoint)
		{
			if ((Object)(object)player == (Object)null)
			{
				DebugLog("Player is somehow null for goto?\n");
			}
			Rigidbody2D[] componentsInChildren = ((Component)player.transform).GetComponentsInChildren<Rigidbody2D>();
			for (int i = 0; i < 6; i++)
			{
				componentsInChildren[i].velocity = saveState.rbLinearVelocities[i];
				componentsInChildren[i].position = saveState.rbPositions[i];
				componentsInChildren[i].rotation = saveState.rbAngles[i];
			}
			if (propPlayback)
			{
				component.velocity = new Vector2(propSaveState.velocity.x, propSaveState.velocity.y);
				component.angularVelocity = propSaveState.angularVelocity;
				component.rotation = propSaveState.rotation;
				component2.velocity = new Vector2(propSaveState2.velocity.x, propSaveState2.velocity.y);
				component2.angularVelocity = propSaveState2.angularVelocity;
				component2.rotation = propSaveState2.rotation;
				component3.velocity = new Vector2(propSaveState3.velocity.x, propSaveState3.velocity.y);
				component3.angularVelocity = propSaveState3.angularVelocity;
				component3.rotation = propSaveState3.rotation;
			}
		}
		else
		{
			if (propPlayback)
			{
				((Component)val).transform.position = propSaveState.position;
				((Component)val).transform.rotation = propSaveState.qrot;
				((Component)val2).transform.position = propSaveState2.position;
				((Component)val2).transform.rotation = propSaveState2.qrot;
				((Component)val3).transform.position = propSaveState3.position;
				((Component)val3).transform.rotation = propSaveState3.qrot;
				component.AddForce(propSaveState.velocity);
				component.AddTorque(propSaveState.angularVelocity);
				component2.AddForce(propSaveState2.velocity);
				component2.AddTorque(propSaveState2.angularVelocity);
				component3.AddForce(propSaveState3.velocity);
				component3.AddTorque(propSaveState3.angularVelocity);
			}
			for (int j = 0; j < rbs.Length; j++)
			{
				rbs[j].MovePosition(saveState.rbPositions[j]);
				rbs[j].MoveRotation(saveState.rbAngles[j]);
				rbs[j].AddForce(saveState.rbLinearVelocities[j]);
				rbs[j].AddTorque(saveState.rbAngularVelocities[j]);
			}
		}
		stateIndex++;
		if (gotoToggled)
		{
			gotoToggled = false;
			StatePlaybackActive = false;
			statePlaybackMode = false;
			stateIndex = 0;
			LinesToFlush.Clear();
			PropCupFlush.Clear();
			PropOrangeFlush.Clear();
			PropHatFlush.Clear();
			playbackStates.Clear();
			cupStates.Clear();
			orangeStates.Clear();
			hatStates.Clear();
		}
		else if (savestateBreakpoint)
		{
			savestateBreakpoint = false;
			LinesToFlush.Clear();
			PropCupFlush.Clear();
			PropOrangeFlush.Clear();
			PropHatFlush.Clear();
		}
	}

	public float[] DoPlayback(bool didFramestep)
	{
		bool flag = didFramestep;
		if (InputIndex < InputRecords.Count)
		{
			if (flag)
			{
				int done = TASCurrentInput.Done;
				ReloadPlayback();
				TASCurrentInput.Done += done;
			}
			if (CurrentFrame >= FrameToNext)
			{
				if (InputIndex + 1 >= InputRecords.Count)
				{
					if (flag)
					{
						int num = ReloadPlayback();
						if (InputIndex + 1 >= num)
						{
							InputIndex++;
							m_bPlayingBack = false;
							m_bPlaybackReady = false;
							Recording = false;
							return PlaybackValues;
						}
					}
					else if (InputIndex + 1 >= InputRecords.Count)
					{
						InputIndex++;
						m_bPlayingBack = false;
						m_bPlaybackReady = false;
						Recording = false;
						DebugLog($"Input File playback finished, We have {LinesToFlush.Count()} records pending flushing.\n");
						return PlaybackValues;
					}
				}
				TASCurrentInput = InputRecords[++InputIndex];
				if (RuntoLineNo != -1)
				{
					if (TASCurrentInput.Line < RuntoLineNo)
					{
						Time.timeScale = 10f;
						Time.fixedDeltaTime = 1f / 120f;
					}
					else
					{
						RuntoLineNo = -1;
						m_bPaused = true;
						Time.timeScale = 0f;
						Time.fixedDeltaTime = 1f / 120f;
					}
				}
				else if (WalktoLineNo != -1)
				{
					if (TASCurrentInput.Line < WalktoLineNo)
					{
						Time.timeScale = 1f;
						Time.fixedDeltaTime = 1f / 120f;
					}
					else
					{
						WalktoLineNo = -1;
						m_bPaused = true;
						Time.timeScale = 0f;
						Time.fixedDeltaTime = 1f / 120f;
					}
				}
				FrameToNext += TASCurrentInput.Frames;
			}
			else
			{
				TASCurrentInput.Done++;
			}
			CurrentFrame++;
			PlaybackValues[0] = TASCurrentInput.HingeSpeed;
			PlaybackValues[1] = TASCurrentInput.SliderSpeed;
			return PlaybackValues;
		}
		return PlaybackValues;
	}

	public void Manager_OnGUI()
	{
		//IL_00de: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ee: Unknown result type (might be due to invalid IL or missing references)
		//IL_02b3: Unknown result type (might be due to invalid IL or missing references)
		//IL_0246: Unknown result type (might be due to invalid IL or missing references)
		//IL_0260: Unknown result type (might be due to invalid IL or missing references)
		//IL_027b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0280: Unknown result type (might be due to invalid IL or missing references)
		//IL_028f: Unknown result type (might be due to invalid IL or missing references)
		//IL_01ef: Unknown result type (might be due to invalid IL or missing references)
		//IL_0204: Unknown result type (might be due to invalid IL or missing references)
		if (!m_bShowOSD)
		{
			return;
		}
		bool statePlaybackActive = StatePlaybackActive;
		string empty = string.Empty;
		if (statePlaybackMode)
		{
			empty = "Playback Mode: State\n";
			if (statePlaybackActive)
			{
				empty = $"State playback active\n";
			}
		}
		else
		{
			empty = "Playback Mode: Input File\n";
			empty += string.Format("Playing back : {0}\n", m_bPlayingBack ? "true" : "false");
		}
		if (statePlaybackActive)
		{
			empty += $"Current State Playback Line Number: {stateIndex}\n";
			decimal num = (decimal)((double)stateIndex / 120.0);
			decimal num2 = decimal.Truncate(num);
			decimal num3 = num - num2;
			empty += $"Time: sec: {num2}, ms: {num3 * 1000m}\n";
			empty += $"\n Velocity X: {stateVelocity.x} | Velocity Y: {stateVelocity.y}";
		}
		if (m_bPlayingBack)
		{
			if ((Object)(object)playerRB == (Object)null || (Object)(object)player == (Object)null)
			{
				player = GameObject.Find("Player");
				playerRB = player.GetComponent<Rigidbody2D>();
			}
			empty += $"Done: {TASCurrentInput.Done} / Frames {TASCurrentInput.Frames} || (Ln: {TASCurrentInput.Line}) - [{TASCurrentInput.ToOutputNoFrames()}]";
			empty += $"\n Current: {CurrentFrame} / Total: {TotalFrameCountOfInputFile}";
			if ((Object)(object)playerRB != (Object)null)
			{
				empty += $"\n Velocity X: {playerRB.velocity.x} | Velocity Y: {playerRB.velocity.y}";
			}
		}
		if ((Object)(object)GameObject.Find("Player").GetComponent<PlayerControl>() != (Object)null)
		{
			empty += $"\n PlayerTransformPos: {player.transform.position.x} | {player.transform.position.y}";
			Rect val = tutorialRect;
			if (((Rect)(ref val)).Contains(player.transform.position))
			{
				empty += $"\n Tutorial Split!";
			}
		}
		GUI.Label(m_OSDPosition, empty);
	}

	public void FixedUpdate()
	{
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		if ((Object)(object)player == (Object)null)
		{
			player = GameObject.Find("Player");
		}
		lastPosition = player.transform.position;
	}

	public void SetFrameRate(int rate = 120)
	{
		if (currentFrameRate == rate || rate == 120)
		{
			Time.fixedDeltaTime = 1f / 120f;
			return;
		}
		currentFrameRate = rate;
		Time.captureFramerate = 120;
		Time.maximumDeltaTime = Time.fixedDeltaTime;
	}

	private void SleepAll(bool stopVelocity = false)
	{
		//IL_0019: Unknown result type (might be due to invalid IL or missing references)
		Rigidbody2D[] array = rbs;
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Sleep();
			if (stopVelocity)
			{
				array[i].velocity = Vector2.zero;
				array[i].angularVelocity = 0f;
			}
		}
	}

	private void WakeAll(bool stopVelocity)
	{
		//IL_0019: Unknown result type (might be due to invalid IL or missing references)
		Rigidbody2D[] array = rbs;
		for (int i = 0; i < array.Length; i++)
		{
			array[i].WakeUp();
			if (stopVelocity)
			{
				array[i].velocity = Vector2.zero;
				array[i].angularVelocity = 0f;
			}
		}
	}
}
