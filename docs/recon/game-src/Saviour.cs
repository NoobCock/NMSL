using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using GOILevelImporter;
using UnityEngine;

public class Saviour : MonoBehaviour
{
	public Narrator narrator;

	public Rigidbody2D hammer;

	public SliderJoint2D slider;

	public HingeJoint2D hinge;

	public Rigidbody2D cursor;

	public HingeJoint2D hubJoint;

	public Transform playerTransform;

	private JointMotor2D stillHingeMotor;

	private JointMotor2D stillSliderMotor;

	private JointMotor2D stillHubMotor;

	private SaveState[] debugSaves;

	private int currentSave;

	public PlayerControl pc;

	public CameraControl cc;

	private MemoryStream stream;

	private StreamWriter streamWriter;

	private TextReader textReader;

	private XmlSerializer serializer;

	private int frame;

	private int saveNum;

	private bool willPlayAnimation;

	private int savesSinceWrite;

	private int savesPerWrite = 2;

	public bool canReset;

	private string saveString;

	private byte[] tempByteArray;

	public Transform spine1;

	public Transform spine2;

	public float targetMaxDelta = 1f / 15f;

	private void Start()
	{
		canReset = true;
		savesSinceWrite = 20;
		stillHingeMotor = hinge.motor;
		stillHingeMotor.motorSpeed = 0f;
		stillSliderMotor = hinge.motor;
		stillSliderMotor.motorSpeed = 0f;
		stillHubMotor = hubJoint.motor;
		stillHubMotor.motorSpeed = 0f;
		stillHubMotor.maxMotorTorque = 100f;
		cursor.position = hammer.position;
		slider.motor = stillSliderMotor;
		hinge.motor = stillHingeMotor;
		hubJoint.motor = stillHubMotor;
		debugSaves = new SaveState[2];
		debugSaves[0] = new SaveState();
		debugSaves[1] = new SaveState();
		currentSave = 0;
		stream = new MemoryStream();
		streamWriter = new StreamWriter(stream, Encoding.UTF8);
		serializer = new XmlSerializer(typeof(SaveState));
		frame = 0;
		Debug.Log("Application version " + float.Parse(Application.version, CultureInfo.InvariantCulture));
		if (PlayerPrefs.GetInt("NumSaves") != 0)
		{
			saveNum = PlayerPrefs.GetInt("NumSaves");
		}
		else
		{
			saveNum = 0;
			PlayerPrefs.SetInt("NumSaves", 0);
		}
		if (saveNum <= 0)
		{
			Debug.Log("no save detected");
			willPlayAnimation = true;
		}
		else if (LoadNewestSave())
		{
			willPlayAnimation = false;
		}
		else
		{
			Debug.Log("couldn't load save");
			willPlayAnimation = true;
		}
	}

	public void ResetPlayerButNotDialogue()
	{
		Camera.main.SendMessage("FadeIn");
		Load(new SaveState
		{
			hingePos = -1109.8397f,
			hingeVel = 0f,
			sliderPos = -0.7706918f,
			sliderVel = 0f,
			camPos = new Vector3(-42.46717f, -1.342597f, -20f),
			playerPos = new Vector3(-44.292595f, -2.4218144f, 0f),
			playerRot = Quaternion.Euler(0f, 0f, 359.9106f),
			rbLinearVelocities = new Vector2[6]
			{
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero
			},
			rbAngularVelocities = new float[6],
			rbPositions = new Vector2[6]
			{
				new Vector2(-44.292595f, -2.4218144f),
				new Vector2(-44.292595f, -1.8218141f),
				new Vector2(-44.292595f, -1.8218148f),
				new Vector2(-44.39062f, -1.7534542f),
				new Vector2(-43.430946f, -2.4262254f),
				new Vector2(-42.546608f, -3.046185f)
			},
			rbAngles = new float[6] { -0.08937922f, 0f, -34.891838f, 145.10817f, 144.96793f, 144.96788f },
			saveNum = 1,
			version = Application.version,
			keyDialogDone = Convert.ToBase64String(narrator.getKeyDialogDoneList()),
			observationDialogDone = Convert.ToBase64String(narrator.getObservationDialogDoneList()),
			condolenceDialogDone = Convert.ToBase64String(narrator.getCondolenceDialogDoneList())
		});
		willPlayAnimation = false;
	}

	public void OnDestroy()
	{
		if (streamWriter != null)
		{
			streamWriter.Flush();
		}
	}

