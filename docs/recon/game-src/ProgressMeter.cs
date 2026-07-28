using System.Collections.Generic;
using FluffyUnderware.Curvy;
using UnityEngine;

public class ProgressMeter : MonoBehaviour
{
	private CurvySpline spline;

	public Transform player;

	public float progress;

	public float currentTF;

	private float lastSlowProgress;

	private float lastFastProgress;

	private float newDeltaFastProgress;

	private float newDeltaSlowProgress;

	private float averageFastDelta;

	private float averageSlowDelta;

	private int secondsToWatch = 60;

	private int framesToWatch = 120;

	private float secs;

	private List<float> deltaSlowProgress;

	private List<float> deltaFastProgress;

	private float lossThreshold = -0.24f;

	private float progressThreshold = 0.15f;

	private float secondsUntilNewProgressThreshold = 90f;

	private bool paused;

	public Narrator narrator;

	private void Start()
	{
		paused = false;
		spline = GetComponent<CurvySpline>();
		deltaFastProgress = new List<float>();
		deltaSlowProgress = new List<float>();
		newDeltaFastProgress = 0f;
		newDeltaSlowProgress = 0f;
		averageFastDelta = 0f;
		averageSlowDelta = 0f;
		secs = 0f;
		for (int i = 0; i < secondsToWatch; i++)
		{
			deltaSlowProgress.Add(progressThreshold * (float)secondsToWatch);
		}
		for (int j = 0; j < framesToWatch; j++)
		{
			deltaFastProgress.Add(0f);
		}
		lastSlowProgress = 0f;
		lastFastProgress = 0f;
		secs = 1f;
	}

	private void LateUpdate()
	{
		if (spline.Count == 0)
		{
			spline.Refresh();
		}
		currentTF = spline.GetNearestPointTF(player.position);
		if (paused)
		{
			return;
		}
		secs += Time.deltaTime;
		progress = spline.TFToDistance(currentTF);
		narrator.SendMessage("UpdateDistance", progress);
		newDeltaFastProgress = progress - lastFastProgress;
		deltaFastProgress.RemoveAt(0);
		deltaFastProgress.Add(newDeltaFastProgress);
		averageFastDelta = 0f;
		foreach (float item in deltaFastProgress)
		{
			averageFastDelta += item;
		}
		averageFastDelta /= framesToWatch;
		lastFastProgress = progress;
		if (secs >= 1f)
		{
			secs = 0f;
			newDeltaSlowProgress = Mathf.Max(-100f, progress - lastSlowProgress);
			deltaSlowProgress.RemoveAt(0);
			deltaSlowProgress.Add(newDeltaSlowProgress);
			averageSlowDelta = 0f;
			foreach (float item2 in deltaSlowProgress)
			{
				averageSlowDelta += item2;
			}
			averageSlowDelta /= secondsToWatch;
			lastSlowProgress = progress;
			if (averageFastDelta > lossThreshold && averageSlowDelta < progressThreshold)
			{
				narrator.SendMessage("SlowProgress");
				ResetSlowProgress();
			}
		}
		if (averageFastDelta < lossThreshold)
		{
			narrator.SendMessage("FastRetreat");
			for (int i = 0; i < deltaFastProgress.Count; i++)
			{
				deltaFastProgress[i] = 0f;
			}
			ResetSlowProgress();
		}
	}

	public void Pause(bool shouldPause)
	{
		paused = shouldPause;
	}

	private void ResetSlowProgress()
	{
		for (int i = 0; i < deltaSlowProgress.Count; i++)
		{
			deltaSlowProgress[i] = progressThreshold * (float)secondsToWatch;
		}
	}
}
