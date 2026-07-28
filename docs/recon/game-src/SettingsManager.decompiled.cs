using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using Collection;
using GOILevelImporter;
using GOILevelImporter.Menu;
using I2.Loc;
using LetterboxCamera;
using TMPro;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class SettingsManager : MonoBehaviour
{
	public GameObject menu;

	public TMP_Dropdown resolutionDropdown;

	private int currentResolutionIndex;

	public TextMeshProUGUI currentQualityText;

	public Button currentQualityButton;

	public Button currentQualityIncrementButton;

	public Button currentQualityDecrementButton;

	public Toggle cursorToggle;

	public Toggle trackpadToggle;

	public Toggle subtitleToggle;

	public Toggle fullscreenToggle;

	public Toggle motionBlurToggle;

	public Toggle vsyncToggle;

	public Button applyResolutionButton;

	public Slider mouseSensitivitySlider;

	public Slider SFXVolumeSlider;

	public Slider MusicVolumeSlider;

	public Slider VOVolumeSlider;

	public GameObject player;

	public GameObject cursor;

	public GameObject narrator;

	public RestartOnContact underwaterDetector;

	public GameObject menuMobile;

	public Toggle subtitleToggleMobile;

	public Slider mouseSensitivitySliderMobile;

	public Slider SFXVolumeSliderMobile;

	public Slider MusicVolumeSliderMobile;

	public Slider VOVolumeSliderMobile;

	public AudioMixer mixer;

	private float mouseSensitivity;

	public ForceCameraRatio ratioFitter;

	public PostProcessProfile bgProfile;

	public PostProcessProfile bgProfile_low;

	public PostProcessProfile fgProfile;

	public PostProcessProfile fgProfile_low;

	public PostProcessProfile fgProfile_lowest;

	public Camera fgCam;

	public Camera bgCam;

	public bool canMenu;

	private Resolution currentRes;

	private Resolution newRes;

	private int currentLanguageNum;

	public Toggle[] languageToggles;

	public Material potMat;

	private string[] qualityNames;

	private static double bodyMultiplier;

	private static double hammerMultiplier;

	private GUIStyle _sliderBackgroundStyle;

	private GUIStyle _sliderThumbStyle;

	private Texture2D _whitePixel;

	private Texture2D _blackPixel;

	private static double gravityX;

	private static double gravityY;

	private static string build;

	public static int category;

	private static string[] categoryNames;

	private static Vector2[] mapPositions;

	private static int categoryCount;

	private static int categorySelect;

	private static string[] teleportNames;

	private static int teleportSelect;

	private static int teleportCount;

	private float timeReset;

	private static bool showTimer;

	private float updateTimer;

	private float upTimer;

	private float leftTimer;

	private float rightTimer;

	private float downTimer;

	private float teleportSpeed;

	private GUIStyle _sliderThumbStyleSelected;

	private Texture2D _greenPixel;

	private int selectedSlider;

	public static double cameraDistance;

	public static double potSlidingFriction;

	public static double potStaticFriction;

	public static double potSlidingBounciness;

	public static double potStaticBounciness;

	public static double hammerSlidingFriction;

	public static double hammerStaticFriction;

	public static double hammerSlidingBounciness;

	public static double hammerStaticBounciness;

	private static int map;

	private static int mapSelect;

	private static int mapCount;

	private List<string> objectDetails;

	private string mapDebugText;

	private List<string> clipboardText;

	private bool runChanged;

	private static ModPackManager modPackManager;

	private static Mod[] modObjects;

	private static int modSelect;

	private static int modSelectOption;

	private static int modCount;

	private static Map[] mapObjects;

	public static bool debugGUIEnabled;

	public static double cursorRange;

	private bool changelogLock;

	private bool showChangelog;

	private static Rect updateButtonRect;

	public static double potColorR;

	public static double potColorG;

	public static double potColorB;

	private float timeModReset;

	public static double potGoldness;

	private static int timerSelect;

	private static int timerSelectOption;

	private static string[] optionsNames;

	private static int optionsSelect;

	private static bool modpackEnabled;

	private static bool teleportEnabled;

	public static bool sideWay;

	public static bool reachedSpace;

	public static float sideWayDegrees;

	public static Timer timer;

	private static UpdateManager updateManager;

	public static bool fastStart;

	public static float fastStartTime;

	private static bool modpackLoad;

	private static string[] buildNames;

	private static int buildType;

	public ModpackandLevelloaderUpdater modpackandLevelloaderUpdater;

	private static bool UpdateavailabletoLevelModpack;

	private static string LevelModpackCurrentBuild;

	private static string LevelModpackCloudbuild;

	private bool showChangelogForModpackandLevel;

	private static Rect updateButtonRectForModpackandLevel;

	private bool ModpackandlevelstartedDownload;

	public static bool firstrun;

	public static double spaceGravityX;

	public static double spaceGravityY;

	private static bool debColBackT;

	public static float Strength;

	public static bool useVolCloudOnWorst;

	public static bool UltraCloud;

	public static SettingsManager settingsManagerInstance;

	public static GameObject playerInstance;

	public bool debugGUI { get; set; }

	public GameObject hub { get; set; }

	public bool mapDebug { get; set; }

	public bool showMenu { get; set; }

	public int debugMenuCounter { get; set; }

	public int debugTimerCounter { get; set; }

	public float debugNotifyTime { get; set; }

	public string debugNotifyMessage { get; set; }

	public static bool DebugCollection
	{
		get
		{
			return debColBackT;
		}
		set
		{
			if (timer != null)
			{
				timer.enabled = !(SceneManager.GetActiveScene().name == "Mian") && value;
			}
			debColBackT = value;
		}
	}

	public void SetLanguage(int newLang)
	{
		List<string> allLanguages = LocalizationManager.GetAllLanguages();
		if (LocalizationManager.HasLanguage(allLanguages[newLang]))
		{
			LocalizationManager.CurrentLanguage = allLanguages[newLang];
			Debug.Log("setting language to: " + allLanguages[newLang]);
		}
		else
		{
			Debug.Log("couldn't set language");
		}
	}

	public void OnLanguageChanged(int newLanguage)
	{
		if (newLanguage != currentLanguageNum)
		{
			qualityNames[0] = ScriptLocalization.QUALITY_WORST;
			qualityNames[1] = ScriptLocalization.QUALITY_BAD;
			qualityNames[2] = ScriptLocalization.QUALITY_MEDIOCRE;
			qualityNames[3] = ScriptLocalization.QUALITY_GOOD;
			qualityNames[4] = ScriptLocalization.QUALITY_GREAT;
			qualityNames[5] = ScriptLocalization.QUALITY_EXTREME;
			currentQualityText.text = qualityNames[QualitySettings.GetQualityLevel()];
			currentLanguageNum = newLanguage;
			PlayerPrefs.SetInt("Language", newLanguage);
			PlayerPrefs.Save();
			if (narrator != null)
			{
				narrator.SendMessage("SetLanguage", newLanguage);
			}
		}
	}

	private void Awake()
	{
		if (!(ratioFitter != null))
		{
			return;
		}
		Vector2 ratio;
		if (Screen.width >= Screen.height)
		{
			ratio = new Vector2((float)Screen.width / (float)Screen.height, 1f);
		}
		else
		{
			ratio = new Vector2(Screen.width, Screen.height);
			if (ratio.x / ratio.y >= 1.7f)
			{
				ratio.x = 16f;
				ratio.y = 9f;
			}
			else
			{
				ratio.x = 16f;
				ratio.y = 10f;
			}
		}
		ratioFitter.ratio = ratio;
	}

	private void Start()
	{
		playerInstance = player;
		settingsManagerInstance = this;
		try
		{
			SettingsManager[] array = UnityEngine.Object.FindObjectsOfType<SettingsManager>(includeInactive: true);
			if (array.Length > 1)
			{
				for (int i = 0; i < array.Length - 1; i++)
				{
					MonoBehaviour.print("Destroying " + array[i].name);
					UnityEngine.Object.DestroyImmediate(array[i].gameObject);
				}
			}
		}
		catch (Exception)
		{
		}
		MonoBehaviour.print(UnityEngine.Object.FindObjectsOfType<SettingsManager>(includeInactive: true).Length);
		int a = PlayerPrefs.GetInt("NumWins");
		PlayerPrefs.SetInt("StoredStatsSinceLastPlay", 0);
		if (Application.isEditor)
		{
			a = 0;
		}
		if (SceneManager.GetActiveScene().name == "Mian" && (bool)potMat)
		{
			float num = (float)Mathf.Min(a, 50) / 50f;
			num *= num;
			potMat.SetFloat("_Goldness", num);
		}
		if (SceneManager.GetActiveScene().name == "Mian")
		{
			menu.SetActive(value: false);
		}
		else
		{
			foreach (Transform item in menu.transform)
			{
				item.gameObject.SetActive(value: true);
			}
		}
		PlayerPrefs.SetInt("NativeWidth", Screen.currentResolution.width);
		PlayerPrefs.SetInt("NativeHeight", Screen.currentResolution.height);
		PlayerPrefs.SetInt("NativeRefresh", Screen.currentResolution.refreshRate);
		canMenu = true;
		Debug.Log("detected system language as :" + Application.systemLanguage);
		currentLanguageNum = -1;
		int num2 = PlayerPrefs.GetInt("Language", -1);
		if (num2 < 0)
		{
			switch (Application.systemLanguage)
			{
			case SystemLanguage.Chinese:
				num2 = 3;
				break;
			case SystemLanguage.English:
				Debug.Log("successfully detected english");
				num2 = 0;
				break;
			case SystemLanguage.Japanese:
				num2 = 2;
				Debug.Log("Detected language as Japanese, weirdly");
				break;
			case SystemLanguage.Korean:
				num2 = 4;
				break;
			case SystemLanguage.Russian:
				num2 = 1;
				break;
			case SystemLanguage.ChineseSimplified:
				num2 = 3;
				break;
			case SystemLanguage.ChineseTraditional:
				num2 = 3;
				break;
			default:
				num2 = 0;
				break;
			}
		}
		SetLanguage(num2);
		OnLanguageChanged(num2);
		if (languageToggles[0] != null)
		{
			for (int j = 0; j < languageToggles.Length; j++)
			{
				if (j != num2)
				{
					languageToggles[j].isOn = false;
				}
			}
			languageToggles[num2].isOn = true;
		}
		if (motionBlurToggle != null)
		{
			if (PlayerPrefs.HasKey("MotionBlur"))
			{
				motionBlurToggle.isOn = PlayerPrefs.GetInt("MotionBlur") == 1;
				ToggleMotionBlur(motionBlurToggle.isOn);
			}
			else
			{
				PlayerPrefs.SetInt("MotionBlur", 1);
				cursorToggle.isOn = true;
				ToggleMotionBlur(motionBlurToggle.isOn);
			}
			if (PlayerPrefs.HasKey("CursorOn"))
			{
				cursorToggle.isOn = PlayerPrefs.GetInt("CursorOn") == 1;
				ToggleCursor();
			}
			else
			{
				PlayerPrefs.SetInt("CursorOn", 1);
				cursorToggle.isOn = true;
				ToggleCursor();
			}
			if (PlayerPrefs.HasKey("Trackpad"))
			{
				bool isOn = PlayerPrefs.GetInt("Trackpad") == 1;
				trackpadToggle.isOn = isOn;
			}
			else
			{
				PlayerPrefs.SetInt("Trackpad", 0);
				trackpadToggle.isOn = false;
			}
			if (PlayerPrefs.HasKey("MouseSensitivity"))
			{
				mouseSensitivity = PlayerPrefs.GetFloat("MouseSensitivity");
				mouseSensitivity = Mathf.Clamp(mouseSensitivity, 0.1f, 2.4f);
				SetMouseSensitivity(mouseSensitivity);
				mouseSensitivitySlider.value = mouseSensitivity;
			}
			else
			{
				mouseSensitivity = 1f;
				if (trackpadToggle != null && !trackpadToggle.isOn)
				{
					mouseSensitivity = 1.5f;
				}
				PlayerPrefs.SetFloat("MouseSensitivity", mouseSensitivity);
				SetMouseSensitivity(mouseSensitivity);
				mouseSensitivitySlider.value = mouseSensitivity;
			}
			if (PlayerPrefs.HasKey("SubtitlesOn"))
			{
				subtitleToggle.isOn = PlayerPrefs.GetInt("SubtitlesOn") == 1;
				ToggleSubtitles();
			}
			else
			{
				PlayerPrefs.SetInt("SubtitlesOn", 1);
				subtitleToggle.isOn = true;
				ToggleSubtitles();
			}
			if (PlayerPrefs.HasKey("SFXVolume"))
			{
				mixer.SetFloat("SFXVol", PlayerPrefs.GetFloat("SFXVolume"));
				mixer.SetFloat("AmbienceVol", PlayerPrefs.GetFloat("SFXVolume"));
				SFXVolumeSlider.value = PlayerPrefs.GetFloat("SFXVolume");
			}
			else
			{
				PlayerPrefs.SetFloat("SFXVolume", SFXVolumeSlider.value);
			}
			if (PlayerPrefs.HasKey("MusicVolume"))
			{
				mixer.SetFloat("MusicVol", PlayerPrefs.GetFloat("MusicVolume") * 0.9f);
				MusicVolumeSlider.value = PlayerPrefs.GetFloat("MusicVolume");
			}
			else
			{
				PlayerPrefs.SetFloat("MusicVolume", MusicVolumeSlider.value);
			}
			if (PlayerPrefs.HasKey("VoiceVolume"))
			{
				mixer.SetFloat("VoiceVol", PlayerPrefs.GetFloat("VoiceVolume") * 0.8f);
				VOVolumeSlider.value = PlayerPrefs.GetFloat("VoiceVolume");
			}
			else
			{
				PlayerPrefs.SetFloat("VoiceVolume", VOVolumeSlider.value);
			}
			if (resolutionDropdown != null)
			{
				LoadResolution();
			}
			if (PlayerPrefs.HasKey("Quality"))
			{
				QualitySettings.SetQualityLevel(PlayerPrefs.GetInt("Quality"));
				currentQualityText.text = qualityNames[PlayerPrefs.GetInt("Quality")];
				SetFogQuality[] array2 = UnityEngine.Object.FindObjectsOfType<SetFogQuality>();
				for (int k = 0; k < array2.Length; k++)
				{
					array2[k].SetQuality(PlayerPrefs.GetInt("Quality"));
				}
				SetPostFXQuality(PlayerPrefs.GetInt("Quality"));
			}
			else
			{
				QualitySettings.SetQualityLevel(4);
				PlayerPrefs.SetInt("Quality", 4);
				currentQualityText.text = qualityNames[4];
				SetPostFXQuality(4);
			}
			if (PlayerPrefs.HasKey("Vsync"))
			{
				QualitySettings.vSyncCount = PlayerPrefs.GetInt("Vsync");
			}
			if (SceneManager.GetActiveScene().name == "Mian")
			{
				menu.SetActive(value: false);
			}
			else
			{
				foreach (Transform item2 in menu.transform)
				{
					item2.gameObject.SetActive(value: false);
				}
			}
			PlayerPrefs.Save();
		}
		_whitePixel = new Texture2D(1, 1, TextureFormat.ARGB32, mipChain: false);
		_whitePixel.SetPixel(0, 0, Color.white);
		_whitePixel.Apply();
		_blackPixel = new Texture2D(1, 1, TextureFormat.ARGB32, mipChain: false);
		_blackPixel.SetPixel(0, 0, Color.black);
		_blackPixel.Apply();
		_greenPixel = new Texture2D(1, 1, TextureFormat.ARGB32, mipChain: false);
		_greenPixel.SetPixel(0, 0, Color.green);
		_greenPixel.Apply();
		_sliderBackgroundStyle = new GUIStyle();
		_sliderBackgroundStyle.padding = new RectOffset(0, 0, 0, 0);
		_sliderBackgroundStyle.normal.background = _whitePixel;
		_sliderBackgroundStyle.hover.background = _whitePixel;
		_sliderBackgroundStyle.active.background = _whitePixel;
		_sliderBackgroundStyle.focused.background = _whitePixel;
		_sliderThumbStyle = new GUIStyle();
		_sliderThumbStyle.stretchHeight = true;
		_sliderThumbStyle.fixedWidth = 20f;
		_sliderThumbStyle.normal.background = _blackPixel;
		_sliderThumbStyle.hover.background = _blackPixel;
		_sliderThumbStyle.active.background = _blackPixel;
		_sliderThumbStyle.focused.background = _blackPixel;
		_sliderThumbStyleSelected = new GUIStyle();
		_sliderThumbStyleSelected.stretchHeight = true;
		_sliderThumbStyleSelected.fixedWidth = 20f;
		_sliderThumbStyleSelected.normal.background = _greenPixel;
		_sliderThumbStyleSelected.hover.background = _greenPixel;
		_sliderThumbStyleSelected.active.background = _greenPixel;
		_sliderThumbStyleSelected.focused.background = _greenPixel;
		debugGUI = false;
		showMenu = false;
		timeReset = 0f;
		reachedSpace = false;
		if (UnityEngine.Object.FindObjectOfType<Narrator>() != null)
		{
			timeReset = UnityEngine.Object.FindObjectOfType<Narrator>().timePlayedThisGame * -1f;
		}
		updateTimer = 0f;
		timeModReset = 0f;
		upTimer = 0.01f;
		leftTimer = 0.01f;
		rightTimer = 0.01f;
		downTimer = 0.01f;
		selectedSlider = -1;
		mapDebug = false;
		mapDebugText = "";
		changelogLock = false;
		showChangelog = false;
		showChangelogForModpackandLevel = false;
		runChanged = false;
		ModpackandlevelstartedDownload = false;
		debugTimerCounter = 0;
		debugNotifyTime = 0f;
		debugNotifyMessage = "";
		objectDetails = new List<string>();
		List<string> list = new List<string>();
		if (!modpackEnabled)
		{
			category = 1;
		}
		if (SceneManager.GetActiveScene().name == "Mian")
		{
			setCategory(-1);
			for (int l = 0; l < modObjects.Length; l++)
			{
				if (modObjects[l].enabled)
				{
					modObjects[l].Load();
					if (modObjects[l].enableSplits)
					{
						list.Add((modObjects[l].options.Count > 0) ? (modObjects[l].name + "[" + modObjects[l].options[modObjects[l].option] + "]") : modObjects[l].name);
					}
				}
			}
			list.Sort();
		}
		else if (timer.changed || timer.pb)
		{
			timer.SaveRun();
		}
		if (!Base.isDefault)
		{
			map = 8;
		}
		else if (map == 8)
		{
			map = 0;
		}
		SetMap();
		if (SceneManager.GetActiveScene().name == "Mian" || timer.run == null)
		{
			timer.LoadRun(mapObjects[map], categoryNames[category], list);
			if (timer.debug)
			{
				timer.drawSplits();
			}
		}
	}

	private void Update()
	{
		if (SceneManager.GetActiveScene().name == "Mian" && (bool)player && !menu.activeSelf && !showMenu)
		{
			for (int i = 0; i < modObjects.Length; i++)
			{
				try
				{
					if (modObjects[i].enabled)
					{
						StartCoroutine(modObjects[i].Update(Time.deltaTime, player));
					}
				}
				catch
				{
				}
			}
		}
		updateTimer = Time.realtimeSinceStartup;
		if (playerInstance != player)
		{
			playerInstance = player;
		}
		if (Input.GetKeyDown(KeyCode.S) && Input.GetKey(KeyCode.LeftShift) && timer.optionsSelect[0] > 0)
		{
			timer.optionsSelect[5] = ((timer.optionsSelect[5] != 1) ? 1 : 0);
			PlayerPrefs.SetInt(timer.optionsTitle[5].Trim(), timer.optionsSelect[5]);
			PlayerPrefs.Save();
		}
		if (!(SceneManager.GetActiveScene().name == "Mian"))
		{
			showMenu = false;
			if (timer.enabled && (timer.pb || timer.changed))
			{
				timer.SaveRun();
			}
			return;
		}
		if (debugNotifyTime > Time.deltaTime)
		{
			debugNotifyTime -= Time.deltaTime;
		}
		else if (debugNotifyTime != 0f)
		{
			debugNotifyTime = 0f;
		}
		if (Input.GetKeyDown(KeyCode.Escape) && showMenu && SceneManager.GetActiveScene().name == "Mian")
		{
			ToggleDebugMenu();
		}
		else if (Time.timeSinceLevelLoad > 1.5f && Input.GetKeyDown(KeyCode.Escape) && (SceneManager.GetActiveScene().name == "Mian" || LevelLoader.Playing))
		{
			showMenu = false;
			ToggleMenu();
		}
		if (Input.GetKey(KeyCode.LeftShift))
		{
			teleportSpeed = 0.2f;
		}
		else
		{
			teleportSpeed = 0.1f;
		}
		if (!hub && (bool)player)
		{
			hub = player.transform.Find("Hub").gameObject;
		}
		if (!Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl) && !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt))
		{
			if (Input.GetKey(KeyCode.P))
			{
				modPackManager.ResetProps();
				runChanged = true;
			}
			if (Input.GetKeyDown(KeyCode.Mouse1) && showMenu)
			{
				runChanged = true;
				Vector3 vector = Camera.main.ScreenToWorldPoint(new Vector3(Input.mousePosition.x, Input.mousePosition.y, 0f));
				Collider2D[] array = Physics2D.OverlapCircleAll(new Vector2(vector.x, vector.y), 0.1f);
				objectDetails = new List<string>();
				clipboardText = new List<string>();
				for (int j = 0; j < array.Length; j++)
				{
					GetChilds(array[j].gameObject);
					string text;
					try
					{
						text = array[j].gameObject.GetComponent<MeshRenderer>().ToString();
					}
					catch
					{
						text = "None";
					}
					string item = array[j].gameObject.name + " [Pos: " + array[j].transform.localPosition.ToString() + array[j].transform.position.ToString() + "] [Layer: " + array[j].gameObject.layer + "] [Static: " + array[j].gameObject.isStatic.ToString() + "] [Mesh: " + text + "] [Parent: " + array[j].gameObject.transform.parent.name + "]";
					objectDetails.Add(item);
					clipboardText.Add(item);
					string text2 = array[j].gameObject.transform.parent.name;
					while (true)
					{
						try
						{
							GameObject gameObject = GameObject.Find(text2);
							if (gameObject != null)
							{
								item = gameObject.name + " [Pos: " + gameObject.transform.localPosition.ToString() + gameObject.transform.position.ToString() + "] [Layer: " + gameObject.layer + "] [Static: " + gameObject.isStatic.ToString() + "] [Parent: " + (gameObject.transform.parent ? gameObject.transform.parent.name : "None") + "]";
								objectDetails.Add(item);
								clipboardText.Add(item);
								if ((bool)gameObject.transform.parent)
								{
									text2 = gameObject.transform.parent.name;
									continue;
								}
							}
						}
						catch (Exception ex)
						{
							objectDetails.Add(ex.ToString());
						}
						break;
					}
					if (Input.GetKey(KeyCode.Delete))
					{
						UnityEngine.Object.Destroy(array[j].gameObject);
					}
				}
				if (Input.GetKey(KeyCode.Insert))
				{
					string text3 = "";
					for (int k = 0; k < clipboardText.Count; k++)
					{
						text3 = text3 + "Object " + k + ": " + clipboardText[k] + "\n";
					}
					modPackManager.CopyToClipboard(text3);
				}
			}
			if (teleportEnabled)
			{
				if ((Input.GetKey(KeyCode.Keypad1) || Input.GetKey(KeyCode.Alpha1)) && TeleportMap(mapObjects[map], 1))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list = new List<string>();
					for (int l = 0; l < modObjects.Length; l++)
					{
						if (modObjects[l].enabled && modObjects[l].enableSplits)
						{
							list.Add((modObjects[l].options.Count > 0) ? (modObjects[l].name + "[" + modObjects[l].options[modObjects[l].option] + "]") : modObjects[l].name);
						}
					}
					list.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list);
				}
				if ((Input.GetKey(KeyCode.Keypad2) || Input.GetKey(KeyCode.Alpha2)) && TeleportMap(mapObjects[map], 2))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list2 = new List<string>();
					for (int m = 0; m < modObjects.Length; m++)
					{
						if (modObjects[m].enabled && modObjects[m].enableSplits)
						{
							list2.Add((modObjects[m].options.Count > 0) ? (modObjects[m].name + "[" + modObjects[m].options[modObjects[m].option] + "]") : modObjects[m].name);
						}
					}
					list2.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list2);
				}
				if ((Input.GetKey(KeyCode.Keypad3) || Input.GetKey(KeyCode.Alpha3)) && TeleportMap(mapObjects[map], 3))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list3 = new List<string>();
					for (int n = 0; n < modObjects.Length; n++)
					{
						if (modObjects[n].enabled && modObjects[n].enableSplits)
						{
							list3.Add((modObjects[n].options.Count > 0) ? (modObjects[n].name + "[" + modObjects[n].options[modObjects[n].option] + "]") : modObjects[n].name);
						}
					}
					list3.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list3);
				}
				if ((Input.GetKey(KeyCode.Keypad4) || Input.GetKey(KeyCode.Alpha4)) && TeleportMap(mapObjects[map], 4))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list4 = new List<string>();
					for (int num = 0; num < modObjects.Length; num++)
					{
						if (modObjects[num].enabled && modObjects[num].enableSplits)
						{
							list4.Add((modObjects[num].options.Count > 0) ? (modObjects[num].name + "[" + modObjects[num].options[modObjects[num].option] + "]") : modObjects[num].name);
						}
					}
					list4.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list4);
				}
				if ((Input.GetKey(KeyCode.Keypad5) || Input.GetKey(KeyCode.Alpha5)) && TeleportMap(mapObjects[map], 5))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list5 = new List<string>();
					for (int num2 = 0; num2 < modObjects.Length; num2++)
					{
						if (modObjects[num2].enabled && modObjects[num2].enableSplits)
						{
							list5.Add((modObjects[num2].options.Count > 0) ? (modObjects[num2].name + "[" + modObjects[num2].options[modObjects[num2].option] + "]") : modObjects[num2].name);
						}
					}
					list5.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list5);
				}
				if ((Input.GetKey(KeyCode.Keypad6) || Input.GetKey(KeyCode.Alpha6)) && TeleportMap(mapObjects[map], 6))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list6 = new List<string>();
					for (int num3 = 0; num3 < modObjects.Length; num3++)
					{
						if (modObjects[num3].enabled && modObjects[num3].enableSplits)
						{
							list6.Add((modObjects[num3].options.Count > 0) ? (modObjects[num3].name + "[" + modObjects[num3].options[modObjects[num3].option] + "]") : modObjects[num3].name);
						}
					}
					list6.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list6);
				}
				if ((Input.GetKey(KeyCode.Keypad7) || Input.GetKey(KeyCode.Alpha7)) && TeleportMap(mapObjects[map], 7))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list7 = new List<string>();
					for (int num4 = 0; num4 < modObjects.Length; num4++)
					{
						if (modObjects[num4].enabled && modObjects[num4].enableSplits)
						{
							list7.Add((modObjects[num4].options.Count > 0) ? (modObjects[num4].name + "[" + modObjects[num4].options[modObjects[num4].option] + "]") : modObjects[num4].name);
						}
					}
					list7.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list7);
				}
				if ((Input.GetKey(KeyCode.Keypad8) || Input.GetKey(KeyCode.Alpha8)) && TeleportMap(mapObjects[map], 8))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list8 = new List<string>();
					for (int num5 = 0; num5 < modObjects.Length; num5++)
					{
						if (modObjects[num5].enabled && modObjects[num5].enableSplits)
						{
							list8.Add((modObjects[num5].options.Count > 0) ? (modObjects[num5].name + "[" + modObjects[num5].options[modObjects[num5].option] + "]") : modObjects[num5].name);
						}
					}
					list8.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list8);
				}
				if ((Input.GetKey(KeyCode.Keypad9) || Input.GetKey(KeyCode.Alpha9)) && TeleportMap(mapObjects[map], 9))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list9 = new List<string>();
					for (int num6 = 0; num6 < modObjects.Length; num6++)
					{
						if (modObjects[num6].enabled && modObjects[num6].enableSplits)
						{
							list9.Add((modObjects[num6].options.Count > 0) ? (modObjects[num6].name + "[" + modObjects[num6].options[modObjects[num6].option] + "]") : modObjects[num6].name);
						}
					}
					list9.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list9);
				}
				if ((Input.GetKey(KeyCode.Keypad0) || Input.GetKey(KeyCode.Alpha0)) && TeleportMap(mapObjects[map], 0))
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list10 = new List<string>();
					for (int num7 = 0; num7 < modObjects.Length; num7++)
					{
						if (modObjects[num7].enabled && modObjects[num7].enableSplits)
						{
							list10.Add((modObjects[num7].options.Count > 0) ? (modObjects[num7].name + "[" + modObjects[num7].options[modObjects[num7].option] + "]") : modObjects[num7].name);
						}
					}
					list10.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list10);
				}
			}
			if (Input.GetKeyDown(KeyCode.D) && debugGUIEnabled)
			{
				debugGUI = !debugGUI;
			}
			if (Input.GetKeyDown(KeyCode.LeftShift))
			{
				timer.shiftEnabled = true;
			}
			if (Input.GetKeyUp(KeyCode.LeftShift))
			{
				timer.shiftEnabled = false;
			}
			if (Input.GetKeyDown(KeyCode.T))
			{
				if (Input.GetKey(KeyCode.LeftShift))
				{
					if (timer.optionsSelect[0] > 0)
					{
						timer.optionsSelect[0] = ((timer.optionsSelect[0] != 1) ? 1 : 2);
						PlayerPrefs.SetInt(timer.optionsTitle[0].Trim(), timer.optionsSelect[0]);
						PlayerPrefs.Save();
					}
				}
				else
				{
					showTimer = !showTimer;
					PlayerPrefs.SetInt("ShowTimer", showTimer ? 1 : 0);
					PlayerPrefs.Save();
				}
			}
			if (showMenu && debugGUIEnabled && debugGUI && selectedSlider >= 0)
			{
				if (Input.GetKeyDown(KeyCode.Plus) || Input.GetKeyDown(KeyCode.KeypadPlus))
				{
					switch (selectedSlider)
					{
					case 0:
						bodyMultiplier = Math.Min(bodyMultiplier + 0.01, 2.0);
						SetBodyMultiplier((float)bodyMultiplier);
						break;
					case 1:
						hammerMultiplier = Math.Min(hammerMultiplier + 0.01, 8.0);
						SetHammerMultiplier((float)hammerMultiplier);
						break;
					case 2:
						potSlidingFriction = Math.Min(potSlidingFriction + 0.01, 2.0);
						SetPotSlidingFriction((float)potSlidingFriction);
						break;
					case 3:
						potStaticFriction = Math.Min(potStaticFriction + 0.01, 2.0);
						SetPotStaticFriction((float)potStaticFriction);
						break;
					case 4:
						hammerSlidingFriction = Math.Min(hammerSlidingFriction + 0.01, 2.0);
						SetHammerSlidingFriction((float)hammerSlidingFriction);
						break;
					case 5:
						hammerStaticFriction = Math.Min(hammerStaticFriction + 0.01, 2.0);
						SetHammerStaticFriction((float)hammerStaticFriction);
						break;
					case 6:
						potSlidingBounciness = Math.Min(potSlidingBounciness + 0.01, 2.0);
						SetPotSlidingBounciness((float)potSlidingBounciness);
						break;
					case 7:
						potStaticBounciness = Math.Min(potStaticBounciness + 0.01, 2.0);
						SetPotStaticBounciness((float)potStaticBounciness);
						break;
					case 8:
						hammerSlidingBounciness = Math.Min(hammerSlidingBounciness + 0.01, 2.0);
						SetHammerSlidingFriction((float)hammerSlidingBounciness);
						break;
					case 9:
						hammerStaticBounciness = Math.Min(hammerStaticBounciness + 0.01, 2.0);
						SetHammerStaticFriction((float)hammerStaticBounciness);
						break;
					case 10:
						gravityX = Math.Min(gravityX + 0.01, 60.0);
						SetGravity((float)gravityX, (float)gravityY);
						break;
					case 11:
						gravityY = Math.Min(gravityY + 0.01, 60.0);
						SetGravity((float)gravityX, (float)gravityY);
						break;
					case 12:
						cameraDistance = Math.Min(cameraDistance + 0.01, 100.0);
						SetCameraDistance((float)cameraDistance);
						break;
					case 13:
						cursorRange = Math.Min(cursorRange + 0.01, 30.0);
						SetCursorRange((float)cursorRange);
						break;
					case 14:
						potColorR = Math.Min(potColorR + 0.01, 1.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 15:
						potColorG = Math.Min(potColorG + 0.01, 1.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 16:
						potColorB = Math.Min(potColorB + 0.01, 1.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 17:
						potGoldness = Math.Min(potGoldness + 0.01, 1.0);
						SetPotGoldness((float)potGoldness);
						break;
					case 18:
						spaceGravityX = Math.Min(spaceGravityX + 0.01, 30.0);
						SetSpaceGravityX((float)spaceGravityX);
						break;
					case 19:
						spaceGravityY = Math.Min(spaceGravityY + 0.01, 30.0);
						SetSpaceGravityY((float)spaceGravityY);
						break;
					case 22:
						Strength = (float)Math.Min((double)Strength + 0.01, 15.0);
						setPlayerStrength(Strength);
						break;
					}
				}
				if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus))
				{
					switch (selectedSlider)
					{
					case 0:
						bodyMultiplier = Math.Max(bodyMultiplier - 0.01, 0.1);
						SetBodyMultiplier((float)bodyMultiplier);
						break;
					case 1:
						hammerMultiplier = Math.Max(hammerMultiplier - 0.01, 0.5);
						SetHammerMultiplier((float)hammerMultiplier);
						break;
					case 2:
						potSlidingFriction = Math.Max(potSlidingFriction - 0.01, 0.0);
						SetPotSlidingFriction((float)potSlidingFriction);
						break;
					case 3:
						potStaticFriction = Math.Max(potStaticFriction - 0.01, 0.0);
						SetPotStaticFriction((float)potStaticFriction);
						break;
					case 4:
						hammerSlidingFriction = Math.Max(hammerSlidingFriction - 0.01, 0.0);
						SetHammerSlidingFriction((float)hammerSlidingFriction);
						break;
					case 5:
						hammerStaticFriction = Math.Max(hammerStaticFriction - 0.01, 0.0);
						SetHammerStaticFriction((float)hammerStaticFriction);
						break;
					case 6:
						potSlidingBounciness = Math.Max(potSlidingBounciness - 0.01, 0.0);
						SetPotSlidingFriction((float)potSlidingBounciness);
						break;
					case 7:
						potStaticBounciness = Math.Max(potStaticBounciness - 0.01, 0.0);
						SetPotStaticFriction((float)potStaticBounciness);
						break;
					case 8:
						hammerSlidingBounciness = Math.Max(hammerSlidingBounciness - 0.01, 0.0);
						SetHammerSlidingFriction((float)hammerSlidingBounciness);
						break;
					case 9:
						hammerStaticBounciness = Math.Max(hammerStaticBounciness - 0.01, 0.0);
						SetHammerStaticFriction((float)hammerStaticBounciness);
						break;
					case 10:
						gravityX = Math.Max(gravityX - 0.01, -60.0);
						SetGravity((float)gravityX, (float)gravityY);
						break;
					case 11:
						gravityY = Math.Max(gravityY - 0.01, -60.0);
						SetGravity((float)gravityX, (float)gravityY);
						break;
					case 12:
						cameraDistance = Math.Max(cameraDistance - 0.01, 0.1);
						SetCameraDistance((float)cameraDistance);
						break;
					case 13:
						cursorRange = Math.Max(cursorRange - 0.01, 1.0);
						SetCursorRange((float)cursorRange);
						break;
					case 14:
						potColorR = Math.Max(potColorR - 0.01, 0.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 15:
						potColorG = Math.Max(potColorG - 0.01, 0.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 16:
						potColorB = Math.Max(potColorB - 0.01, 0.0);
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						break;
					case 17:
						potGoldness = Math.Max(potGoldness - 0.01, 0.0);
						SetPotGoldness((float)potGoldness);
						break;
					case 18:
						spaceGravityX = Math.Min(spaceGravityX - 0.01, -30.0);
						SetSpaceGravityX((float)spaceGravityX);
						break;
					case 19:
						spaceGravityY = Math.Min(spaceGravityY - 0.01, -30.0);
						SetSpaceGravityY((float)spaceGravityY);
						break;
					case 22:
						Strength = (float)Math.Min((double)Strength - 0.01, 0.1);
						setPlayerStrength(Strength);
						break;
					}
				}
			}
			if (showMenu && (bool)player)
			{
				if (Input.GetKey(KeyCode.UpArrow) && updateTimer > upTimer)
				{
					TeleportPos(player.transform.localPosition.x + Mathf.Cos((90f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed, player.transform.localPosition.y + Mathf.Sin((90f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed);
					upTimer = updateTimer + 0.001f;
				}
				if (Input.GetKey(KeyCode.DownArrow) && updateTimer > downTimer)
				{
					TeleportPos(player.transform.localPosition.x + Mathf.Cos((270f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed, player.transform.localPosition.y + Mathf.Sin((270f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed);
					downTimer = updateTimer + 0.001f;
				}
				if (Input.GetKey(KeyCode.LeftArrow) && updateTimer > leftTimer)
				{
					TeleportPos(player.transform.localPosition.x + Mathf.Cos((180f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed, player.transform.localPosition.y + Mathf.Sin((180f + sideWayDegrees) * ((float)Math.PI / 180f)) * teleportSpeed);
					leftTimer = updateTimer + 0.001f;
				}
				if (Input.GetKey(KeyCode.RightArrow) && updateTimer > rightTimer)
				{
					TeleportPos(player.transform.localPosition.x + Mathf.Cos(sideWayDegrees * ((float)Math.PI / 180f)) * teleportSpeed, player.transform.localPosition.y + Mathf.Sin(sideWayDegrees * ((float)Math.PI / 180f)) * teleportSpeed);
					rightTimer = updateTimer + 0.001f;
				}
			}
		}
		if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
		{
			if (Input.GetKeyDown(KeyCode.M) && modpackEnabled)
			{
				ToggleDebugMenu();
				timer.enabled = false;
			}
			if (teleportEnabled && !showMenu)
			{
				if (Input.GetKey(KeyCode.Mouse0) && modPackManager.LoadCustomState())
				{
					timeReset = Time.timeSinceLevelLoad;
					List<string> list11 = new List<string>();
					for (int num8 = 0; num8 < modObjects.Length; num8++)
					{
						if (modObjects[num8].enabled && modObjects[num8].enableSplits)
						{
							list11.Add((modObjects[num8].options.Count > 0) ? (modObjects[num8].name + "[" + modObjects[num8].options[modObjects[num8].option] + "]") : modObjects[num8].name);
						}
					}
					list11.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list11);
				}
				if (Input.GetKeyDown(KeyCode.Mouse1))
				{
					modPackManager.SaveCustomState();
				}
				if (Input.GetKeyDown(KeyCode.Mouse2))
				{
					modPackManager.SaveStateToClipboardJson();
				}
			}
		}
		if (timer.run != null && QualitySettings.vSyncCount == 0)
		{
			timer.Update(Time.timeSinceLevelLoad - timeReset, player.transform.position);
		}
		_ = menu.activeSelf;
	}

	public void SetSFXVolume(float newVolume)
	{
		mixer.SetFloat("SFXVol", newVolume);
		mixer.SetFloat("AmbienceVol", newVolume);
		PlayerPrefs.SetFloat("SFXVolume", newVolume);
		PlayerPrefs.Save();
	}

	public void SetVoiceoverVolume(float newVolume)
	{
		mixer.SetFloat("VoiceVol", newVolume);
		PlayerPrefs.SetFloat("VoiceVolume", newVolume);
		PlayerPrefs.Save();
	}

	public void SetMusicVolume(float newVolume)
	{
		mixer.SetFloat("MusicVol", newVolume * 0.9f);
		PlayerPrefs.SetFloat("MusicVolume", newVolume);
		PlayerPrefs.Save();
	}

	public void SetMouseSensitivity(float newSensitivity)
	{
		if (player != null)
		{
			player.SendMessage("SetSensitivity", newSensitivity);
		}
		mouseSensitivitySlider.value = newSensitivity;
		PlayerPrefs.SetFloat("MouseSensitivity", newSensitivity);
		PlayerPrefs.Save();
	}

	public void ToggleMenu()
	{
		if (canMenu)
		{
			menu.SetActive(!menu.activeSelf);
			Cursor.lockState = ((!menu.activeSelf) ? CursorLockMode.Locked : CursorLockMode.None);
			Cursor.visible = menu.activeSelf;
			Time.timeScale = (menu.activeSelf ? 0f : 1f);
			resolutionDropdown.Hide();
			if (menu.activeSelf && narrator != null)
			{
				narrator.SendMessage("Pause");
			}
			else
			{
				narrator.SendMessage("UnPause");
			}
			if (menu.activeSelf && player != null)
			{
				player.SendMessage("Pause");
			}
			else
			{
				player.SendMessage("UnPause");
			}
		}
	}

	public void ToggleMotionBlur(bool mb)
	{
		PlayerPrefs.SetInt("MotionBlur", mb ? 1 : 0);
		PlayerPrefs.Save();
		MotionBlur setting = fgProfile.GetSetting<MotionBlur>();
		if (!(setting == null))
		{
			setting.active = mb;
			fgProfile.RemoveSettings<MotionBlur>();
			fgProfile_low.RemoveSettings<MotionBlur>();
			fgProfile_lowest.RemoveSettings<MotionBlur>();
			fgProfile.AddSettings(setting);
			fgProfile_low.AddSettings(setting);
			fgProfile_lowest.AddSettings(setting);
		}
	}

	public void ToggleFullscreen(bool fs)
	{
		Screen.fullScreen = fs;
		PlayerPrefs.SetInt("Fullscreen", fs ? 1 : 0);
		PlayerPrefs.Save();
	}

	public void ToggleVsync(bool vs)
	{
		QualitySettings.vSyncCount = (vs ? 1 : 0);
		PlayerPrefs.SetInt("Vsync", vs ? 1 : 0);
		PlayerPrefs.Save();
	}

	public void ToggleCursor()
	{
		bool isOn = cursorToggle.isOn;
		if (cursor != null)
		{
			cursor.GetComponent<SpriteRenderer>().enabled = isOn;
		}
		PlayerPrefs.SetInt("CursorOn", isOn ? 1 : 0);
		PlayerPrefs.Save();
	}

	public void ToggleTrackpad(bool shouldEnable)
	{
		if (shouldEnable)
		{
			Debug.Log("trackpad enabled");
		}
		else
		{
			Debug.Log("trackpad disabled");
		}
		trackpadToggle.isOn = shouldEnable;
		if (PlayerPrefs.GetInt("Trackpad") == 1 != shouldEnable)
		{
			if (shouldEnable)
			{
				SetMouseSensitivity(PlayerPrefs.GetFloat("MouseSensitivity") * 0.666f);
			}
			else
			{
				SetMouseSensitivity(PlayerPrefs.GetFloat("MouseSensitivity") * 1.5f);
			}
		}
		if (player != null)
		{
			player.GetComponent<PlayerControl>().trackpad = shouldEnable;
		}
		PlayerPrefs.SetInt("Trackpad", shouldEnable ? 1 : 0);
		PlayerPrefs.Save();
	}

	public void ToggleSubtitles()
	{
		bool isOn = subtitleToggle.isOn;
		if (narrator != null)
		{
			narrator.SendMessage("ToggleSubtitles", isOn);
		}
		PlayerPrefs.SetInt("SubtitlesOn", isOn ? 1 : 0);
		PlayerPrefs.Save();
	}

	public void ApplyResolution()
	{
		Debug.Log("setting res to: " + newRes.width + " " + newRes.height + " " + newRes.refreshRate);
		Screen.SetResolution(newRes.width, newRes.height, Screen.fullScreen, newRes.refreshRate);
		StartCoroutine(ApplyLetterbox());
		PlayerPrefs.SetInt("ResolutionWidth", newRes.width);
		PlayerPrefs.SetInt("ResolutionHeight", newRes.height);
		PlayerPrefs.SetInt("ResolutionRefresh", newRes.refreshRate);
		PlayerPrefs.Save();
		currentRes = newRes;
		applyResolutionButton.gameObject.SetActive(value: false);
	}

	public void ChangeQuality(int changeBy = 1)
	{
		if ((changeBy != 1 || QualitySettings.GetQualityLevel() != qualityNames.Length - 1) && (changeBy != -1 || QualitySettings.GetQualityLevel() != 0))
		{
			switch (changeBy)
			{
			case 1:
				QualitySettings.IncreaseLevel();
				break;
			case -1:
				QualitySettings.DecreaseLevel();
				break;
			}
			int qualityLevel = QualitySettings.GetQualityLevel();
			currentQualityText.text = qualityNames[qualityLevel];
			SetFogQuality[] array = UnityEngine.Object.FindObjectsOfType<SetFogQuality>();
			for (int i = 0; i < array.Length; i++)
			{
				array[i].SetQuality(qualityLevel);
			}
			SetPostFXQuality(PlayerPrefs.GetInt("Quality"));
			if (PlayerPrefs.HasKey("Vsync"))
			{
				QualitySettings.vSyncCount = PlayerPrefs.GetInt("Vsync");
			}
			PlayerPrefs.SetInt("Quality", qualityLevel);
			PlayerPrefs.Save();
		}
	}

	private void SetPostFXQuality(int newQuality)
	{
		if (!(bgCam == null) && !(fgCam == null))
		{
			if (newQuality < QualitySettings.names.Length - 2)
			{
				bgCam.GetComponent<PostProcessVolume>().profile = bgProfile_low;
			}
			else
			{
				bgCam.GetComponent<PostProcessVolume>().profile = bgProfile;
			}
			if (newQuality < QualitySettings.names.Length / 3)
			{
				fgCam.GetComponent<PostProcessVolume>().profile = fgProfile_lowest;
				fgCam.GetComponent<PostProcessLayer>().antialiasingMode = PostProcessLayer.Antialiasing.None;
			}
			else if (newQuality < QualitySettings.names.Length - 2)
			{
				fgCam.GetComponent<PostProcessVolume>().profile = fgProfile_low;
				fgCam.GetComponent<PostProcessLayer>().fastApproximateAntialiasing.keepAlpha = true;
				fgCam.GetComponent<PostProcessLayer>().antialiasingMode = PostProcessLayer.Antialiasing.FastApproximateAntialiasing;
			}
			else
			{
				fgCam.GetComponent<PostProcessVolume>().profile = fgProfile;
				fgCam.GetComponent<PostProcessLayer>().antialiasingMode = PostProcessLayer.Antialiasing.SubpixelMorphologicalAntialiasing;
			}
			fgCam.GetComponent<PostProcessLayer>().finalBlitToCameraTarget = false;
		}
	}

	private void LoadResolution()
	{
		List<string> list = new List<string>();
		Resolution[] resolutions = Screen.resolutions;
		for (int i = 0; i < resolutions.Length; i++)
		{
			Resolution resolution = resolutions[i];
			list.Add(resolution.width + "x" + resolution.height + " " + ((resolution.refreshRate > 0) ? (resolution.refreshRate + "Hz") : ""));
		}
		resolutionDropdown.AddOptions(list);
		bool flag;
		if (PlayerPrefs.HasKey("Fullscreen"))
		{
			flag = (Screen.fullScreen = PlayerPrefs.GetInt("Fullscreen") == 1);
		}
		else
		{
			flag = Screen.fullScreen;
			PlayerPrefs.SetInt("Fullscreen", flag ? 1 : 0);
			PlayerPrefs.Save();
		}
		fullscreenToggle.isOn = flag;
		int num;
		if (PlayerPrefs.HasKey("Vsync"))
		{
			num = (QualitySettings.vSyncCount = PlayerPrefs.GetInt("Vsync"));
		}
		else
		{
			num = QualitySettings.vSyncCount;
			PlayerPrefs.SetInt("Vsync", num);
			PlayerPrefs.Save();
		}
		vsyncToggle.isOn = num == 1;
		if (PlayerPrefs.HasKey("ResolutionWidth"))
		{
			int num3 = PlayerPrefs.GetInt("ResolutionWidth");
			int num4 = PlayerPrefs.GetInt("ResolutionHeight");
			int num5 = PlayerPrefs.GetInt("ResolutionRefresh");
			bool flag3 = false;
			for (int j = 0; j < Screen.resolutions.Length; j++)
			{
				Resolution resolution2 = Screen.resolutions[j];
				if (resolution2.width == num3 && resolution2.height == num4 && resolution2.refreshRate == num5)
				{
					currentResolutionIndex = j;
					flag3 = true;
					Screen.SetResolution(resolution2.width, resolution2.height, flag, resolution2.refreshRate);
					resolutionDropdown.value = currentResolutionIndex;
					StartCoroutine(ApplyLetterbox());
					currentRes = resolution2;
					newRes = resolution2;
					break;
				}
			}
			if (!flag3)
			{
				for (int k = 0; k < Screen.resolutions.Length; k++)
				{
					Resolution resolution3 = Screen.resolutions[k];
					if (resolution3.width == num3 && resolution3.height == num4)
					{
						flag3 = true;
						currentResolutionIndex = k;
						Screen.SetResolution(resolution3.width, resolution3.height, flag, resolution3.refreshRate);
						resolutionDropdown.value = currentResolutionIndex;
						StartCoroutine(ApplyLetterbox());
						currentRes = resolution3;
						newRes = resolution3;
						break;
					}
				}
			}
			if (!flag3)
			{
				PlayerPrefs.SetInt("ResolutionWidth", Screen.currentResolution.width);
				PlayerPrefs.SetInt("ResolutionHeight", Screen.currentResolution.height);
				PlayerPrefs.SetInt("ResolutionRefresh", Screen.currentResolution.refreshRate);
				PlayerPrefs.Save();
				Debug.Log("created new save key for screen res: " + Screen.currentResolution.width + "x" + Screen.currentResolution.height);
				if (Screen.currentResolution.refreshRate != 0)
				{
					_ = Screen.currentResolution.refreshRate;
				}
				currentRes = Screen.currentResolution;
				newRes = currentRes;
				for (int l = 0; l < Screen.resolutions.Length; l++)
				{
					Resolution resolution4 = Screen.resolutions[l];
					if (resolution4.width == currentRes.width && resolution4.height == currentRes.height && (resolution4.refreshRate == currentRes.refreshRate || currentRes.refreshRate == 0))
					{
						resolutionDropdown.value = l;
						currentResolutionIndex = l;
						break;
					}
				}
			}
			Debug.Log("loaded resolution from save: " + num3 + "x" + num4 + " with success: " + flag3);
			return;
		}
		for (int num6 = Screen.resolutions.Length - 1; num6 >= 0; num6--)
		{
			Resolution resolution5 = Screen.resolutions[num6];
			if (resolution5.width == Screen.currentResolution.width && resolution5.height == Screen.currentResolution.height && (resolution5.refreshRate == Screen.currentResolution.refreshRate || Screen.currentResolution.refreshRate == 0))
			{
				currentResolutionIndex = num6;
				break;
			}
		}
		if (Screen.currentResolution.width > 1920)
		{
			for (int num7 = Screen.resolutions.Length - 1; num7 >= 0; num7--)
			{
				Resolution resolution6 = Screen.resolutions[num7];
				if (resolution6.width <= 1920)
				{
					currentRes = resolution6;
					Screen.SetResolution(resolution6.width, resolution6.height, flag);
					StartCoroutine(ApplyLetterbox());
					currentResolutionIndex = num7;
					break;
				}
			}
		}
		resolutionDropdown.value = currentResolutionIndex;
		PlayerPrefs.SetInt("ResolutionWidth", Screen.currentResolution.width);
		PlayerPrefs.SetInt("ResolutionHeight", Screen.currentResolution.height);
		PlayerPrefs.SetInt("ResolutionRefresh", Screen.currentResolution.refreshRate);
		PlayerPrefs.Save();
		Debug.Log("created new save key for screen res: " + Screen.currentResolution.width + "x" + Screen.currentResolution.height);
		if (Screen.currentResolution.refreshRate != 0)
		{
			_ = Screen.currentResolution.refreshRate;
		}
		currentRes = Screen.currentResolution;
		newRes = currentRes;
	}

	public void QuitGame()
	{
		Camera.main.SendMessage("FadeOut");
		StartCoroutine(QuitDone());
	}

	private IEnumerator QuitDone()
	{
		int wait = 60;
		while (wait > 0)
		{
			wait--;
			yield return null;
		}
		Cursor.lockState = CursorLockMode.None;
		Cursor.visible = true;
		Time.timeScale = 1f;
		SceneManager.LoadScene("Loader");
	}

	public void SetResByIndex(int changeTo = 0)
	{
		if (changeTo >= 0 && changeTo < Screen.resolutions.Length)
		{
			newRes = Screen.resolutions[changeTo];
			if (newRes.width != currentRes.width || newRes.height != currentRes.height || newRes.refreshRate != currentRes.refreshRate)
			{
				applyResolutionButton.gameObject.SetActive(value: true);
			}
			if (newRes.refreshRate == 0)
			{
				newRes.refreshRate = 60;
			}
		}
	}

	public void Ouch(int i)
	{
		Debug.Log("Ouch! " + i);
	}

	private IEnumerator ApplyLetterbox()
	{
		yield return null;
		yield return null;
		if (ratioFitter != null)
		{
			Vector2 ratio;
			if (Screen.width >= Screen.height)
			{
				ratio = new Vector2((float)Screen.width / (float)Screen.height, 1f);
			}
			else
			{
				ratio = new Vector2(Screen.width, Screen.height);
				if (ratio.x / ratio.y >= 1.7f)
				{
					ratio.x = 16f;
					ratio.y = 9f;
				}
				else
				{
					ratio.x = 16f;
					ratio.y = 10f;
				}
			}
			ratioFitter.ratio = ratio;
		}
		ratioFitter.CalculateAndSetAllCameraRatios();
	}

	private void OnApplicationQuit()
	{
	}

	public SettingsManager()
	{
		settingsManagerInstance = this;
		playerInstance = player;
		qualityNames = new string[6] { "Worst", "Bad", "Mediocre", "Good", "Great", "Extreme" };
		modpackandLevelloaderUpdater = new ModpackandLevelloaderUpdater();
		if (!modpackLoad)
		{
			if (PlayerPrefs.HasKey("ModPotCustomizerRGB_R"))
			{
				potColorR = PlayerPrefs.GetFloat("ModPotCustomizerRGB_R");
			}
			if (PlayerPrefs.HasKey("ModPotCustomizerRGB_G"))
			{
				potColorG = PlayerPrefs.GetFloat("ModPotCustomizerRGB_G");
			}
			if (PlayerPrefs.HasKey("ModPotCustomizerRGB_B"))
			{
				potColorB = PlayerPrefs.GetFloat("ModPotCustomizerRGB_B");
			}
			potGoldness = -1.0;
			category = 1;
			categorySelect = 1;
			sideWay = false;
			sideWayDegrees = 0f;
			fastStart = false;
			fastStartTime = 6f;
			showTimer = false;
			debugGUIEnabled = false;
			reachedSpace = false;
			Strength = 1f;
			useVolCloudOnWorst = false;
			UltraCloud = false;
			spaceGravityX = 0.0;
			spaceGravityY = 0.0;
			if (PlayerPrefs.HasKey("ShowTimer"))
			{
				showTimer = PlayerPrefs.GetInt("ShowTimer") == 1;
			}
			else
			{
				PlayerPrefs.SetInt("ShowTimer", 1);
				showTimer = true;
			}
			categoryNames = new string[13]
			{
				"Custom", "Glitchless", "Fat%", "Small%", "No Friction", "Low Friction", "Space%", "150% Gravity", "No Gravity", "Tiny Hammer",
				"Big Hammer", "Bouncy", "ZoomOut"
			};
			categoryCount = categoryNames.Length;
			mapPositions = new Vector2[10]
			{
				new Vector2(57.55f, 330.4f),
				new Vector2(18.4f, 56.05f),
				new Vector2(12f, 110.95f),
				new Vector2(1.1f, 134.05f),
				new Vector2(-2f, 163.5f),
				new Vector2(50f, 227.5f),
				new Vector2(67.5f, 244.75f),
				new Vector2(79.8f, 262.65f),
				new Vector2(23.5f, 260.6f),
				new Vector2(20.9f, 283.23f)
			};
			teleportNames = new string[10] { "#1 Devil's Chimney", "#2 Slide Skip", "#3 Furniture Skip", "#4 Orange Hell", "#5 Hat Jump", "#6 Anvil Jump", "#7 Boulders", "#8 Bucket", "#9 Ice Mountain", "#0 Tower" };
			teleportSelect = 0;
			teleportCount = teleportNames.Length;
			optionsNames = new string[3] { "Multiplayer", "Modpack", "Teleport" };
			mapObjects = new Map[9]
			{
				new MapDefault(),
				new MapBuckets(),
				new MapHard(),
				new MapXmas(),
				new MapThumbs(),
				new MapBigTree(),
				new MapYeetLand(),
				new MapImpossible(),
				new MapLevelSplits()
			};
			mapSelect = 0;
			mapCount = mapObjects.Length - 1;
			map = 0;
			modObjects = new Mod[55]
			{
				new ModMultiplayer(),
				new ModOranges(),
				new ModAnvilsRain(),
				new ModForMapMakers(),
				new ModFreeCam(),
				new ModNoPot(),
				new ModNoGround(),
				new ModNoGoLeft(),
				new ModNoHammer(),
				new ModInvisible(),
				new ModOnlyHammer(),
				new ModMountainNotches(),
				new ModRollingOverIt(),
				new ModInvisibleMountain(),
				new ModSnakeCounter(),
				new ModSideways(),
				new ModCosmetics(),
				new ModPotCustomizer(),
				new ModCustomEmotes(),
				new ModDioCustomizer(),
				new ModTipCustomizer(),
				new ModHammerCustomizer(),
				new ModBG(),
				new ModBG2(),
				new ModBG3(),
				new ModBG4(),
				new ModFogControl(),
				new ModRisingLava(),
				new ModTNT(),
				new ModHandle(),
				new ModLegs(),
				new ModDissapear(),
				new ModWebSling(),
				new ModNoProp(),
				new ModShotgun(),
				new ModFTPS(),
				new ModCupGolf(),
				new ModOrangeGolf(),
				new ModTrails(),
				new ModJelloHandle(),
				new ModPropHammer(),
				new ModFastStart(),
				new ModReach(),
				new ModChaos(),
				new ModStrength(),
				new ModCorruption(),
				new ModUseVolCloud(),
				new ModAutoWins(),
				new ModShowHitBox(),
				new ModPotFix(),
				new ModPotGlow(),
				new ModReflectivePot(),
				new ModBackgroundEnhancer(),
				new ModFixedUpdateFreqTweaker(),
				new ModCustomCloudQuality()
			};
			modSelect = 0;
			modSelectOption = modObjects[modSelect].option;
			modCount = modObjects.Length;
			modPackManager = new ModPackManager();
			timer = new Timer();
			timerSelect = 0;
			timerSelectOption = timer.optionsSelect[0];
			modpackEnabled = !PlayerPrefs.HasKey("ModpackEnabled") || PlayerPrefs.GetInt("ModpackEnabled") == 1;
			teleportEnabled = !PlayerPrefs.HasKey("TeleportEnabled") || PlayerPrefs.GetInt("TeleportEnabled") == 1;
			Debug.Log($"Modpack build {build} {buildNames[buildType]} by anjo2 Enhanced By ZHYUjun".Replace("  ", " "));
			modpackLoad = true;
			updateManager.GetModpackUpdate(build);
			CheckForModpackandLevelLoaderUpdate();
		}
	}

	private void FixedUpdate()
	{
		if (!(SceneManager.GetActiveScene().name == "Mian") || !player || menu.activeSelf || showMenu)
		{
			return;
		}
		string text = mapObjects[map].Update(Time.deltaTime, player);
		if (text.Length > 0)
		{
			mapDebugText = text;
		}
		for (int i = 0; i < modObjects.Length; i++)
		{
			try
			{
				if (modObjects[i].enabled)
				{
					StartCoroutine(modObjects[i].FixedUpdate(Time.deltaTime, player));
				}
			}
			catch
			{
			}
		}
		if (timer.run != null && QualitySettings.vSyncCount == 1)
		{
			timer.Update(Time.timeSinceLevelLoad - timeReset, player.transform.position);
		}
	}

	public void OnGUI()
	{
		GUI.skin.button.normal.textColor = Color.white;
		GUI.skin.label.normal.textColor = Color.white;
		if (debugGUI && debugGUIEnabled && SceneManager.GetActiveScene().name == "Mian" && !menu.activeSelf)
		{
			GUI.skin.horizontalSlider = _sliderBackgroundStyle;
			_ = GUI.skin.label.alignment;
			GUI.backgroundColor = Color.white;
			GUI.color = Color.white;
			float num = 6f;
			GUILayout.BeginVertical();
			GUILayout.Label(" Body Multiplier: " + bodyMultiplier.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Body Multiplier: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 0) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num2 = GUILayout.HorizontalSlider((float)bodyMultiplier * 100f, 10f, 200f) / 100f;
				if (num2 != (float)bodyMultiplier)
				{
					bodyMultiplier = num2;
					SetBodyMultiplier(num2);
					selectedSlider = 0;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Body Multiplier: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					bodyMultiplier = 1.0;
					SetBodyMultiplier(1f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Hammer Multiplier: " + hammerMultiplier.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Multiplier: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 1) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num3 = GUILayout.HorizontalSlider((float)hammerMultiplier, 0.5f, 8f);
				if (num3 != (float)hammerMultiplier)
				{
					hammerMultiplier = num3;
					SetHammerMultiplier(num3);
					selectedSlider = 1;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Multiplier: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					hammerMultiplier = 1.0;
					SetHammerMultiplier(1f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Cursor Range: " + cursorRange.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(44f + GUI.skin.label.CalcSize(new GUIContent(" Cursor Range: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 13) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num4 = GUILayout.HorizontalSlider((float)cursorRange, 1f, 30f);
				if (num4 != (float)cursorRange)
				{
					cursorRange = num4;
					SetCursorRange(num4);
					selectedSlider = 13;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(350f + GUI.skin.label.CalcSize(new GUIContent(" Cursor Range: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					cursorRange = 3.5;
					SetCursorRange(3.5f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Pot Sliding Friction: " + potSlidingFriction.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot Sliding Friction: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 2) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num5 = GUILayout.HorizontalSlider((float)potSlidingFriction, 0f, 2f);
				if (num5 != (float)potSlidingFriction)
				{
					potSlidingFriction = num5;
					SetPotSlidingFriction(num5);
					selectedSlider = 2;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot Sliding Friction: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					potSlidingFriction = 0.3;
					SetPotSlidingFriction(0.3f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Pot Static Friction: " + potStaticFriction.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot Static Friction: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 3) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num6 = GUILayout.HorizontalSlider((float)potStaticFriction, 0f, 2f);
				if (num6 != (float)potStaticFriction)
				{
					potStaticFriction = num6;
					SetPotStaticFriction(num6);
					selectedSlider = 3;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot Static Friction: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					potStaticFriction = 0.8;
					SetPotStaticFriction(0.8f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Hammer Sliding Friction: " + hammerSlidingFriction.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Sliding Friction: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 4) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num7 = GUILayout.HorizontalSlider((float)hammerSlidingFriction, 0f, 2f);
				if (num7 != (float)hammerSlidingFriction)
				{
					hammerSlidingFriction = num7;
					SetHammerSlidingFriction(num7);
					selectedSlider = 4;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Sliding Friction: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					hammerSlidingFriction = 0.7;
					SetHammerSlidingFriction(0.7f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Hammer Static Friction: " + hammerStaticFriction.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Static Friction: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 5) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num8 = GUILayout.HorizontalSlider((float)hammerStaticFriction, 0f, 2f);
				if (num8 != (float)hammerStaticFriction)
				{
					hammerStaticFriction = num8;
					SetHammerStaticFriction(num8);
					selectedSlider = 5;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Static Friction: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					hammerStaticFriction = 1.0;
					SetHammerStaticFriction(1f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Pot Sliding Bounciness: " + potSlidingBounciness.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot Sliding Bounciness: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 6) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num9 = GUILayout.HorizontalSlider((float)potSlidingBounciness, 0f, 2f);
				if (num9 != (float)potSlidingBounciness)
				{
					potSlidingBounciness = num9;
					SetPotSlidingBounciness(num9);
					selectedSlider = 6;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot Sliding Bounciness: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					potSlidingBounciness = 0.0;
					SetPotSlidingBounciness(0f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Pot Static Bounciness: " + potStaticBounciness.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot Static Bounciness: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 7) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num10 = GUILayout.HorizontalSlider((float)potStaticBounciness, 0f, 2f);
				if (num10 != (float)potStaticBounciness)
				{
					potStaticBounciness = num10;
					SetPotStaticBounciness(num10);
					selectedSlider = 7;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot Static Bounciness: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					potStaticBounciness = 0.0;
					SetPotStaticBounciness(0f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Hammer Sliding Bounciness: " + hammerSlidingBounciness.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Sliding Bounciness: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 8) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num11 = GUILayout.HorizontalSlider((float)hammerSlidingBounciness, 0f, 2f);
				if (num11 != (float)hammerSlidingBounciness)
				{
					hammerSlidingBounciness = num11;
					SetHammerSlidingBounciness(num11);
					selectedSlider = 8;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Sliding Bounciness: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					hammerSlidingBounciness = 0.0;
					SetHammerSlidingBounciness(0f);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Hammer Static Bounciness: " + hammerStaticBounciness.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Static Bounciness: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 9) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num12 = GUILayout.HorizontalSlider((float)hammerStaticBounciness, 0f, 2f);
				if (num12 != (float)hammerStaticBounciness)
				{
					hammerStaticBounciness = num12;
					SetHammerStaticBounciness(num12);
					selectedSlider = 9;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Hammer Static Bounciness: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					hammerStaticBounciness = 0.0;
					SetHammerStaticBounciness(0f);
					selectedSlider = -1;
				}
			}
			double num13 = gravityX;
			double num14 = gravityY;
			Vector2 gravity = Physics2D.gravity;
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Gravity X: " + gravity.x.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(44f + GUI.skin.label.CalcSize(new GUIContent(" Gravity X: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 10) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				num13 = GUILayout.HorizontalSlider((float)gravityX, -60f, 60f);
				GUILayout.EndArea();
			}
			gravity = Physics2D.gravity;
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Gravity Y: " + gravity.y.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(44f + GUI.skin.label.CalcSize(new GUIContent(" Gravity Y: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 11) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				num14 = GUILayout.HorizontalSlider((float)gravityY, -60f, 600f);
				GUILayout.EndArea();
				if (Mathf.Abs((float)gravityX - (float)num13) > 0.001f)
				{
					selectedSlider = 10;
				}
				else if (Mathf.Abs((float)gravityY - (float)num14) > 0.001f)
				{
					selectedSlider = 11;
				}
				if (GUI.Button(new Rect(350f + GUI.skin.label.CalcSize(new GUIContent(" Gravity X: ")).x, num - 29f, 70f, 17f), "RESET"))
				{
					num13 = (sideWay ? ((double)sideGravityX(0f, -30f)) : 0.0);
					category = 0;
					selectedSlider = -1;
				}
				if (GUI.Button(new Rect(350f + GUI.skin.label.CalcSize(new GUIContent(" Gravity Y: ")).x, num - 4f, 70f, 17f), "RESET"))
				{
					num14 = (sideWay ? ((double)sideGravityY(0f, -30f)) : (-30.0));
					category = 0;
					selectedSlider = -1;
				}
				if (Math.Abs((float)gravityX - (float)num13) > 0.001f || Math.Abs((float)gravityY - (float)num14) > 0.001f)
				{
					gravityX = num13;
					gravityY = num14;
					SetGravity((float)num13, (float)num14);
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Camera Distance: " + cameraDistance.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Camera Distance: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 12) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num15 = GUILayout.HorizontalSlider((float)cameraDistance, 0.1f, 100f);
				if (num15 != (float)cameraDistance)
				{
					cameraDistance = num15;
					SetCameraDistance(num15);
					selectedSlider = 12;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Camera Distance: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					cameraDistance = 5.0;
					SetCameraDistance(5f);
					selectedSlider = -1;
				}
			}
			if (Screen.height >= 720)
			{
				num += (modObjects[0].enabled ? 26f : 25f);
				GUILayout.Label(" Pot R: " + potColorR.ToString("0.00"));
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot R: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 14) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					float num16 = GUILayout.HorizontalSlider((float)potColorR, 0f, 1f);
					if (num16 != (float)potColorR)
					{
						potColorR = num16;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = 14;
					}
					GUILayout.EndArea();
					if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot R: ")).x, num - 4f, 65f, 17f), "RESET"))
					{
						potColorR = 1.0;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = -1;
					}
				}
				num += (modObjects[0].enabled ? 26f : 25f);
				GUILayout.Label(" Pot G: " + potColorG.ToString("0.00"));
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot G: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 15) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					float num17 = GUILayout.HorizontalSlider((float)potColorG, 0f, 1f);
					if (num17 != (float)potColorG)
					{
						potColorG = num17;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = 15;
					}
					GUILayout.EndArea();
					if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot G: ")).x, num - 4f, 65f, 17f), "RESET"))
					{
						potColorG = 1.0;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = -1;
					}
				}
				num += (modObjects[0].enabled ? 26f : 25f);
				GUILayout.Label(" Pot B: " + potColorB.ToString("0.00"));
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot B: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 16) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					float num18 = GUILayout.HorizontalSlider((float)potColorB, 0f, 1f);
					if (num18 != (float)potColorB)
					{
						potColorB = num18;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = 16;
					}
					GUILayout.EndArea();
					if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot R: ")).x, num - 4f, 65f, 17f), "RESET"))
					{
						potColorB = 1.0;
						SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
						selectedSlider = -1;
					}
				}
				num += (modObjects[0].enabled ? 26f : 25f);
				GUILayout.Label(" Pot Goldness: " + potGoldness.ToString("0.00"));
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Pot Goldness: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 17) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					float num19 = GUILayout.HorizontalSlider((float)potGoldness, 0f, 1f);
					if (num19 != (float)potGoldness)
					{
						potGoldness = num19;
						SetPotGoldness((float)potGoldness);
						selectedSlider = 17;
					}
					GUILayout.EndArea();
					if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Pot Goldness: ")).x, num - 4f, 65f, 17f), "RESET"))
					{
						float num20 = (float)Mathf.Min(PlayerPrefs.GetInt("NumWins"), 50) / 50f;
						potGoldness = num20 * num20;
						SetPotGoldness((float)potGoldness);
						selectedSlider = -1;
					}
				}
				num += (modObjects[0].enabled ? 26f : 25f);
				double num21 = spaceGravityX;
				GUILayout.Label(" SpaceGravityX: " + spaceGravityX);
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(44f + GUI.skin.label.CalcSize(new GUIContent(" Space Gravity X: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 18) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					num21 = GUILayout.HorizontalSlider((float)spaceGravityX, -60f, 30f);
					if (Mathf.Abs((float)spaceGravityX - (float)num21) > 0.001f)
					{
						spaceGravityX = num21;
						SetSpaceGravityX((float)num21);
						selectedSlider = 18;
					}
					if (GUI.Button(new Rect(350f + GUI.skin.label.CalcSize(new GUIContent(" Space Gravity X: ")).x, num - 29f, 70f, 17f), "RESET"))
					{
						spaceGravityX = 0.0;
						category = 0;
						selectedSlider = -1;
					}
					GUILayout.EndArea();
				}
				num += (modObjects[0].enabled ? 26f : 25f);
				double num22 = spaceGravityY;
				GUILayout.Label(" SpaceGravityY: " + spaceGravityY);
				if (showMenu)
				{
					GUILayout.BeginArea(new Rect(44f + GUI.skin.label.CalcSize(new GUIContent(" Space Gravity Y: ")).x, num, 300f, 10f));
					GUI.skin.horizontalSliderThumb = ((selectedSlider == 19) ? _sliderThumbStyleSelected : _sliderThumbStyle);
					num22 = GUILayout.HorizontalSlider((float)spaceGravityY, -60f, 30f);
					if (Mathf.Abs((float)spaceGravityY - (float)num22) > 0.001f)
					{
						spaceGravityY = num22;
						SetSpaceGravityY((float)num22);
						selectedSlider = 19;
					}
					if (GUI.Button(new Rect(350f + GUI.skin.label.CalcSize(new GUIContent(" Space Gravity Y: ")).x, num - 4f, 70f, 17f), "RESET"))
					{
						spaceGravityY = 0.0;
						category = 0;
						selectedSlider = -1;
					}
					GUILayout.EndArea();
				}
			}
			GUI.skin.horizontalSliderThumb = _sliderThumbStyle;
			Vector3 localPosition = player.transform.localPosition;
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Position X: " + localPosition.x.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(40f + GUI.skin.label.CalcSize(new GUIContent(" Position X: ")).x, num, 300f, 10f));
				num13 = GUILayout.HorizontalSlider(player.transform.localPosition.x, -20f, 100f);
				GUILayout.EndArea();
			}
			localPosition = player.transform.localPosition;
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Position Y: " + localPosition.y.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(40f + GUI.skin.label.CalcSize(new GUIContent(" Position X: ")).x, num, 300f, 10f));
				num14 = GUILayout.HorizontalSlider(player.transform.localPosition.y, 0f, 500f);
				GUILayout.EndArea();
				if ((float)num13 != player.transform.localPosition.x || (float)num14 != player.transform.localPosition.y)
				{
					TeleportPos((float)num13, (float)num14);
					selectedSlider = -1;
				}
			}
			num += (modObjects[0].enabled ? 26f : 25f);
			GUILayout.Label(" Dio Strength: " + Strength.ToString("0.00"));
			if (showMenu)
			{
				GUILayout.BeginArea(new Rect(34f + GUI.skin.label.CalcSize(new GUIContent(" Dio Strength: ")).x, num, 300f, 10f));
				GUI.skin.horizontalSliderThumb = ((selectedSlider == 22) ? _sliderThumbStyleSelected : _sliderThumbStyle);
				float num23 = GUILayout.HorizontalSlider(Strength, 0.1f, 15f);
				if (num23 != Strength)
				{
					Strength = num23;
					setPlayerStrength(num23);
					selectedSlider = 22;
				}
				GUILayout.EndArea();
				if (GUI.Button(new Rect(340f + GUI.skin.label.CalcSize(new GUIContent(" Dio Strength: ")).x, num - 4f, 65f, 17f), "RESET"))
				{
					Strength = 1f;
					setPlayerStrength(1f);
					selectedSlider = -1;
				}
			}
			if (PlayerPrefs.HasKey("MouseSensitivity"))
			{
				GUILayout.Label(" Mouse Sensitivity: " + PlayerPrefs.GetFloat("MouseSensitivity"));
			}
			for (int i = 0; i < objectDetails.Count; i++)
			{
				GUILayout.Label(" Object " + i + ": " + objectDetails[i]);
			}
			if (mapDebug && mapDebugText.Length > 0)
			{
				GUILayout.Label(" Map Debug: " + mapDebugText);
			}
			GUILayout.EndVertical();
		}
		else
		{
			selectedSlider = -1;
		}
		GUILayout.BeginVertical();
		if (SceneManager.GetActiveScene().name != "Mian" && !MenuTransitions.IsLevelMenuOpen)
		{
			GUILayout.BeginArea(new Rect(5f, (float)currentRes.height - 235f, 450f, 100f));
			GUILayout.Label("Timer options:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				if (timerSelect == 0)
				{
					timerSelect = timer.options.Count - 1;
					timerSelectOption = timer.optionsSelect[timerSelect];
				}
				else
				{
					timerSelect--;
					timerSelectOption = timer.optionsSelect[timerSelect];
				}
			}
			double num24 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(timer.optionsTitle[timerSelect])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			GUI.skin.button.normal.textColor = Color.green;
			GUI.skin.button.hover.textColor = Color.green;
			GUILayout.Button(new string(' ', (int)Math.Floor(num24)) + timer.optionsTitle[timerSelect] + new string(' ', (int)Math.Round(num24)));
			GUI.skin.button.normal.textColor = Color.white;
			GUI.skin.button.hover.textColor = Color.white;
			if (GUILayout.Button("=>"))
			{
				if (timerSelect == timer.options.Count - 1)
				{
					timerSelect = 0;
					timerSelectOption = timer.optionsSelect[timerSelect];
				}
				else
				{
					timerSelect++;
					timerSelectOption = timer.optionsSelect[timerSelect];
				}
			}
			GUILayout.Label(" ");
			if (timer.options[timerSelect].Count > 0)
			{
				if (GUILayout.Button("<="))
				{
					if (timerSelectOption == 0)
					{
						timerSelectOption = timer.options[timerSelect].Count - 1;
					}
					else
					{
						timerSelectOption--;
					}
				}
				num24 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(timer.options[timerSelect][timerSelectOption])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
				GUI.skin.button.normal.textColor = ((timer.optionsSelect[timerSelect] != timerSelectOption) ? Color.white : Color.green);
				GUI.skin.button.hover.textColor = ((timer.optionsSelect[timerSelect] != timerSelectOption) ? Color.white : Color.green);
				if (GUILayout.Button(new string(' ', (int)Math.Floor(num24)) + timer.options[timerSelect][timerSelectOption] + new string(' ', (int)Math.Round(num24))))
				{
					timer.optionsSelect[timerSelect] = timerSelectOption;
					timer.resetCache();
					PlayerPrefs.SetInt(timer.optionsTitle[timerSelect].Trim(), timerSelectOption);
					PlayerPrefs.Save();
				}
				GUI.skin.button.normal.textColor = Color.white;
				GUI.skin.button.hover.textColor = Color.white;
				if (GUILayout.Button("=>"))
				{
					if (timerSelectOption == timer.options[timerSelect].Count - 1)
					{
						timerSelectOption = 0;
					}
					else
					{
						timerSelectOption++;
					}
				}
			}
			else
			{
				GUILayout.Space(225f);
			}
			GUILayout.EndHorizontal();
			GUILayout.EndArea();
		}
		if (SceneManager.GetActiveScene().name != "Mian" && !MenuTransitions.IsLevelMenuOpen)
		{
			if (GUI.Button(new Rect((float)Screen.width - 300f, 25f, 200f, 60f), "Force load main scene"))
			{
				SceneManager.LoadScene("Mian");
			}
			GUILayout.BeginArea(new Rect(5f, (float)currentRes.height - 180f, 225f, 100f));
			GUILayout.Label("Enable/Disable:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				if (optionsSelect == 0)
				{
					optionsSelect = optionsNames.Length - 1;
				}
				else
				{
					optionsSelect--;
				}
			}
			double num25 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(optionsNames[optionsSelect])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			bool flag = false;
			switch (optionsSelect)
			{
			case 0:
				flag = modObjects[0].enabled;
				break;
			case 1:
				flag = modpackEnabled;
				break;
			case 2:
				flag = teleportEnabled;
				break;
			}
			GUI.skin.button.normal.textColor = (flag ? Color.green : Color.white);
			GUI.skin.button.hover.textColor = (flag ? Color.green : Color.white);
			if (GUILayout.Button(new string(' ', (int)Math.Floor(num25)) + optionsNames[optionsSelect] + new string(' ', (int)Math.Round(num25))))
			{
				switch (optionsSelect)
				{
				case 0:
					if (modObjects[0].enabled)
					{
						modObjects[0].UnLoad();
					}
					else
					{
						modObjects[0].Load();
					}
					break;
				case 1:
					modpackEnabled = !modpackEnabled;
					if (!modpackEnabled)
					{
						debugGUIEnabled = false;
					}
					PlayerPrefs.SetInt("ModpackEnabled", (!modpackEnabled) ? 1 : 0);
					PlayerPrefs.Save();
					break;
				case 2:
					teleportEnabled = !teleportEnabled;
					PlayerPrefs.SetInt("TeleportEnabled", (!teleportEnabled) ? 1 : 0);
					PlayerPrefs.Save();
					break;
				}
			}
			GUI.skin.button.normal.textColor = Color.white;
			GUI.skin.button.hover.textColor = Color.white;
			if (GUILayout.Button("=>"))
			{
				if (optionsSelect == optionsNames.Length - 1)
				{
					optionsSelect = 0;
				}
				else
				{
					optionsSelect++;
				}
			}
			GUILayout.EndHorizontal();
			GUILayout.EndArea();
		}
		if ((showMenu && SceneManager.GetActiveScene().name == "Mian" && !menu.activeSelf) || SceneManager.GetActiveScene().name != "Mian")
		{
			if (modSelect == 0)
			{
				modSelect = 1;
			}
			GUILayout.BeginArea(new Rect(5f, (float)currentRes.height - 125f, 225f, 100f));
			GUILayout.BeginVertical();
			GUILayout.Label("Choose mods:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				if (modSelect == 1)
				{
					modSelect = modCount - 1;
					modSelectOption = modObjects[modSelect].option;
				}
				else
				{
					modSelect--;
					modSelectOption = modObjects[modSelect].option;
				}
			}
			double num26 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(modObjects[modSelect].name)).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			GUI.skin.button.normal.textColor = ((!modObjects[modSelect].enabled) ? Color.white : Color.green);
			GUI.skin.button.hover.textColor = ((!modObjects[modSelect].enabled) ? Color.white : Color.green);
			if (GUILayout.Button(new string(' ', Math.Max(1, (int)Math.Floor(num26))) + modObjects[modSelect].name.Substring(0, Math.Min(modObjects[modSelect].name.Length, 20)) + new string(' ', Math.Max(1, (int)Math.Round(num26)))))
			{
				selectedSlider = -1;
				timeModReset = Time.timeSinceLevelLoad;
				if (modObjects[modSelect].enabled)
				{
					modObjects[modSelect].UnLoad();
				}
				else
				{
					modObjects[modSelect].Load();
				}
				if (SceneManager.GetActiveScene().name != "Mian")
				{
					List<string> list = new List<string>();
					for (int j = 0; j < modObjects.Length; j++)
					{
						if (modObjects[j].enabled && modObjects[j].enableSplits)
						{
							list.Add((modObjects[j].options.Count > 0) ? (modObjects[j].name + "[" + modObjects[j].options[modObjects[j].option] + "]") : modObjects[j].name);
						}
					}
					list.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list);
				}
			}
			GUI.skin.button.normal.textColor = Color.white;
			GUI.skin.button.hover.textColor = Color.white;
			if (GUILayout.Button("=>"))
			{
				if (modSelect == modCount - 1)
				{
					modSelect = 1;
					modSelectOption = modObjects[modSelect].option;
				}
				else
				{
					modSelect++;
					modSelectOption = modObjects[modSelect].option;
				}
			}
			GUILayout.EndHorizontal();
			GUILayout.EndVertical();
			GUILayout.EndArea();
			if (modObjects[modSelect].options.Count > 0)
			{
				GUILayout.BeginArea(new Rect(245f, (float)currentRes.height - 125f, 225f, 100f));
				GUILayout.BeginVertical();
				GUILayout.Label((modObjects[modSelect].optionsTitle.Length > 0) ? (modObjects[modSelect].optionsTitle + ":") : "");
				GUILayout.BeginHorizontal();
				if (GUILayout.Button("<="))
				{
					if (modSelectOption == 0)
					{
						modSelectOption = modObjects[modSelect].options.Count - 1;
					}
					else
					{
						modSelectOption--;
					}
				}
				num26 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(modObjects[modSelect].options[modSelectOption])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
				GUI.skin.button.normal.textColor = ((modObjects[modSelect].option != modSelectOption) ? Color.white : Color.green);
				GUI.skin.button.hover.textColor = ((modObjects[modSelect].option != modSelectOption) ? Color.white : Color.green);
				if (GUILayout.Button(new string(' ', Math.Max(1, (int)Math.Floor(num26))) + modObjects[modSelect].options[modSelectOption].Substring(0, Math.Min(modObjects[modSelect].options[modSelectOption].Length, 20)) + new string(' ', Math.Max(1, (int)Math.Round(num26)))))
				{
					selectedSlider = -1;
					modObjects[modSelect].option = modSelectOption;
					timeModReset = Time.timeSinceLevelLoad;
					if (modObjects[modSelect].enabled)
					{
						modObjects[modSelect].Update(0f, player);
					}
				}
				GUI.skin.button.normal.textColor = Color.white;
				GUI.skin.button.hover.textColor = Color.white;
				if (GUILayout.Button("=>"))
				{
					if (modSelectOption == modObjects[modSelect].options.Count - 1)
					{
						modSelectOption = 0;
					}
					else
					{
						modSelectOption++;
					}
				}
				GUILayout.EndHorizontal();
				GUILayout.EndVertical();
				GUILayout.EndArea();
			}
		}
		if (SceneManager.GetActiveScene().name != "Mian" || (showMenu && SceneManager.GetActiveScene().name == "Mian" && !menu.activeSelf))
		{
			GUILayout.BeginArea(new Rect(5f, (float)currentRes.height - 70f, 225f, 100f));
			GUILayout.BeginVertical();
			GUILayout.Label("Choose a map:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				if (mapSelect == 0)
				{
					mapSelect = mapCount - 1;
				}
				else
				{
					mapSelect--;
				}
			}
			double num27 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(mapObjects[mapSelect].name)).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			GUI.skin.button.normal.textColor = ((map != mapSelect) ? Color.white : Color.green);
			GUI.skin.button.hover.textColor = ((map != mapSelect) ? Color.white : Color.green);
			if (GUILayout.Button(new string(' ', (int)Math.Floor(num27)) + mapObjects[mapSelect].name + new string(' ', (int)Math.Round(num27))) && map != mapSelect)
			{
				selectedSlider = -1;
				map = mapSelect;
				if (SceneManager.GetActiveScene().name != "Mian")
				{
					List<string> list2 = new List<string>();
					for (int k = 0; k < modObjects.Length; k++)
					{
						if (modObjects[k].enabled && modObjects[k].enableSplits)
						{
							list2.Add((modObjects[k].options.Count > 0) ? (modObjects[k].name + "[" + modObjects[k].options[modObjects[k].option] + "]") : modObjects[k].name);
						}
					}
					list2.Sort();
					timer.LoadRun(mapObjects[map], categoryNames[category], list2);
				}
				if (SceneManager.GetActiveScene().name == "Mian")
				{
					PlayerPrefs.DeleteKey("NumSaves");
					PlayerPrefs.DeleteKey("SaveGame0");
					PlayerPrefs.DeleteKey("SaveGame1");
					PlayerPrefs.Save();
					SceneManager.LoadScene("Mian");
				}
			}
			GUI.skin.button.normal.textColor = Color.white;
			GUI.skin.button.hover.textColor = Color.white;
			if (GUILayout.Button("=>"))
			{
				if (mapSelect == mapCount - 1)
				{
					mapSelect = 0;
				}
				else
				{
					mapSelect++;
				}
			}
			GUILayout.EndHorizontal();
			GUILayout.EndVertical();
			GUILayout.EndArea();
		}
		if (showMenu && SceneManager.GetActiveScene().name == "Mian" && !menu.activeSelf)
		{
			GUILayout.BeginArea(new Rect(245f, (float)currentRes.height - 70f, 225f, 100f));
			GUILayout.BeginVertical();
			GUILayout.Label("Choose a predefined setting:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				if (categorySelect == 1)
				{
					categorySelect = categoryCount - 1;
				}
				else
				{
					categorySelect--;
				}
			}
			double num28 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(categoryNames[categorySelect])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			GUI.skin.button.normal.textColor = ((category != categorySelect) ? Color.white : Color.green);
			GUI.skin.button.hover.textColor = ((category != categorySelect) ? Color.white : Color.green);
			if (GUILayout.Button(new string(' ', (int)Math.Floor(num28)) + categoryNames[categorySelect] + new string(' ', (int)Math.Round(num28))))
			{
				if (categorySelect == 1)
				{
					if (debugMenuCounter < 4)
					{
						debugMenuCounter++;
					}
					else
					{
						debugMenuCounter = 0;
						debugGUIEnabled = !debugGUIEnabled;
						debugNotifyTime = 2f;
						debugNotifyMessage = (debugGUIEnabled ? "Debug mode enabled" : "Debug mode disabled");
						debugGUI = debugGUIEnabled;
					}
					if (debugTimerCounter == 4)
					{
						timer.debug = !timer.debug;
						debugNotifyTime = 2f;
						debugNotifyMessage = (timer.debug ? "Hitbox disabled" : "Hitbox enabled");
						debugTimerCounter = 0;
					}
					else if (debugTimerCounter % 2 == 0)
					{
						debugTimerCounter++;
					}
					else
					{
						debugTimerCounter = 0;
					}
				}
				else if (categorySelect == 2)
				{
					if (debugTimerCounter % 2 == 1)
					{
						debugTimerCounter++;
					}
					else
					{
						debugTimerCounter = 0;
					}
					debugMenuCounter = 0;
				}
				else
				{
					debugMenuCounter = 0;
					debugTimerCounter = 0;
				}
				setCategory(categorySelect);
				if (sideWay)
				{
					revertGravity(sideway: true);
				}
				selectedSlider = -1;
			}
			GUI.skin.button.normal.textColor = Color.white;
			GUI.skin.button.hover.textColor = Color.white;
			if (GUILayout.Button("=>"))
			{
				if (categorySelect == categoryCount - 1)
				{
					categorySelect = 1;
				}
				else
				{
					categorySelect++;
				}
			}
			GUILayout.EndHorizontal();
			GUILayout.EndVertical();
			GUILayout.EndArea();
			GUILayout.BeginArea(new Rect(485f, (float)currentRes.height - 70f, 225f, 100f));
			GUILayout.BeginVertical();
			GUILayout.Label("Choose where to Teleport:");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("<="))
			{
				teleportSelect = (teleportSelect - 1 + teleportCount) % teleportCount;
			}
			num28 = (130.0 - (double)GUI.skin.label.CalcSize(new GUIContent(teleportNames[teleportSelect])).x) / (2.0 * (double)GUI.skin.label.CalcSize(new GUIContent(" ")).x);
			if (GUILayout.Button(new string(' ', (int)Math.Floor(num28)) + teleportNames[teleportSelect] + new string(' ', (int)Math.Round(num28))) && TeleportMap(mapObjects[map], (teleportSelect + 1) % teleportCount))
			{
				ToggleDebugMenu();
				timeReset = Time.timeSinceLevelLoad;
				selectedSlider = -1;
			}
			if (GUILayout.Button("=>"))
			{
				teleportSelect = (teleportSelect + 1) % teleportCount;
			}
			GUILayout.Label("   ");
			GUILayout.EndHorizontal();
			GUILayout.EndVertical();
			GUILayout.EndArea();
		}
		GUILayout.EndVertical();
		if (SceneManager.GetActiveScene().name == "Mian" && showTimer)
		{
			timer.Display(Time.timeSinceLevelLoad - timeReset);
		}
		else if (timer.optionsSelect[3] > 1 && SceneManager.GetActiveScene().name != "Mian")
		{
			timer.Display();
		}
		GUILayout.BeginArea(new Rect((float)currentRes.width - 1010f, (float)currentRes.height - 400f, 1000f, 400f));
		GUILayout.BeginVertical();
		GUILayout.FlexibleSpace();
		GUIStyle gUIStyle = new GUIStyle(GUI.skin.label);
		gUIStyle.fontSize = (int)((float)currentRes.height * 0.02f);
		gUIStyle.padding = new RectOffset(GUI.skin.label.padding.left, GUI.skin.label.padding.right, 0, 0);
		if (SceneManager.GetActiveScene().name == "Mian")
		{
			string text = categoryNames[category] + (runChanged ? "*" : "");
			GUILayout.BeginHorizontal();
			GUILayout.FlexibleSpace();
			GUILayout.Label(text, gUIStyle);
			GUILayout.EndHorizontal();
			if (Time.timeSinceLevelLoad - timeReset < 7f || Time.timeSinceLevelLoad - timeModReset < 7f)
			{
				for (int l = 0; l < modObjects.Length; l++)
				{
					if (modObjects[l].enabled)
					{
						try
						{
							GUILayout.BeginHorizontal();
							GUILayout.FlexibleSpace();
							text = ((modObjects[l].web.Length > 0) ? ((modObjects[l].options.Count <= 0) ? (modObjects[l].name + " v" + modObjects[l].version + " by " + modObjects[l].author + " (" + modObjects[l].web + ")") : (modObjects[l].name + " [" + modObjects[l].options[modObjects[l].option] + "] v" + modObjects[l].version + " by " + modObjects[l].author + " (" + modObjects[l].web + ")")) : ((modObjects[l].options.Count <= 0) ? (modObjects[l].name + " v" + modObjects[l].version + " by " + modObjects[l].author) : (modObjects[l].name + " [" + modObjects[l].options[modObjects[l].option] + "] v" + modObjects[l].version + " by " + modObjects[l].author)));
							GUILayout.Label(text, gUIStyle);
							GUILayout.EndHorizontal();
						}
						catch (Exception ex)
						{
							Debug.Log(ex.ToString());
						}
					}
				}
			}
			if (map > 0)
			{
				try
				{
					text = ((!(Time.timeSinceLevelLoad < 6f) || mapObjects[map].web.Length <= 0) ? (mapObjects[map].name + " v" + mapObjects[map].version + " by " + mapObjects[map].author) : (mapObjects[map].name + " v" + mapObjects[map].version + " by " + mapObjects[map].author + " (" + mapObjects[map].web + ")"));
					GUILayout.BeginHorizontal();
					GUILayout.FlexibleSpace();
					GUILayout.Label(text, gUIStyle);
					GUILayout.EndHorizontal();
				}
				catch (Exception ex2)
				{
					Debug.Log(ex2.ToString());
				}
			}
		}
		GUILayout.BeginHorizontal();
		GUILayout.FlexibleSpace();
		GUILayout.Label($"Modpack+LevelLoader version {LevelModpackCurrentBuild} by Nameless", gUIStyle);
		GUILayout.EndHorizontal();
		GUILayout.BeginHorizontal();
		GUILayout.FlexibleSpace();
		GUILayout.Label($"MPEnhanced build {build} {buildNames[buildType]} by NoobCock".Replace("  ", " "), gUIStyle);
		GUILayout.EndHorizontal();
		GUILayout.EndVertical();
		GUILayout.EndArea();
		if (SceneManager.GetActiveScene().name != "Mian" && updateManager.updateAvailable && (updateButtonRect.Contains(Event.current.mousePosition) || showChangelog))
		{
			updateManager.showChangelog();
		}
		if (SceneManager.GetActiveScene().name != "Mian" && UpdateavailabletoLevelModpack && (updateButtonRectForModpackandLevel.Contains(Event.current.mousePosition) || showChangelogForModpackandLevel))
		{
			modpackandLevelloaderUpdater.showChangelog();
		}
		if (debugNotifyTime > 0f)
		{
			GUI.Label(new Rect((float)(Screen.width / 2) - GUI.skin.label.CalcSize(new GUIContent(debugNotifyMessage)).x, Screen.height / 2, 200f, 200f), debugNotifyMessage);
		}
		if (!(SceneManager.GetActiveScene().name == "Mian") || !player)
		{
			return;
		}
		mapObjects[map].onGUI(Time.deltaTime, player);
		for (int m = 0; m < modObjects.Length; m++)
		{
			try
			{
				if (modObjects[m].enabled)
				{
					modObjects[m].onGUI(Time.deltaTime, player);
				}
			}
			catch
			{
			}
		}
	}

	public void reapplyGravity()
	{
		Physics2D.gravity = new Vector2((float)gravityX, (float)gravityY);
	}

	public static void restartMap()
	{
		if (!firstrun)
		{
			firstrunInitialize();
			firstrun = true;
		}
		PlayerPrefs.DeleteKey("NumSaves");
		PlayerPrefs.DeleteKey("SaveGame0");
		PlayerPrefs.DeleteKey("SaveGame1");
		PlayerPrefs.Save();
		SceneManager.LoadScene("Mian");
	}

	public void revertGravity(bool sideway, bool apply = true, bool applyX = true, bool applyY = true)
	{
		if (sideway)
		{
			double num = gravityY;
			if (applyY)
			{
				gravityY = gravityX * (double)Mathf.Sin(sideWayDegrees * ((float)Math.PI / 180f)) + gravityY * (double)Mathf.Cos(sideWayDegrees * ((float)Math.PI / 180f));
			}
			if (applyX)
			{
				gravityX = gravityX * (double)Mathf.Cos(sideWayDegrees * ((float)Math.PI / 180f)) - num * (double)Mathf.Sin(sideWayDegrees * ((float)Math.PI / 180f));
			}
		}
		else
		{
			double num2 = gravityY;
			if (applyY)
			{
				gravityY = gravityX * (double)Mathf.Sin((0f - sideWayDegrees) * ((float)Math.PI / 180f)) + gravityY * (double)Mathf.Cos((0f - sideWayDegrees) * ((float)Math.PI / 180f));
			}
			if (applyX)
			{
				gravityX = gravityX * (double)Mathf.Cos((0f - sideWayDegrees) * ((float)Math.PI / 180f)) - num2 * (double)Mathf.Sin((0f - sideWayDegrees) * ((float)Math.PI / 180f));
			}
		}
		if (apply)
		{
			if (reachedSpace)
			{
				Physics2D.gravity = new Vector2((float)spaceGravityX, (float)spaceGravityY);
			}
			else
			{
				Physics2D.gravity = new Vector2((float)gravityX, (float)gravityY);
			}
		}
	}

	public void SetBodyMultiplier(float val)
	{
		if ((bool)player && player.transform.localScale.x != val)
		{
			player.transform.localScale = new Vector3(val, val, val);
			category = 0;
		}
	}

	public void SetCameraDistance(float val)
	{
		if ((bool)Camera.main)
		{
			Camera.main.orthographicSize = val;
			float ratio = val / 5f;
			GameObject.Find("Main Camera").transform.Find("BGCamera").GetComponent<Camera>().fieldOfView = ComputeScaledFOV(20f, ratio);
			GameObject.Find("TreeCam").GetComponent<Camera>().fieldOfView = ComputeScaledFOV(12f, ratio);
			Debug.Log("MainCam Fov" + GameObject.Find("Main Camera").transform.Find("BGCamera").GetComponent<Camera>().fieldOfView);
			Debug.Log("TreeCam Fov" + GameObject.Find("TreeCam").GetComponent<Camera>().fieldOfView);
			if (GameObject.Find("Main Camera").transform.Find("BGCamera").GetComponent<Camera>().fieldOfView >= 50f)
			{
				GameObject.Find("/Main Camera/BGCamera").GetComponent<Camera>().clearFlags = CameraClearFlags.Skybox;
			}
			category = 0;
		}
	}

	public void SetCursorRange(float val)
	{
		try
		{
			if (player != null)
			{
				player.GetComponent<PlayerControl>().cursorRange = val;
			}
			else
			{
				cursorRange = val;
			}
		}
		catch
		{
			cursorRange = val;
		}
		category = 0;
	}

	public void SetGravity(float valX, float valY)
	{
		if (Physics2D.gravity.x != valX || Physics2D.gravity.y != valY)
		{
			Physics2D.gravity = new Vector2(valX, valY);
			category = 0;
		}
	}

	public void SetHammerMultiplier(float val)
	{
		if ((bool)player.transform.Find("Hub") && player.transform.Find("Hub").transform.localScale.x != val)
		{
			player.transform.Find("Hub").transform.localScale = new Vector3(val, val, val);
			category = 0;
		}
	}

	public void SetHammerSlidingBounciness(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<HammerCollisions>().slidingFriction.bounciness != val)
		{
			UnityEngine.Object.FindObjectOfType<HammerCollisions>().slidingFriction.bounciness = val;
			category = 0;
		}
	}

	public void SetHammerSlidingFriction(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<HammerCollisions>().slidingFriction.friction != val)
		{
			UnityEngine.Object.FindObjectOfType<HammerCollisions>().slidingFriction.friction = val;
			category = 0;
		}
	}

	public void SetHammerStaticBounciness(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<HammerCollisions>().staticFriction.bounciness != val)
		{
			UnityEngine.Object.FindObjectOfType<HammerCollisions>().staticFriction.bounciness = val;
			category = 0;
		}
	}

	public void SetHammerStaticFriction(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<HammerCollisions>().staticFriction.friction != val)
		{
			UnityEngine.Object.FindObjectOfType<HammerCollisions>().staticFriction.friction = val;
			category = 0;
		}
	}

	public void SetPotColor(float R, float G, float B, float A)
	{
		try
		{
			player.transform.Find("Pot/Mesh").GetComponent<MeshRenderer>().material.color = new Color(R, G, B, A);
		}
		catch
		{
		}
		PlayerPrefs.SetFloat("ModPotCustomizerRGB_R", R);
		PlayerPrefs.SetFloat("ModPotCustomizerRGB_G", G);
		PlayerPrefs.SetFloat("ModPotCustomizerRGB_B", B);
	}

	public void SetPotGoldness(float goldness)
	{
		if (!((double)goldness >= 0.0))
		{
			return;
		}
		try
		{
			if ((bool)potMat)
			{
				potMat.SetFloat("_Goldness", goldness);
			}
		}
		catch
		{
		}
	}

	public void SetPotRotationFat(bool val)
	{
		if (val && player.GetComponent<HingeJoint2D>().limits.max == 15f)
		{
			JointAngleLimits2D limits = new JointAngleLimits2D
			{
				max = 20.5f,
				min = -20.5f
			};
			player.GetComponent<HingeJoint2D>().limits = limits;
		}
		else if (!val && player.GetComponent<HingeJoint2D>().limits.max == 20.5f)
		{
			JointAngleLimits2D limits2 = new JointAngleLimits2D
			{
				max = 15f,
				min = -15f
			};
			player.GetComponent<HingeJoint2D>().limits = limits2;
		}
	}

	public void SetPotSlidingBounciness(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<PotSounds>().slidingFriction.bounciness != val)
		{
			UnityEngine.Object.FindObjectOfType<PotSounds>().slidingFriction.bounciness = val;
			category = 0;
		}
	}

	public void SetPotSlidingFriction(float val)
	{
		try
		{
			if (UnityEngine.Object.FindObjectOfType<PotSounds>().slidingFriction.friction != val)
			{
				UnityEngine.Object.FindObjectOfType<PotSounds>().slidingFriction.friction = val;
				category = 0;
			}
		}
		catch
		{
		}
	}

	public void SetPotStaticBounciness(float val)
	{
		if (UnityEngine.Object.FindObjectOfType<PotSounds>().staticFriction.bounciness != val)
		{
			UnityEngine.Object.FindObjectOfType<PotSounds>().staticFriction.bounciness = val;
			category = 0;
		}
	}

	public void SetPotStaticFriction(float val)
	{
		try
		{
			if (UnityEngine.Object.FindObjectOfType<PotSounds>().staticFriction.friction != val)
			{
				UnityEngine.Object.FindObjectOfType<PotSounds>().staticFriction.friction = val;
				category = 0;
			}
		}
		catch
		{
		}
	}

	public static float sideGravityX(float x, float y)
	{
		return x * Mathf.Cos(sideWayDegrees * ((float)Math.PI / 180f)) - y * Mathf.Sin(sideWayDegrees * ((float)Math.PI / 180f));
	}

	public static float sideGravityY(float x, float y)
	{
		return x * Mathf.Sin(sideWayDegrees * ((float)Math.PI / 180f)) + y * Mathf.Cos(sideWayDegrees * ((float)Math.PI / 180f));
	}

	public void Teleport(int x)
	{
		modPackManager.Teleport(x);
	}

	public bool TeleportMap(Map map, int k)
	{
		return modPackManager.TeleportMap(map, k);
	}

	public void TeleportPos(float x, float y)
	{
		if ((bool)player)
		{
			player.transform.localPosition = new Vector3(x, y, player.transform.localPosition.z);
			Rigidbody2D[] componentsInChildren = player.GetComponentsInChildren<Rigidbody2D>();
			for (int i = 0; i < componentsInChildren.Length; i++)
			{
				componentsInChildren[i].velocity = new Vector2(0f, 0f);
				componentsInChildren[i].angularVelocity = 0f;
			}
			Camera.main.SendMessage("Teleport", player.transform.localPosition);
		}
	}

	public static void updateMapSplits()
	{
		if (!Base.isDefault)
		{
			map = mapCount;
			mapObjects[map].Load();
		}
		else if (map == mapCount)
		{
			map = 0;
		}
		if (!(SceneManager.GetActiveScene().name != "Mian"))
		{
			return;
		}
		List<string> list = new List<string>();
		for (int i = 0; i < modObjects.Length; i++)
		{
			if (modObjects[i].enabled && modObjects[i].enableSplits)
			{
				list.Add((modObjects[i].options.Count > 0) ? (modObjects[i].name + "[" + modObjects[i].options[modObjects[i].option] + "]") : modObjects[i].name);
			}
		}
		list.Sort();
		timer.LoadRun(mapObjects[map], categoryNames[category], list);
	}

	public void setCategory(int x)
	{
		int num = -1;
		if (x == -1)
		{
			x = category;
		}
		if (x > 0)
		{
			SetPotRotationFat(val: false);
			switch (x)
			{
			case 1:
				firstrunInitialize();
				break;
			case 2:
				hammerMultiplier = 0.67;
				bodyMultiplier = 1.5;
				SetPotRotationFat(val: true);
				break;
			case 3:
				firstrunInitialize();
				bodyMultiplier = 0.5;
				break;
			case 4:
				firstrunInitialize();
				potSlidingFriction = 0.0;
				potStaticFriction = 0.0;
				hammerSlidingFriction = 0.0;
				hammerStaticFriction = 0.0;
				break;
			case 5:
				firstrunInitialize();
				potSlidingFriction = 0.0;
				potStaticFriction = 0.0;
				hammerSlidingFriction = 0.12;
				hammerStaticFriction = 0.12;
				break;
			case 6:
				firstrunInitialize();
				gravityY = -10.0;
				break;
			case 7:
				firstrunInitialize();
				gravityY = -45.0;
				break;
			case 8:
				firstrunInitialize();
				gravityY = 0.0;
				break;
			case 9:
				firstrunInitialize();
				cursorRange = 3.2;
				hammerMultiplier = 0.5;
				break;
			case 10:
				firstrunInitialize();
				gravityY = -10.0;
				cursorRange = 10.5;
				hammerMultiplier = 4.0;
				break;
			case 11:
				firstrunInitialize();
				potSlidingBounciness = 2.0;
				potStaticBounciness = 2.0;
				break;
			case 12:
				firstrunInitialize();
				cameraDistance = 15.0;
				break;
			case 13:
				firstrunInitialize();
				category = 0;
				break;
			}
		}
		SetBodyMultiplier((float)bodyMultiplier);
		SetHammerMultiplier((float)hammerMultiplier);
		SetCursorRange((float)cursorRange);
		SetPotSlidingFriction((float)potSlidingFriction);
		SetPotStaticFriction((float)potStaticFriction);
		SetPotSlidingBounciness((float)potSlidingBounciness);
		SetPotStaticBounciness((float)potStaticBounciness);
		SetHammerSlidingFriction((float)hammerSlidingFriction);
		SetHammerStaticFriction((float)hammerStaticFriction);
		SetHammerSlidingBounciness((float)hammerSlidingBounciness);
		SetHammerStaticBounciness((float)hammerStaticBounciness);
		SetSpaceGravityX((float)spaceGravityX);
		SetSpaceGravityY((float)spaceGravityY);
		setPlayerStrength(Strength);
		if (reachedSpace)
		{
			SetGravity((float)spaceGravityX, (float)spaceGravityY);
		}
		else
		{
			SetGravity((float)gravityX, (float)gravityY);
		}
		SetCameraDistance((float)cameraDistance);
		SetPotColor((float)potColorR, (float)potColorG, (float)potColorB, 1f);
		SetPotGoldness((float)potGoldness);
		if (x >= 0)
		{
			category = x;
		}
		else
		{
			category = num;
		}
	}

	public void SetMap()
	{
		mapObjects[map].Load();
		try
		{
			if (mapObjects[map].teleportSaveStates != null && mapObjects[map].teleportSaveStates.Count > 0)
			{
				teleportNames = new string[mapObjects[map].teleportSaveStates.Count];
				int num = 0;
				foreach (KeyValuePair<string, SaveState> teleportSaveState in mapObjects[map].teleportSaveStates)
				{
					string text = teleportSaveState.Key.ToString();
					if (text.Length > 15)
					{
						text = text.Substring(0, 15);
					}
					if (mapObjects[map].teleportSaveStates.Count > 10)
					{
						teleportNames[num] = "#" + (num + 1) + " " + text;
					}
					else
					{
						teleportNames[num] = "#" + (num + 1) % 10 + " " + text;
					}
					num++;
				}
			}
			else
			{
				teleportNames = new string[10] { "#1 Devil's Chimney", "#2 Slide Skip", "#3 Furniture Skip", "#4 Orange Hell", "#5 Hat Jump", "#6 Anvil Jump", "#7 Boulders", "#8 Bucket", "#9 Ice Mountain", "#0 Tower" };
			}
		}
		catch
		{
			teleportNames = new string[10] { "#1 Devil's Chimney", "#2 Slide Skip", "#3 Furniture Skip", "#4 Orange Hell", "#5 Hat Jump", "#6 Anvil Jump", "#7 Boulders", "#8 Bucket", "#9 Ice Mountain", "#0 Tower" };
		}
		teleportSelect = 0;
		teleportCount = teleportNames.Length;
	}

	public void ToggleDebugMenu()
	{
		objectDetails = new List<string>();
		if (menu.activeSelf)
		{
			showMenu = false;
			return;
		}
		runChanged = true;
		selectedSlider = -1;
		debugMenuCounter = 0;
		showMenu = !showMenu;
		if (showMenu)
		{
			Cursor.lockState = CursorLockMode.None;
			Cursor.visible = true;
			Time.timeScale = 0f;
			if ((bool)player)
			{
				player.SendMessage("Pause");
			}
		}
		else
		{
			Cursor.lockState = CursorLockMode.Locked;
			Cursor.visible = false;
			Time.timeScale = 1f;
			if ((bool)player)
			{
				player.SendMessage("UnPause");
			}
		}
	}

	static SettingsManager()
	{
		bodyMultiplier = 1.0;
		hammerMultiplier = 1.0;
		gravityY = -30.0;
		build = "251020";
		cameraDistance = 5.0;
		potSlidingFriction = 0.3;
		potStaticFriction = 0.8;
		potSlidingBounciness = 0.0;
		potStaticBounciness = 0.0;
		hammerSlidingFriction = 0.7;
		hammerStaticFriction = 1.0;
		hammerSlidingBounciness = 0.0;
		hammerStaticBounciness = 0.0;
		cursorRange = 3.5;
		potColorR = 1.0;
		potColorG = 1.0;
		potColorB = 1.0;
		updateManager = new UpdateManager();
		modpackLoad = false;
		buildNames = new string[4] { "", "Nightly", "Alpha", "Beta" };
		buildType = 1;
		LevelModpackCurrentBuild = "3.3";
		spaceGravityX = 0.0;
		spaceGravityY = 0.0;
		Strength = 1f;
	}

	public void GetChilds(GameObject gameObject)
	{
		foreach (Transform item in gameObject.transform)
		{
			string text;
			try
			{
				text = item.gameObject.GetComponent<MeshRenderer>().ToString();
			}
			catch
			{
				text = "None";
			}
			clipboardText.Add(item.name + " [Pos: " + item.gameObject.transform.localPosition.ToString() + item.gameObject.transform.position.ToString() + "] [Layer: " + item.gameObject.layer + "] [Static: " + item.gameObject.isStatic.ToString() + "] [Mesh: " + text + "] [Parent: " + (item.gameObject.transform.parent ? item.gameObject.transform.parent.name : "None") + "]");
			GetChilds(item.gameObject);
			if (Input.GetKey(KeyCode.Delete))
			{
				UnityEngine.Object.Destroy(item.gameObject);
			}
		}
	}

	public void CheckForModpackandLevelLoaderUpdate()
	{
		WebClient webClient = new WebClient();
		try
		{
			if (!webClient.DownloadString("https://pastebin.com/raw/x8kA0idy").Contains(LevelModpackCurrentBuild))
			{
				LevelModpackCloudbuild = webClient.DownloadString("https://pastebin.com/raw/x8kA0idy").ToString();
				modpackandLevelloaderUpdater.FetChDownloadURL();
				UpdateavailabletoLevelModpack = true;
				modpackandLevelloaderUpdater.DownloadChangeLog();
				string text = "GettingOverIt_Data\\Managed\\";
				if (File.Exists(text + "Oxide.GettingOverItMP.dll"))
				{
					File.Delete(text + "Oxide.GettingOverItMP.dll");
				}
			}
		}
		catch
		{
		}
	}

	public static void firstrunInitialize()
	{
		hammerMultiplier = 1.0;
		bodyMultiplier = 1.0;
		cursorRange = 3.5;
		potSlidingFriction = 0.3;
		potStaticFriction = 0.8;
		hammerSlidingFriction = 0.7;
		hammerStaticFriction = 1.0;
		potSlidingBounciness = 0.0;
		potStaticBounciness = 0.0;
		hammerSlidingBounciness = 0.0;
		hammerStaticBounciness = 0.0;
		gravityX = 0.0;
		gravityY = -30.0;
		cameraDistance = 5.0;
		spaceGravityX = 0.0;
		spaceGravityY = 0.0;
		Strength = 1f;
	}

	public void SetSpaceGravityX(float val)
	{
		if (spaceGravityX != (double)val)
		{
			spaceGravityX = val;
			category = 0;
		}
	}

	public void SetSpaceGravityY(float val)
	{
		if (spaceGravityY != (double)val)
		{
			spaceGravityY = val;
			category = 0;
		}
	}

	public void setPlayerStrength(float targetStrength)
	{
		PlayerControl playerControl = (PlayerControl)EXTEN0.GetObjectOfType<PlayerControl>();
		JointTranslationLimits2D limits = playerControl.sj.limits;
		limits.min = playerControl.sj.limits.min;
		playerControl.sj.limits = limits;
		playerControl.cursorRange = 3.5f;
		JointMotor2D fieldByName = EXTEN1.GetFieldByName<JointMotor2D>(playerControl, "motor");
		fieldByName.maxMotorTorque = 10000f * targetStrength;
		EXTEN1.SetFieldByName(playerControl, "motor", fieldByName);
		fieldByName = EXTEN1.GetFieldByName<JointMotor2D>(playerControl, "slider");
		fieldByName.maxMotorTorque = 10000f * targetStrength;
		EXTEN1.SetFieldByName(playerControl, "slider", fieldByName);
	}

	private float ComputeScaledFOV(float baseFOV, float ratio)
	{
		float num = baseFOV * ((float)Math.PI / 180f);
		return 2f * Mathf.Atan(Mathf.Tan(num / 2f) * ratio) * 57.29578f;
	}
}