	public void SaveGameNow(bool writeToDisk)
	{
		if (LevelLoader.Async)
		{
			return;
		}
		stream = new MemoryStream();
		streamWriter = new StreamWriter(stream, Encoding.UTF8);
		if (stream == null)
		{
			return;
		}
		currentSave = ((currentSave == 0) ? 1 : 0);
		debugSaves[currentSave] = Save();
		serializer.Serialize(streamWriter, debugSaves[currentSave]);
		saveString = Encoding.UTF8.GetString(stream.GetBuffer());
		if (!saveString.StartsWith("<?") || !saveString.EndsWith(">"))
		{
			streamWriter.Flush();
			stream.SetLength(0L);
			Debug.LogWarning("malformed save: " + saveString);
			return;
		}
		PlayerPrefs.SetString("SaveGame" + currentSave, saveString);
		PlayerPrefs.SetInt("NumSaves", saveNum);
		if (writeToDisk)
		{
			PlayerPrefs.Save();
		}
	}

	private void Update()
	{
		if (willPlayAnimation)
		{
			pc.PlayOpeningAnimation();
			willPlayAnimation = false;
			pc.loadFinished = true;
			cc.loadFinished = true;
		}
		frame++;
		if (frame > 60 && Time.timeScale > 0f)
		{
			frame = 0;
			savesSinceWrite++;
			if (savesSinceWrite > savesPerWrite)
			{
				SaveGameNow(writeToDisk: true);
				savesSinceWrite = 0;
			}
			else
			{
				SaveGameNow(writeToDisk: false);
			}
		}
		if (Application.isEditor)
		{
			if (Input.GetKeyDown(KeyCode.L))
			{
				LoadNewestSave();
			}
			if (Input.GetKeyDown(KeyCode.R))
			{
				ResetPlayerButNotDialogue();
			}
			if (Input.GetKeyDown(KeyCode.Minus))
			{
				Debug.Log("Deleting old save");
				PlayerPrefs.DeleteKey("SaveGame0");
				PlayerPrefs.DeleteKey("SaveGame1");
			}
		}
	}

	public SaveState Save()
	{
		SaveState saveState = new SaveState();
		saveState.hingeVel = hinge.jointSpeed;
		saveState.hingePos = hinge.jointAngle;
		saveState.sliderVel = slider.jointSpeed;
		saveState.sliderPos = slider.jointTranslation;
		saveState.playerPos = playerTransform.position;
		saveState.playerRot = playerTransform.rotation;
		Rigidbody2D[] componentsInChildren = playerTransform.GetComponentsInChildren<Rigidbody2D>();
		saveState.rbLinearVelocities = new Vector2[componentsInChildren.Length];
		saveState.rbAngularVelocities = new float[componentsInChildren.Length];
		saveState.rbPositions = new Vector2[componentsInChildren.Length];
		saveState.rbAngles = new float[componentsInChildren.Length];
		for (int i = 0; i < componentsInChildren.Length; i++)
		{
			saveState.rbLinearVelocities[i] = componentsInChildren[i].velocity;
			saveState.rbAngularVelocities[i] = componentsInChildren[i].angularVelocity;
			saveState.rbPositions[i] = componentsInChildren[i].position;
			saveState.rbAngles[i] = componentsInChildren[i].rotation;
		}
		saveNum++;
		saveState.saveNum = saveNum;
		saveState.camPos = Camera.main.transform.position;
		tempByteArray = narrator.getKeyDialogDoneList();
		if (tempByteArray != null)
		{
			saveState.keyDialogDone = Convert.ToBase64String(tempByteArray);
		}
		else
		{
			saveState.keyDialogDone = Convert.ToBase64String(new byte[narrator.KeyDialog.Count]);
		}
		tempByteArray = narrator.getObservationDialogDoneList();
		if (tempByteArray != null)
		{
			saveState.observationDialogDone = Convert.ToBase64String(tempByteArray);
		}
		else
		{
			saveState.observationDialogDone = Convert.ToBase64String(new byte[narrator.Observations2.Count]);
		}
		tempByteArray = narrator.getCondolenceDialogDoneList();
		if (tempByteArray != null)
		{
			saveState.condolenceDialogDone = Convert.ToBase64String(tempByteArray);
		}
		else
		{
			saveState.condolenceDialogDone = Convert.ToBase64String(new byte[narrator.Condolences2.Count]);
		}
		saveState.timePlayed = narrator.timePlayedThisGame;
		saveState.speedrun = narrator.speedrun;
		saveState.version = Application.version;
		saveState.sidewaysEnabled = SettingsManager.sideWay;
		saveState.sidewaysAngle = SettingsManager.sideWayDegrees;
		return saveState;
	}

