using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using Erupt.Interaction.Backends;

namespace Erupt.Editor
{
    /// <summary>
    /// ERUPT &gt; XR Rig &gt; Add Controller Hands: puts <see cref="ControllerHands"/> on an XR rig
    /// and makes the two hand prefabs it needs.
    /// </summary>
    /// <remarks>
    /// The hand is Meta's OVRHandPrefab, which is one prefab for both sides: which hand it is,
    /// which skeleton and which mesh are fields the SDK keeps to itself (the hand type is
    /// internal), so they can only be set as overrides in a prefab variant, as Meta's own
    /// sample scene does. The variants cannot live in the ERUPT package, because a variant of
    /// a prefab that is not installed is a broken asset and core has to import cleanly without
    /// the Meta SDK. They are made in the project.
    ///
    /// The skeleton and mesh types depend on the project's hand skeleton version (Meta XR
    /// settings). After a change of that setting, run the menu item again: it puts the
    /// variants right and leaves everything else as it is.
    /// </remarks>
    public static class ControllerHandsSetup
    {
        /// <summary>Where the menu item keeps the hand variants.</summary>
        public const string DefaultFolder = "Assets/Prefabs/ControllerHands";

        private const string HandPrefabPath = "Packages/com.meta.xr.sdk.core/Prefabs/OVRHandPrefab.prefab";
        private const string ControllerPrefabPath = "Packages/com.meta.xr.sdk.core/Prefabs/OVRControllerPrefab.prefab";

        /// <summary>The shader of the translucent hand. Its name, not its path: core may be installed from git or embedded.</summary>
        public const string HandShaderName = "Erupt/Controller Hand";

        [MenuItem("ERUPT/XR Rig/Add Controller Hands", priority = 20)]
        private static void AddFromMenu()
        {
            int rigs = AddToOpenScenes(DefaultFolder);
            if (rigs == 0)
            {
                EditorUtility.DisplayDialog("Add Controller Hands",
                    "No XR rig was found in the open scenes. A rig is recognised by its XR Input Modality Manager, " +
                    "which names the controller objects.", "OK");
            }
        }

        /// <summary>
        /// Add the component to every XR rig in the open scenes. A rig that is an instance of a
        /// prefab in the project gets it in the prefab, so that every scene that uses the rig has it.
        /// </summary>
        /// <returns>How many rigs were set up.</returns>
        public static int AddToOpenScenes(string folder = DefaultFolder)
        {
            var prefabs = new HashSet<string>();
            int rigs = 0;

            foreach (XRInputModalityManager manager in
                     Object.FindObjectsByType<XRInputModalityManager>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string source = PrefabUtility.IsPartOfPrefabInstance(manager)
                    ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(manager)
                    : null;

                // A prefab inside a package cannot be written to; such a rig gets the component in the scene.
                if (!string.IsNullOrEmpty(source) && source.StartsWith("Assets/", System.StringComparison.Ordinal))
                {
                    if (prefabs.Add(source) && AddToPrefab(source, folder)) rigs++;
                    continue;
                }

                if (AddToRig(manager, folder) == null) continue;
                EditorSceneManager.MarkSceneDirty(manager.gameObject.scene);
                rigs++;
            }

            return rigs;
        }

        /// <summary>Add the component to the XR rig in a prefab asset.</summary>
        /// <returns>False when the prefab holds no rig.</returns>
        public static bool AddToPrefab(string prefabPath, string folder = DefaultFolder)
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                var manager = contents.GetComponentInChildren<XRInputModalityManager>(true);
                if (manager == null || AddToRig(manager, folder) == null) return false;
                PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
                Debug.Log($"[ControllerHands] Added to the rig in {prefabPath}.");
                return true;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        /// <summary>
        /// Add the component to one rig, on the object its controllers hang under, and wire it.
        /// A component that is already there keeps its switch and its mode.
        /// </summary>
        /// <returns>The component, or null when the rig names no controller object.</returns>
        public static ControllerHands AddToRig(XRInputModalityManager manager, string folder = DefaultFolder)
        {
            GameObject leftController = manager.leftController, rightController = manager.rightController;
            GameObject anyController = leftController != null ? leftController : rightController;
            if (anyController == null || anyController.transform.parent == null)
            {
                Debug.LogWarning($"[ControllerHands] The XR Input Modality Manager on '{manager.name}' names no controller object: nothing to add the hands to.", manager);
                return null;
            }

            GameObject leftHand = EnsureHandVariant(Handedness.Left, folder);
            GameObject rightHand = EnsureHandVariant(Handedness.Right, folder);
            var controllerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ControllerPrefabPath);
            if (controllerPrefab == null)
                Debug.LogWarning($"[ControllerHands] {ControllerPrefabPath} is not in the project: the rig's own controller visual will stay.");

            // The controllers' parent is the space their poses are in: the Camera Offset.
            GameObject host = anyController.transform.parent.gameObject;
            if (!host.TryGetComponent(out ControllerHands hands))
            {
                hands = host.AddComponent<ControllerHands>();
                if (host.scene.IsValid() && !EditorSceneManager.IsPreviewScene(host.scene))
                    Undo.RegisterCreatedObjectUndo(hands, "Add Controller Hands");
            }

            hands.Configure(Handedness.Left, leftController, FindControllerVisual(leftController), leftHand);
            hands.Configure(Handedness.Right, rightController, FindControllerVisual(rightController), rightHand);
            hands.ControllerPrefab = controllerPrefab;

