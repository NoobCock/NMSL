using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Applies pot/handle pose before PoseControl.LateUpdate so joints + grip IK
    /// see the correct hammer chain. A second component
    /// (<see cref="GhostArmStabilizer"/>) runs after PoseControl to stop
    /// forearm stretch / elbow spiral at extreme hammer angles.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class GhostPoseDriver : MonoBehaviour
    {
        internal GhostRenderer Owner;

        private void Update()
        {
            if (Owner != null)
                Owner.ApplyPendingPoseEarly();
        }

        private void LateUpdate()
        {
            if (Owner != null)
                Owner.ApplyPendingPoseLate();
        }
    }

    /// <summary>
    /// Runs after PoseControl (order 0) to re-drive animator Angle/Extension from
    /// geometry and re-solve elbow→hand without allowing the skinned forearm to
    /// stretch when the grip is out of reach or FromToRotation would spiral.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class GhostArmStabilizer : MonoBehaviour
    {
        internal GhostRenderer Owner;

        private void LateUpdate()
        {
            if (Owner != null)
                Owner.StabilizeArmsAfterIk();
        }
    }
}
