using UnityEngine;

namespace ApproachStudy
{
    /// <summary>
    /// Added automatically to the model's Animator object. Receives the walk animation's 'Footstep' Animation Events
    /// and passes them to the ApproachCharacter, which plays the footstep sound. You don't add this yourself.
    /// </summary>
    [AddComponentMenu("")]
    public class FootstepEventRelay : MonoBehaviour
    {
        [HideInInspector] public ApproachCharacter character;

        /// <summary>Animation Event target. Set the event's Function to 'Footstep'.</summary>
        public void Footstep()
        {
            if (character != null) character.OnAnimationFootstep();
        }
    }
}
