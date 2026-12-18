using UnityEngine;

namespace Rubickanov.Characters
{
    /// <summary>
    /// Reads an upright body's pose for its ragdoll late in the frame, after the game's LateUpdate work on the bones
    /// at the default order (arms reaching for held things, poses laid over the rig): a fall and a shell go on from
    /// the pose drawn, not the clip's under it. Added by <see cref="CharacterRagdoll"/>; work that only dresses the
    /// drawing, which a fall should not take, goes after it.
    /// </summary>
    [DefaultExecutionOrder(30000)]
    [AddComponentMenu("")]
    public sealed class RagdollPoseRead : MonoBehaviour
    {
        internal CharacterRagdoll Owner;

        private void LateUpdate()
        {
            if (Owner != null)
            {
                Owner.ReadUprightPose();
            }
        }
    }
}