	public bool LoadNewestSave()
	{
		pc.loadedFromSave = true;
		string text = PlayerPrefs.GetString("SaveGame0");
		string text2 = PlayerPrefs.GetString("SaveGame1");
		SaveState saveState = null;
		SaveState saveState2 = null;
		bool flag = true;
		bool flag2 = true;
		if (text.Length > 0)
		{
			using TextReader textReader = new StringReader(text);
			if (textReader.Peek() != 60)
			{
				textReader.Read();
			}
			try
			{
				saveState = (SaveState)serializer.Deserialize(textReader);
			}
			catch (InvalidOperationException ex)
			{
				Debug.LogWarning("failed to load save position 1");
				Debug.LogWarning(ex.Message);
				Debug.LogWarning(ex.StackTrace);
				Debug.LogWarning(textReader);
				flag = false;
			}
		}
		else
		{
			flag = false;
		}
		if (text2.Length > 0)
		{
			using TextReader textReader2 = new StringReader(text2);
			if (textReader2.Peek() != 60)
			{
				textReader2.Read();
			}
			try
			{
				saveState2 = (SaveState)serializer.Deserialize(textReader2);
			}
			catch (InvalidOperationException ex2)
			{
				Debug.LogWarning("failed to load save position 2");
				Debug.LogWarning(ex2.Message);
				Debug.LogWarning(ex2.StackTrace);
				flag2 = false;
			}
		}
		else
		{
			flag2 = false;
		}
		Debug.Log("Save loaded at time: " + DateTime.UtcNow.ToString());
		if (flag && (double)float.Parse(saveState.version, CultureInfo.InvariantCulture) < 1.2)
		{
			return false;
		}
		if (flag2 && (double)float.Parse(saveState2.version, CultureInfo.InvariantCulture) < 1.2)
		{
			return false;
		}
		if (flag && flag2)
		{
			if (saveState.saveNum > saveState2.saveNum)
			{
				Load(saveState);
			}
			else
			{
				Load(saveState2);
			}
		}
		else if (flag2)
		{
			Debug.LogWarning("loading save 2");
			Load(saveState2);
			saveNum = saveState2.saveNum;
		}
		else
		{
			if (!flag)
			{
				Debug.LogWarning("nothing to load");
				return false;
			}
			Debug.LogWarning("loading save 1 since 2 was not present");
			Load(saveState);
		}
		return true;
	}

