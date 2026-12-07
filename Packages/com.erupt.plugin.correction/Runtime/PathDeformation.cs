using UnityEngine;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// How a push fades once the user lets go: the arm does not jump back to the recorded
    /// path, it eases back over the recovery time. The share of the push that is left follows
    /// a raised cosine, so the path leaves the push and rejoins the recording without a corner.
    /// </summary>
    public static class PathDeformation
    {
        /// <summary>
        /// The share of a push that is left <paramref name="elapsedSeconds"/> after it was let
        /// go of: 1 at that moment, 0 from <paramref name="recoverySeconds"/> on.
        /// </summary>
        public static float Remaining(float elapsedSeconds, float recoverySeconds)
        {
            if (elapsedSeconds <= 0f) return 1f;
            if (recoverySeconds <= 0f || elapsedSeconds >= recoverySeconds) return 0f;
            return 0.5f * (1f + Mathf.Cos(Mathf.PI * elapsedSeconds / recoverySeconds));
        }
    }
}
