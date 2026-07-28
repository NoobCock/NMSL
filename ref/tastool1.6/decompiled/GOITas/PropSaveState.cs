using UnityEngine;

namespace GOITas;

public class PropSaveState
{
	public Vector3 position { get; set; }

	public Quaternion qrot { get; set; }

	public float rotation { get; set; }

	public Vector2 velocity { get; set; }

	public float angularVelocity { get; set; }
}
