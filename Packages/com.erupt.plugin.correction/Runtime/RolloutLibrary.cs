using System.Collections.Generic;
using UnityEngine;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// The rollouts a scene offers for correction: one text asset per rollout file, in the
    /// order they are stepped through. Assigned on the <see cref="CorrectionPlugin"/> of the
    /// scene (<c>ERUPT &gt; Rollouts &gt; Add Rollouts to Scene…</c> builds one from a folder).
    /// </summary>
    [CreateAssetMenu(menuName = "ERUPT/Rollout Library", fileName = "Rollouts")]
    public sealed class RolloutLibrary : ScriptableObject
    {
        [Tooltip("Rollout files (JSON, see the package's Documentation~/corrections.md), in the order they are stepped through.")]
        [SerializeField] private List<TextAsset> rollouts = new();

        public int Count => rollouts.Count;

        /// <summary>The file's name: what the list shows before the file has been read.</summary>
        public string NameOf(int index) =>
            index >= 0 && index < rollouts.Count && rollouts[index] != null ? rollouts[index].name : "";

        /// <summary>The text of a rollout file; null for an index out of range or an empty slot.</summary>
        public string TextOf(int index) =>
            index >= 0 && index < rollouts.Count && rollouts[index] != null ? rollouts[index].text : null;

        /// <summary>Replace the list (the scene setup tool and tests).</summary>
        public void Set(IEnumerable<TextAsset> files)
        {
            rollouts.Clear();
            if (files != null) rollouts.AddRange(files);
        }
    }
}
