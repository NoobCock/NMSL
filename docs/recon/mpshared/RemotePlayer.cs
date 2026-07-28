using UnityEngine;

namespace GOILauncher.Multiplayer.Shared.Game;

public class RemotePlayer : PlayerBase
{
	private float _timer;

	public int Id { get; set; }

	public string Name { get; set; }

	public RuntimePlatform Platform { get; set; }

	public void LateUpdate()
	{
		if (base.NextMove != null)
		{
			_timer += Time.deltaTime;
			if (_timer <= 1f / 60f)
			{
				ApplyMove(_timer / (1f / 60f));
				return;
			}
			_timer -= 1f / 60f;
			ApplyMove(base.NextMove);
			base.Move = base.NextMove;
			base.NextMove = null;
		}
	}

	public void OnGUI()
	{
		Vector2 vector = Camera.current.WorldToScreenPoint(base.transform.position + base.transform.up * 1.5f);
		vector.y = (float)Screen.height - vector.y;
		GUIContent gUIContent = new GUIContent($"[{Id}][{Platform}]{Name}");
		Vector2 vector2 = GUI.skin.label.CalcSize(gUIContent);
		if (vector.x < 0f || vector.y < 0f || vector.x >= (float)Screen.width || vector.y >= (float)Screen.height)
		{
			Vector3 position = Camera.main.transform.position;
			position.z = 0f;
			gUIContent.text += $" ({Vector3.Distance(position, base.transform.position):0.0}m)";
			vector2 = GUI.skin.label.CalcSize(gUIContent);
			vector.x = Mathf.Clamp(vector.x, vector2.x / 2f, (float)Screen.width - vector2.x / 2f);
			vector.y = Mathf.Clamp(vector.y, vector2.y / 2f, (float)Screen.height - vector2.y / 2f);
		}
		Rect rect = new Rect(vector.x - vector2.x / 2f, vector.y - vector2.y / 2f, vector2.x, vector2.y);
		Rect position2 = new Rect(rect);
		position2.position += Vector2.one;
		Color color = GUI.color;
		GUI.color = Color.black;
		GUI.Label(position2, gUIContent);
		GUI.color = Color.white;
		GUI.Label(rect, gUIContent);
		GUI.color = color;
	}

	private void ApplyMove(float t)
	{
		base.Player.position = Vector3.Lerp(base.Move.PlayerPosition, base.NextMove.PlayerPosition, t);
		base.transform.rotation = Quaternion.Slerp(base.Move.PlayerRotation, base.NextMove.PlayerRotation, t);
		base.Handle.position = Vector3.Lerp(base.Move.HandlePosition, base.NextMove.HandlePosition, t);
		base.Handle.rotation = Quaternion.Slerp(base.Move.HandleRotation, base.NextMove.HandleRotation, t);
		base.Slider.position = Vector3.Lerp(base.Move.SliderPosition, base.NextMove.SliderPosition, t);
		base.Slider.rotation = Quaternion.Slerp(base.Move.SliderRotation, base.NextMove.SliderRotation, t);
	}

	public override void SetNextMove(Move move)
	{
		base.NextMove = move;
		ApplyMove(move);
		_timer = 0f;
	}
}