	public void Load(SaveState loadedSave)
	{
		pc.PauseInput(0.5f);
		Rigidbody2D[] componentsInChildren = playerTransform.GetComponentsInChildren<Rigidbody2D>();
		if (loadedSave.rbPositions.Length == componentsInChildren.Length)
		{
			Rigidbody2D[] array = componentsInChildren;
			for (int i = 0; i < array.Length; i++)
			{
				_ = array[i];
			}
			spine1.localScale = Vector3.one;
			spine2.localScale = Vector3.one;
			Physics2D.simulationMode = SimulationMode2D.Script;
			playerTransform.gameObject.SetActive(value: false);
			playerTransform.position = loadedSave.playerPos;
			playerTransform.rotation = loadedSave.playerRot;
			playerTransform.gameObject.SetActive(value: true);
			Physics2D.Simulate(Time.fixedDeltaTime * 0.01f);
			for (int j = 0; j < componentsInChildren.Length; j++)
			{
				componentsInChildren[j].position = loadedSave.rbPositions[j];
				componentsInChildren[j].rotation = loadedSave.rbAngles[j];
				componentsInChildren[j].velocity = loadedSave.rbLinearVelocities[j];
				componentsInChildren[j].angularVelocity = loadedSave.rbAngularVelocities[j];
			}
			Physics2D.Simulate(Time.fixedDeltaTime * 0.01f);
			for (int k = 0; k < componentsInChildren.Length; k++)
			{
			}
			cc.Teleport(playerTransform.position);
			for (int l = 0; l < 50; l++)
			{
				cc.FixedUpdate();
			}
			narrator.setDialogDoneLists(Convert.FromBase64String(loadedSave.keyDialogDone), Convert.FromBase64String(loadedSave.observationDialogDone), Convert.FromBase64String(loadedSave.condolenceDialogDone));
			narrator.speedrun = loadedSave.speedrun;
			Rigidbody2D[] array2 = componentsInChildren;
			for (int m = 0; m < array2.Length; m++)
			{
				array2[m].WakeUp();
			}
			cursor.position = hammer.position;
			narrator.timePlayedThisGame = loadedSave.timePlayed;
			pc.loadFinished = true;
			cc.loadFinished = true;
			pc.StartAnimator();
			Physics2D.simulationMode = SimulationMode2D.FixedUpdate;
			slider.motor = stillSliderMotor;
			hinge.motor = stillHingeMotor;
			hubJoint.motor = stillHubMotor;
			if (loadedSave.sidewaysEnabled && !SettingsManager.sideWay)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, 0f - loadedSave.sidewaysAngle));
			}
			else if (loadedSave.sidewaysEnabled && SettingsManager.sideWay && loadedSave.sidewaysAngle != SettingsManager.sideWayDegrees)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, 0f - loadedSave.sidewaysAngle));
				playerTransform.Rotate(new Vector3(0f, 0f, SettingsManager.sideWayDegrees));
			}
			else if (!loadedSave.sidewaysEnabled && SettingsManager.sideWay)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, SettingsManager.sideWayDegrees));
			}
		}
	}

	public void LoadTeleport(SaveState loadedSave)
	{
		Rigidbody2D[] componentsInChildren = playerTransform.GetComponentsInChildren<Rigidbody2D>();
		if (loadedSave.rbPositions.Length == componentsInChildren.Length)
		{
			Rigidbody2D[] array = componentsInChildren;
			for (int i = 0; i < array.Length; i++)
			{
				_ = array[i];
			}
			spine1.localScale = Vector3.one;
			spine2.localScale = Vector3.one;
			Physics2D.simulationMode = SimulationMode2D.Script;
			playerTransform.position = loadedSave.playerPos;
			playerTransform.rotation = loadedSave.playerRot;
			Physics2D.Simulate(Time.fixedDeltaTime * 0.01f);
			for (int j = 0; j < componentsInChildren.Length; j++)
			{
				componentsInChildren[j].position = loadedSave.rbPositions[j];
				componentsInChildren[j].rotation = loadedSave.rbAngles[j];
				componentsInChildren[j].velocity = loadedSave.rbLinearVelocities[j];
				componentsInChildren[j].angularVelocity = loadedSave.rbAngularVelocities[j];
			}
			Physics2D.Simulate(Time.fixedDeltaTime * 0.01f);
			for (int k = 0; k < componentsInChildren.Length; k++)
			{
			}
			cc.Teleport(playerTransform.position);
			for (int l = 0; l < 50; l++)
			{
				cc.FixedUpdate();
			}
			narrator.setDialogDoneLists(Convert.FromBase64String(loadedSave.keyDialogDone), Convert.FromBase64String(loadedSave.observationDialogDone), Convert.FromBase64String(loadedSave.condolenceDialogDone));
			narrator.speedrun = loadedSave.speedrun;
			Rigidbody2D[] array2 = componentsInChildren;
			for (int m = 0; m < array2.Length; m++)
			{
				array2[m].WakeUp();
			}
			cursor.position = hammer.position;
			narrator.timePlayedThisGame = loadedSave.timePlayed;
			pc.loadFinished = true;
			cc.loadFinished = true;
			pc.StartAnimator();
			Physics2D.simulationMode = SimulationMode2D.FixedUpdate;
			slider.motor = stillSliderMotor;
			hinge.motor = stillHingeMotor;
			hubJoint.motor = stillHubMotor;
			if (loadedSave.sidewaysEnabled && !SettingsManager.sideWay)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, 0f - loadedSave.sidewaysAngle));
			}
			else if (loadedSave.sidewaysEnabled && SettingsManager.sideWay && loadedSave.sidewaysAngle != SettingsManager.sideWayDegrees)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, 0f - loadedSave.sidewaysAngle));
				playerTransform.Rotate(new Vector3(0f, 0f, SettingsManager.sideWayDegrees));
			}
			else if (!loadedSave.sidewaysEnabled && SettingsManager.sideWay)
			{
				playerTransform.Rotate(new Vector3(0f, 0f, SettingsManager.sideWayDegrees));
			}
		}
	}

	public void ResetPlayer(Vector3 PlayerPos, bool Anim = false)
	{
		Camera.main.SendMessage("FadeIn");
		Load(new SaveState
		{
			hingePos = -1109.8397f,
			hingeVel = 0f,
			sliderPos = -0.7706918f,
			sliderVel = 0f,
			camPos = new Vector3(-42.46717f, -1.342597f, -20f),
			playerPos = PlayerPos,
			playerRot = Quaternion.Euler(0f, 0f, 359.9106f),
			rbLinearVelocities = new Vector2[6]
			{
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero,
				Vector2.zero
			},
			rbAngularVelocities = new float[6],
			rbPositions = new Vector2[6]
			{
				new Vector2(-44.292595f, -2.4218144f),
				new Vector2(-44.292595f, -1.8218141f),
				new Vector2(-44.292595f, -1.8218148f),
				new Vector2(-44.39062f, -1.7534542f),
				new Vector2(-43.430946f, -2.4262254f),
				new Vector2(-42.546608f, -3.046185f)
			},
			rbAngles = new float[6] { -0.08937922f, 0f, -34.891838f, 145.10817f, 144.96793f, 144.96788f },
			saveNum = 1,
			version = Application.version,
			keyDialogDone = Convert.ToBase64String(narrator.getKeyDialogDoneList()),
			observationDialogDone = Convert.ToBase64String(narrator.getObservationDialogDoneList()),
			condolenceDialogDone = Convert.ToBase64String(narrator.getCondolenceDialogDoneList())
		});
		willPlayAnimation = Anim;
	}
}
