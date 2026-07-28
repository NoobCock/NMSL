using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

public class MapDefault : Map
{
	public string name { get; }

	public string version { get; }

	public string author { get; }

	public string web { get; }

	public Dictionary<string, Rect> splits { get; }

	public Dictionary<string, Rect> splitsSideways { get; }

	public Dictionary<string, SaveState> teleportSaveStates { get; set; }

	public bool Load()
	{
		try
		{
			updateConfig(name);
		}
		catch
		{
		}
		return true;
	}

	public MapDefault()
	{
		name = "Default";
		version = "1.0";
		author = "Bennett Foddy";
		web = "www.foddy.net";
		splits = new Dictionary<string, Rect>();
		splits.Add("Tutorial", new Rect(-12f, 7f, 4f, 15f));
		splits.Add("Devil's Chimney", new Rect(24f, 82f, 4f, 14f));
		splits.Add("Slide Skip", new Rect(12f, 123f, 6f, 5f));
		splits.Add("Furniture", new Rect(4f, 162f, 2f, 5f));
		splits.Add("Orange Hell", new Rect(18f, 216f, 6f, 14f));
		splits.Add("Anvil Jump", new Rect(73f, 249f, 4f, 10f));
		splits.Add("Bucket Jump", new Rect(18f, 281f, 4f, 14f));
		splits.Add("Ice Mountain", new Rect(42f, 317f, 4f, 14f));
		splits.Add("Tower", new Rect(0f, 359f, 200f, 2f));
		splits.Add("Space", new Rect(0f, 470f, 200f, 2f));
		splitsSideways = new Dictionary<string, Rect>();
		splitsSideways.Add("Tutorial", new Rect(-12f, 7f, 4f, 25f));
		splitsSideways.Add("Devil's Chimney", new Rect(24f, 82f, 4f, 17f));
		splitsSideways.Add("Slide Skip", new Rect(12f, 123f, 6f, 5f));
		splitsSideways.Add("Furniture", new Rect(4f, 162f, 2f, 5f));
		splitsSideways.Add("Orange Hell", new Rect(18f, 216f, 6f, 16f));
		splitsSideways.Add("Anvil Jump", new Rect(73f, 249f, 4f, 30f));
		splitsSideways.Add("Bucket Jump", new Rect(18f, 281f, 200f, 8f));
		splitsSideways.Add("Ice Mountain", new Rect(42f, 317f, 200f, 8f));
		splitsSideways.Add("Tower", new Rect(0f, 359f, 200f, 2f));
		splitsSideways.Add("Space", new Rect(0f, 470f, 200f, 2f));
	}

	public bool UnLoad()
	{
		return true;
	}

	public string Update(float deltaTime, GameObject player)
	{
		return "";
	}

