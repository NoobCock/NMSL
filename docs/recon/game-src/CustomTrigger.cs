using System.Linq;
using GOILevelImporter;
using GOILevelImporter.Components;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

[RequireComponent(typeof(Collider2D))]
public class CustomTrigger : MonoBehaviour
{
	public enum Trigger
	{
		Reset = 0,
		Teleport = 1,
		Finish = 2,
		Playsound = 3,
		Event = 5,
		Animation = 4,
		SwitchScene = 6
	}

	public enum DetectMode
	{
		PlayerOnly,
		PlayerAndProps,
		PropsOnly,
		SpecificProp
	}

	public Trigger TriggerType;

	public bool Mode;

	public Vector3 Destination;

	public AudioSource source;

	public AudioClip Sound;

	private bool EnableCredits;

	public UnityEvent TriggerEvent;

	public Animation animation;

	public string anim;

	public DetectMode Detect;

	public GameObject[] TargetProp;

	private void Reset()
	{
		Destination = base.transform.position;
	}

	private void OnDrawGizmos()
	{
		if (TriggerType == Trigger.Teleport)
		{
			Gizmos.color = Color.red;
			Gizmos.DrawSphere(Destination, 0.25f);
		}
	}

	private void Start()
	{
		if (TriggerType == Trigger.Playsound)
		{
			source = base.gameObject.GetComponent<AudioSource>();
			if (source == null)
			{
				source = (AudioSource)base.gameObject.AddComponent(typeof(AudioSource));
			}
		}
	}

	private void OnTriggerEnter2D(Collider2D col)
	{
		if (LevelLoader.Loading || (col.gameObject.layer != 8 && Detect == DetectMode.PlayerOnly) || (col.gameObject.layer == 8 && Detect == DetectMode.PropsOnly) || (Detect == DetectMode.SpecificProp && !TargetProp.Contains(col.gameObject)))
		{
			return;
		}
		switch (TriggerType)
		{
		case Trigger.Reset:
			LevelLoader.Instance.Reload();
			break;
		case Trigger.Teleport:
			ComponentHelper.Instance.Teleport(Destination);
			if (!Mode)
			{
				Rigidbody2D component = ComponentHelper.Instance.player.GetComponent<Rigidbody2D>();
				if (component != null)
				{
					component.velocity = Vector2.zero;
				}
			}
			break;
		case Trigger.Finish:
		{
			MonoBehaviour.print("Finished");
			PlayerPrefs.SetFloat("LastTime", Object.FindObjectOfType<Narrator>().timePlayedThisGame);
			PlayerPrefs.DeleteKey("NumSaves");
			PlayerPrefs.DeleteKey("SaveGame0");
			PlayerPrefs.DeleteKey("SaveGame1");
			PlayerPrefs.DeleteKey("targetScene");
			int num = PlayerPrefs.GetInt("NumWins");
			num++;
			PlayerPrefs.SetInt("NumWins", num);
			Debug.Log("Game Done, deleting saves");
			PlayerPrefs.Save();
			SceneManager.LoadScene("Reward Loader");
			break;
		}
		case Trigger.Playsound:
			if (!source.isPlaying)
			{
				source.PlayOneShot(Sound);
			}
			if (Mode)
			{
				Collider2D[] components = GetComponents<Collider2D>();
				for (int i = 0; i < components.Length; i++)
				{
					components[i].enabled = false;
				}
			}
			break;
		case Trigger.Animation:
			if (!string.IsNullOrEmpty(anim))
			{
				animation.Play(anim);
			}
			else
			{
				animation.Play();
			}
			break;
		case Trigger.Event:
			TriggerEvent.Invoke();
			break;
		case Trigger.SwitchScene:
			PlayerPrefs.SetString("targetScene", anim);
			PlayerPrefs.SetString("targetSceneLevel", Base.levelPath);
			LevelLoader.targetScene = anim;
			LevelLoader.Instance.Reload(currentScene: true);
			break;
		}
	}
}