            // A reference like the prefabs, so that the shader is in the build. Whether the
            // hands are drawn with it is the component's switch, which is left as it is.
            Shader handShader = Shader.Find(HandShaderName);
            if (handShader != null) hands.HandShader = handShader;
            else Debug.LogWarning($"[ControllerHands] The shader '{HandShaderName}' was not found: the hands will be drawn with the hand prefab's own material.");

            EditorUtility.SetDirty(hands);
            if (PrefabUtility.IsPartOfPrefabInstance(hands)) PrefabUtility.RecordPrefabInstancePropertyModifications(hands);
            return hands;
        }

        /// <summary>
        /// The rig's own controller model under a controller object: the child named a visual,
        /// or else the one child that draws a mesh and is not an interactor.
        /// </summary>
        public static GameObject FindControllerVisual(GameObject controller)
        {
            if (controller == null) return null;

            GameObject drawn = null;
            int drawnCount = 0;
            foreach (Transform child in controller.transform)
            {
                if (child.name.IndexOf("Visual", System.StringComparison.OrdinalIgnoreCase) >= 0) return child.gameObject;

                bool draws = child.GetComponentInChildren<MeshRenderer>(true) != null ||
                             child.GetComponentInChildren<SkinnedMeshRenderer>(true) != null;
                bool interacts = child.GetComponentInChildren<UnityEngine.XR.Interaction.Toolkit.Interactors.IXRInteractor>(true) != null;
                if (!draws || interacts) continue;
                drawn = child.gameObject;
                drawnCount++;
            }

            // Two candidates is a guess; leave the field for the user to fill in.
            return drawnCount == 1 ? drawn : null;
        }

        /// <summary>
        /// The variant of Meta's OVRHandPrefab for one side, made or put right as needed: its
        /// hand type, the skeleton and mesh of the project's hand skeleton version, shown only
        /// while the controller is held, placing itself from the runtime's root pose.
        /// </summary>
        /// <returns>The variant, or null when the Meta prefab is not in the project.</returns>
        public static GameObject EnsureHandVariant(Handedness side, string folder = DefaultFolder)
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(HandPrefabPath);
            if (source == null)
            {
                Debug.LogError($"[ControllerHands] {HandPrefabPath} is not in the project; the hand on the controller is a variant of it.");
                return null;
            }

            string path = VariantPath(side, folder);
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null)
            {
                GameObject contents = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    if (ApplyHandSettings(contents, side)) PrefabUtility.SaveAsPrefabAsset(contents, path);
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
            else
            {
                EnsureFolder(folder);

                // An instance of a prefab saved as a prefab is a variant of it.
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
                try
                {
                    ApplyHandSettings(instance, side);
                    PrefabUtility.SaveAsPrefabAsset(instance, path);
                }
                finally
                {
                    Object.DestroyImmediate(instance);
                }
            }

            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        /// <summary>Where the variant for one side is kept.</summary>
        public static string VariantPath(Handedness side, string folder = DefaultFolder) =>
            $"{folder}/Controller Hand {side}.prefab";

        // True when something had to change.
        private static bool ApplyHandSettings(GameObject hand, Handedness side)
        {
            OVRHand.Hand type = side == Handedness.Left ? OVRHand.Hand.HandLeft : OVRHand.Hand.HandRight;
            OVRHandSkeletonVersion version = OVRRuntimeSettings.Instance.HandSkeletonVersion;
            var modifications = new List<PropertyModification>(PrefabUtility.GetPropertyModifications(hand) ?? new PropertyModification[0]);
            bool changed = false;

            var ovrHand = hand.GetComponent<OVRHand>();
            changed |= Override(modifications, ovrHand, "HandType", (int)type);
            changed |= Override(modifications, ovrHand, "m_showState", (int)OVRInput.InputDeviceShowState.ControllerInHand);

            // The skeleton looks for the hand by its type, and the rig has no anchors that
            // follow the hand: the skeleton moves its own root.
            var skeleton = hand.GetComponent<OVRSkeleton>();
            changed |= Override(modifications, skeleton, "_skeletonType", (int)type.AsSkeletonType(version));
            changed |= Override(modifications, skeleton, "_updateRootPose", 1);

            changed |= Override(modifications, hand.GetComponent<OVRMesh>(), "_meshType", (int)type.AsMeshType(version));

            if (changed) PrefabUtility.SetPropertyModifications(hand, modifications.ToArray());
            return changed;
        }

        // Sets a field of the variant and makes sure the variant stores it. A value that
        // happens to equal what the editor shows for Meta's prefab is stored all the same:
        // OVRHand corrects the skeleton and mesh types of a loaded prefab in memory
        // (OnValidate), and only when the editor counts as ready, so what the editor shows is
        // not what a build is sure to get. A hand whose stored types do not match its hand
        // type never finds its skeleton, and is never drawn.
        private static bool Override(List<PropertyModification> modifications, Component component, string propertyPath, int value)
        {
            var serialized = new SerializedObject(component);
            SerializedProperty property = serialized.FindProperty(propertyPath);
            if (property.propertyType == SerializedPropertyType.Boolean) property.boolValue = value != 0;
            else property.intValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Object source = PrefabUtility.GetCorrespondingObjectFromSource(component);
            string text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            PropertyModification stored = modifications.Find(m => m.target == source && m.propertyPath == propertyPath);
            if (stored != null)
            {
                if (stored.value == text) return false;
                stored.value = text;
                return true;
            }

            modifications.Add(new PropertyModification { target = source, propertyPath = propertyPath, value = text });
            return true;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