	private void updateConfig(string level)
	{
		string path = $"modpack\\maps\\{level}.mpc";
		if (!File.Exists(path))
		{
			return;
		}
		try
		{
			string value = File.ReadAllText(path);
			MapTools.MapConfig mapConfig = new MapTools.MapConfig
			{
				SaveStates = new Dictionary<string, MapTools.TeleportSaveState>()
			};
			try
			{
				Dictionary<string, object> dictionary = JsonConvert.DeserializeObject<Dictionary<string, object>>(value);
				if (dictionary.ContainsKey("SaveStates"))
				{
					foreach (KeyValuePair<string, Dictionary<string, object>> item in JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, object>>>(dictionary["SaveStates"].ToString()))
					{
						MapTools.TeleportSaveState teleportSaveState = new MapTools.TeleportSaveState();
						try
						{
							teleportSaveState.hingePos = (item.Value.ContainsKey("hingePos") ? Convert.ToSingle(item.Value["hingePos"]) : 0f);
							teleportSaveState.sliderPos = (item.Value.ContainsKey("sliderPos") ? Convert.ToSingle(item.Value["sliderPos"]) : 0f);
							teleportSaveState.camPos = (item.Value.ContainsKey("camPos") ? JsonConvert.DeserializeObject<float[]>(item.Value["camPos"].ToString()) : new float[3]);
							teleportSaveState.playerPos = (item.Value.ContainsKey("playerPos") ? JsonConvert.DeserializeObject<float[]>(item.Value["playerPos"].ToString()) : new float[3]);
							teleportSaveState.playerRot = (item.Value.ContainsKey("playerRot") ? JsonConvert.DeserializeObject<float[]>(item.Value["playerRot"].ToString()) : new float[3]);
							teleportSaveState.rbPositions = (item.Value.ContainsKey("rbPositions") ? JsonConvert.DeserializeObject<float[][]>(item.Value["rbPositions"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
							teleportSaveState.rbAngles = (item.Value.ContainsKey("rbAngles") ? JsonConvert.DeserializeObject<float[]>(item.Value["rbAngles"].ToString()) : new float[6]);
							if (item.Value.ContainsKey("VelocityData"))
							{
								string text = DeobfuscateVelocityData(item.Value["VelocityData"].ToString());
								if (text != null)
								{
									Dictionary<string, object> dictionary2 = JsonConvert.DeserializeObject<Dictionary<string, object>>(text);
									teleportSaveState.hingeVel = (dictionary2.ContainsKey("hingeVel") ? Convert.ToSingle(dictionary2["hingeVel"]) : 0f);
									teleportSaveState.sliderVel = (dictionary2.ContainsKey("sliderVel") ? Convert.ToSingle(dictionary2["sliderVel"]) : 0f);
									teleportSaveState.rbLinearVelocities = (dictionary2.ContainsKey("rbLinearVelocities") ? JsonConvert.DeserializeObject<float[][]>(dictionary2["rbLinearVelocities"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
									teleportSaveState.rbAngularVelocities = (dictionary2.ContainsKey("rbAngularVelocities") ? JsonConvert.DeserializeObject<float[]>(dictionary2["rbAngularVelocities"].ToString()) : new float[6]);
								}
								else
								{
									teleportSaveState.hingeVel = 0f;
									teleportSaveState.sliderVel = 0f;
									teleportSaveState.rbLinearVelocities = Enumerable.Repeat(new float[2], 6).ToArray();
									teleportSaveState.rbAngularVelocities = new float[6];
								}
							}
							else
							{
								teleportSaveState.hingeVel = (item.Value.ContainsKey("hingeVel") ? Convert.ToSingle(item.Value["hingeVel"]) : 0f);
								teleportSaveState.sliderVel = (item.Value.ContainsKey("sliderVel") ? Convert.ToSingle(item.Value["sliderVel"]) : 0f);
								teleportSaveState.rbLinearVelocities = (item.Value.ContainsKey("rbLinearVelocities") ? JsonConvert.DeserializeObject<float[][]>(item.Value["rbLinearVelocities"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
								teleportSaveState.rbAngularVelocities = (item.Value.ContainsKey("rbAngularVelocities") ? JsonConvert.DeserializeObject<float[]>(item.Value["rbAngularVelocities"].ToString()) : new float[6]);
							}
							mapConfig.SaveStates.Add(item.Key, teleportSaveState);
						}
						catch (Exception ex)
						{
							Debug.LogError("Failed to process savestate " + item.Key + ": " + ex.Message);
						}
					}
				}
				else
				{
					MapTools.TeleportSaveState teleportSaveState2 = new MapTools.TeleportSaveState();
					try
					{
						teleportSaveState2.hingePos = (dictionary.ContainsKey("hingePos") ? Convert.ToSingle(dictionary["hingePos"]) : 0f);
						teleportSaveState2.sliderPos = (dictionary.ContainsKey("sliderPos") ? Convert.ToSingle(dictionary["sliderPos"]) : 0f);
						teleportSaveState2.camPos = (dictionary.ContainsKey("camPos") ? JsonConvert.DeserializeObject<float[]>(dictionary["camPos"].ToString()) : new float[3]);
						teleportSaveState2.playerPos = (dictionary.ContainsKey("playerPos") ? JsonConvert.DeserializeObject<float[]>(dictionary["playerPos"].ToString()) : new float[3]);
						teleportSaveState2.playerRot = (dictionary.ContainsKey("playerRot") ? JsonConvert.DeserializeObject<float[]>(dictionary["playerRot"].ToString()) : new float[3]);
						teleportSaveState2.rbPositions = (dictionary.ContainsKey("rbPositions") ? JsonConvert.DeserializeObject<float[][]>(dictionary["rbPositions"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
						teleportSaveState2.rbAngles = (dictionary.ContainsKey("rbAngles") ? JsonConvert.DeserializeObject<float[]>(dictionary["rbAngles"].ToString()) : new float[6]);
						if (dictionary.ContainsKey("VelocityData"))
						{
							string text2 = DeobfuscateVelocityData(dictionary["VelocityData"].ToString());
							if (text2 != null)
							{
								Dictionary<string, object> dictionary3 = JsonConvert.DeserializeObject<Dictionary<string, object>>(text2);
								teleportSaveState2.hingeVel = (dictionary3.ContainsKey("hingeVel") ? Convert.ToSingle(dictionary3["hingeVel"]) : 0f);
								teleportSaveState2.sliderVel = (dictionary3.ContainsKey("sliderVel") ? Convert.ToSingle(dictionary3["sliderVel"]) : 0f);
								teleportSaveState2.rbLinearVelocities = (dictionary3.ContainsKey("rbLinearVelocities") ? JsonConvert.DeserializeObject<float[][]>(dictionary3["rbLinearVelocities"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
								teleportSaveState2.rbAngularVelocities = (dictionary3.ContainsKey("rbAngularVelocities") ? JsonConvert.DeserializeObject<float[]>(dictionary3["rbAngularVelocities"].ToString()) : new float[6]);
							}
							else
							{
								teleportSaveState2.hingeVel = 0f;
								teleportSaveState2.sliderVel = 0f;
								teleportSaveState2.rbLinearVelocities = Enumerable.Repeat(new float[2], 6).ToArray();
								teleportSaveState2.rbAngularVelocities = new float[6];
							}
						}
						else
						{
							teleportSaveState2.hingeVel = (dictionary.ContainsKey("hingeVel") ? Convert.ToSingle(dictionary["hingeVel"]) : 0f);
							teleportSaveState2.sliderVel = (dictionary.ContainsKey("sliderVel") ? Convert.ToSingle(dictionary["sliderVel"]) : 0f);
							teleportSaveState2.rbLinearVelocities = (dictionary.ContainsKey("rbLinearVelocities") ? JsonConvert.DeserializeObject<float[][]>(dictionary["rbLinearVelocities"].ToString()) : Enumerable.Repeat(new float[2], 6).ToArray());
							teleportSaveState2.rbAngularVelocities = (dictionary.ContainsKey("rbAngularVelocities") ? JsonConvert.DeserializeObject<float[]>(dictionary["rbAngularVelocities"].ToString()) : new float[6]);
						}
						mapConfig.SaveStates.Add("Custom", teleportSaveState2);
					}
					catch (Exception ex2)
					{
						Debug.LogError("Failed to process single savestate: " + ex2.Message);
					}
				}
			}
			catch
			{
				mapConfig = JsonConvert.DeserializeObject<MapTools.MapConfig>(value);
			}
			try
			{
				if (mapConfig.SaveStates == null || mapConfig.SaveStates.Count <= 0)
				{
					return;
				}
				teleportSaveStates = new Dictionary<string, SaveState>();
				foreach (KeyValuePair<string, MapTools.TeleportSaveState> saveState in mapConfig.SaveStates)
				{
					SaveState obj2 = new SaveState
					{
						hingePos = saveState.Value.hingePos,
						hingeVel = saveState.Value.hingeVel,
						sliderPos = saveState.Value.sliderPos,
						sliderVel = saveState.Value.sliderVel,
						camPos = ((saveState.Value.camPos != null && saveState.Value.camPos.Length >= 3) ? new Vector3(saveState.Value.camPos[0], saveState.Value.camPos[1], saveState.Value.camPos[2]) : Vector3.zero),
						playerPos = ((saveState.Value.playerPos != null && saveState.Value.playerPos.Length >= 3) ? new Vector3(saveState.Value.playerPos[0], saveState.Value.playerPos[1], saveState.Value.playerPos[2]) : Vector3.zero),
						playerRot = ((saveState.Value.playerRot != null && saveState.Value.playerRot.Length >= 3) ? Quaternion.Euler(saveState.Value.playerRot[0], saveState.Value.playerRot[1], saveState.Value.playerRot[2]) : Quaternion.identity)
					};
					Vector2[] rbLinearVelocities = ((saveState.Value.rbLinearVelocities != null && saveState.Value.rbLinearVelocities.Length >= 6) ? (from v in saveState.Value.rbLinearVelocities.Take(6)
						select (v == null || v.Length < 2) ? Vector2.zero : new Vector2(v[0], v[1])).ToArray() : Enumerable.Repeat(Vector2.zero, 6).ToArray());
					obj2.rbLinearVelocities = rbLinearVelocities;
					obj2.rbAngularVelocities = ((saveState.Value.rbAngularVelocities != null && saveState.Value.rbAngularVelocities.Length >= 6) ? saveState.Value.rbAngularVelocities.Take(6).ToArray() : new float[6]);
					Vector2[] rbPositions = ((saveState.Value.rbPositions != null && saveState.Value.rbPositions.Length >= 6) ? (from p in saveState.Value.rbPositions.Take(6)
						select (p == null || p.Length < 2) ? Vector2.zero : new Vector2(p[0], p[1])).ToArray() : Enumerable.Repeat(Vector2.zero, 6).ToArray());
					obj2.rbPositions = rbPositions;
					obj2.rbAngles = ((saveState.Value.rbAngles != null && saveState.Value.rbAngles.Length >= 6) ? saveState.Value.rbAngles.Take(6).ToArray() : new float[6]);
					SaveState value2 = obj2;
					teleportSaveStates.Add(saveState.Key, value2);
				}
			}
			catch (Exception ex3)
			{
				Debug.LogError("Failed to process savestates from .mpc file: " + ex3.Message);
			}
		}
		catch (Exception ex4)
		{
			Debug.LogError("Failed to read .mpc file: " + ex4.Message);
		}
	}

	public string FixedUpdate(float deltaTime, GameObject player)
	{
		return "";
	}

	public string onGUI(float deltaTime, GameObject player)
	{
		return "";
	}

	private string DeobfuscateVelocityData(string base64)
	{
		try
		{
			byte[] bytes = Encoding.UTF8.GetBytes("GettingOverItKey");
			byte[] array = Convert.FromBase64String(base64);
			for (int i = 0; i < array.Length; i++)
			{
				int num = i;
				array[num] ^= bytes[i % bytes.Length];
			}
			return Encoding.UTF8.GetString(array);
		}
		catch
		{
			Debug.LogError("Failed to deobfuscate velocity data.");
			return null;
		}
	}
}
