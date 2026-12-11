using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using Erupt.Editor;
using Erupt.Interaction.Backends;

namespace Erupt.Editor.Tests
{
    /// <summary>
    /// ERUPT &gt; XR Rig &gt; Add Controller Hands, on a rig laid out as the scenes' is: the two hand
    /// variants it makes of Meta's prefab, and what it wires on the rig. The variants are
    /// where a hand can silently be the wrong one or never find its skeleton, so every
    /// override is checked against the SDK's own accessors.
    /// </summary>
    public class ControllerHandsSetupTests
    {
        private const string Folder = "Assets/__ControllerHandsSetupTests";
        private const string HandPrefab = "Packages/com.meta.xr.sdk.core/Prefabs/OVRHandPrefab.prefab";
        private const string ControllerPrefab = "Packages/com.meta.xr.sdk.core/Prefabs/OVRControllerPrefab.prefab";

        private GameObject rig, offset, leftController, rightController, leftVisual, rightVisual;
        private XRInputModalityManager manager;

        [SetUp]
        public void SetUp()
        {
            rig = new GameObject("XR Origin (test)");
            offset = Child(rig, "Camera Offset");
            leftController = Child(offset, "Left Controller");
            rightController = Child(offset, "Right Controller");
            Child(leftController, "Near-Far Interactor");
            leftVisual = Child(leftController, "Left Controller Visual");
            rightVisual = Child(rightController, "Right Controller Visual");

            manager = rig.AddComponent<XRInputModalityManager>();
            manager.leftController = leftController;
            manager.rightController = rightController;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(rig);
            AssetDatabase.DeleteAsset(Folder);
        }

        private static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        private static int Int(Object target, string property) => new SerializedObject(target).FindProperty(property).intValue;

        // An override as a prefab variant's file holds it.
        private static string Stored(string property, int value) => $"propertyPath: {property}\n      value: {value}\n";

        [Test]
        public void TheHandVariants_AreMetasPrefab_SetToTheirSide_AndShownOnlyWhileHeld()
        {
            OVRHandSkeletonVersion version = OVRRuntimeSettings.Instance.HandSkeletonVersion;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(HandPrefab);
            Assert.IsNotNull(source, HandPrefab);

            foreach (Handedness side in new[] { Handedness.Left, Handedness.Right })
            {
                GameObject variant = ControllerHandsSetup.EnsureHandVariant(side, Folder);
                Assert.IsNotNull(variant, side.ToString());
                Assert.AreEqual(ControllerHandsSetup.VariantPath(side, Folder), AssetDatabase.GetAssetPath(variant));
                Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variant), "A variant, so that it follows Meta's prefab through SDK updates.");
                Assert.AreSame(source, PrefabUtility.GetCorrespondingObjectFromSource(variant));

                OVRHand.Hand type = side == Handedness.Left ? OVRHand.Hand.HandLeft : OVRHand.Hand.HandRight;
                var hand = variant.GetComponent<OVRHand>();
                Assert.AreEqual((OVRPlugin.Hand)type, hand.GetHand(), "Which hand it reads.");
                Assert.AreEqual(OVRInput.InputDeviceShowState.ControllerInHand, hand.m_showState, "Shown only while the controller is held.");

                var skeleton = variant.GetComponent<OVRSkeleton>();
                Assert.AreEqual(type.AsSkeletonType(version), skeleton.GetSkeletonType(),
                    "The skeleton finds its hand by this type; a mismatch is a hand that never appears.");
                Assert.IsTrue(new SerializedObject(skeleton).FindProperty("_updateRootPose").boolValue,
                    "The rig has no anchor that follows the hand: the skeleton places its own root.");
                Assert.AreEqual((int)type.AsMeshType(version), Int(variant.GetComponent<OVRMesh>(), "_meshType"));

                // What the editor shows is not proof of what the file holds: OVRHand corrects the
                // skeleton and mesh types of a loaded prefab in memory. A build is sure to get
                // only what the variant stores, so each override is read from the file.
                string file = File.ReadAllText(ControllerHandsSetup.VariantPath(side, Folder));
                StringAssert.Contains(Stored("HandType", (int)type), file);
                StringAssert.Contains(Stored("m_showState", (int)OVRInput.InputDeviceShowState.ControllerInHand), file);
                StringAssert.Contains(Stored("_skeletonType", (int)type.AsSkeletonType(version)), file);
                StringAssert.Contains(Stored("_updateRootPose", 1), file);
                StringAssert.Contains(Stored("_meshType", (int)type.AsMeshType(version)), file);

                Assert.IsNotNull(variant.GetComponent<OVRMeshRenderer>());
                Assert.IsNotNull(variant.GetComponent<SkinnedMeshRenderer>().sharedMaterial, "Meta's hand material comes with the prefab.");
            }
        }

        [Test]
        public void MakingTheVariantsAgain_ChangesNothing()
        {
            ControllerHandsSetup.EnsureHandVariant(Handedness.Left, Folder);
            string path = ControllerHandsSetup.VariantPath(Handedness.Left, Folder);
            string before = File.ReadAllText(path);
            string guid = AssetDatabase.AssetPathToGUID(path);

            ControllerHandsSetup.EnsureHandVariant(Handedness.Left, Folder);

            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(path), "The rigs that use the variant still find it.");
        }

        [Test]
        public void AVariantThatWasChanged_IsPutRight()
        {
            // As after a change of the project's hand skeleton version, or an edit by hand.
            GameObject variant = ControllerHandsSetup.EnsureHandVariant(Handedness.Right, Folder);
            string path = AssetDatabase.GetAssetPath(variant);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            var skeleton = new SerializedObject(contents.GetComponent<OVRSkeleton>());
            skeleton.FindProperty("_skeletonType").intValue = (int)OVRSkeleton.SkeletonType.None;
            skeleton.FindProperty("_updateRootPose").boolValue = false;
            skeleton.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(contents, path);
            PrefabUtility.UnloadPrefabContents(contents);
            StringAssert.DoesNotContain(Stored("_updateRootPose", 1), File.ReadAllText(path));

            variant = ControllerHandsSetup.EnsureHandVariant(Handedness.Right, Folder);

            string file = File.ReadAllText(path);
            StringAssert.Contains(Stored("_updateRootPose", 1), file);
            StringAssert.Contains(Stored("_skeletonType", (int)OVRHand.Hand.HandRight.AsSkeletonType(OVRRuntimeSettings.Instance.HandSkeletonVersion)), file);

            var fixedSkeleton = variant.GetComponent<OVRSkeleton>();
            Assert.AreEqual(OVRHand.Hand.HandRight.AsSkeletonType(OVRRuntimeSettings.Instance.HandSkeletonVersion), fixedSkeleton.GetSkeletonType());
            Assert.IsTrue(new SerializedObject(fixedSkeleton).FindProperty("_updateRootPose").boolValue);
        }

        [Test]
        public void TheComponent_GoesOnTheControllersParent_WiredToTheRigAndToMetasPrefabs()
        {
            ControllerHands hands = ControllerHandsSetup.AddToRig(manager, Folder);

            Assert.IsNotNull(hands);
            Assert.AreSame(offset, hands.gameObject, "On the Camera Offset: the space the headset's poses are in.");
            Assert.AreSame(offset.transform, hands.TrackingSpace);
            Assert.IsTrue(hands.ShowControllerHands);
            Assert.AreEqual(ControllerHandPose.ConformingToController, hands.Pose);

            ControllerHands.Side left = hands.Wiring(Handedness.Left), right = hands.Wiring(Handedness.Right);
            Assert.AreSame(leftController, left.controller);
            Assert.AreSame(rightController, right.controller);
            Assert.AreSame(leftVisual, left.controllerVisual);
            Assert.AreSame(rightVisual, right.controllerVisual);
            Assert.AreEqual(ControllerHandsSetup.VariantPath(Handedness.Left, Folder), AssetDatabase.GetAssetPath(left.handPrefab));
            Assert.AreEqual(ControllerHandsSetup.VariantPath(Handedness.Right, Folder), AssetDatabase.GetAssetPath(right.handPrefab));
            Assert.AreEqual(ControllerPrefab, AssetDatabase.GetAssetPath(hands.ControllerPrefab));
            Assert.IsNotNull(hands.ControllerPrefab.GetComponentInChildren<OVRControllerHelper>(true));

            Assert.IsNotNull(hands.HandShader, "The translucent hand's shader is referenced, so that a build has it.");
            Assert.AreEqual(ControllerHandsSetup.HandShaderName, hands.HandShader.name);
            StringAssert.StartsWith("Packages/com.erupt.core/", AssetDatabase.GetAssetPath(hands.HandShader));
            Assert.IsTrue(hands.TranslucentHands, "Translucent by default.");
        }

        [Test]
        public void RunAgain_ThereIsStillOneComponent_AndItKeepsItsSwitchAndItsMode()
        {
            ControllerHands hands = ControllerHandsSetup.AddToRig(manager, Folder);
            hands.ShowControllerHands = false;
            hands.Pose = ControllerHandPose.Natural;
            hands.TranslucentHands = false;
            hands.FillColor = new Color(0.1f, 0.2f, 0.3f, 0.4f);

            ControllerHands again = ControllerHandsSetup.AddToRig(manager, Folder);

            Assert.AreSame(hands, again);
            Assert.AreEqual(1, rig.GetComponentsInChildren<ControllerHands>(true).Length);
            Assert.IsFalse(again.ShowControllerHands, "A scene that switched the hands off stays switched off.");
            Assert.AreEqual(ControllerHandPose.Natural, again.Pose);
            Assert.IsFalse(again.TranslucentHands, "And a scene that chose Meta's solid hand keeps it.");
            Assert.AreEqual(new Color(0.1f, 0.2f, 0.3f, 0.4f), again.FillColor);
        }

        [Test]
        public void ARigInAPrefab_GetsTheComponentInThePrefab()
        {
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
            string rigPath = Folder + "/Rig.prefab";
            PrefabUtility.SaveAsPrefabAsset(rig, rigPath);

            Assert.IsTrue(ControllerHandsSetup.AddToPrefab(rigPath, Folder));

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(rigPath);
            var hands = asset.GetComponentInChildren<ControllerHands>(true);
            Assert.IsNotNull(hands);
            Assert.AreEqual("Camera Offset", hands.name);
            ControllerHands.Side left = hands.Wiring(Handedness.Left);
            Assert.IsNotNull(left.controller);
            Assert.AreEqual("Left Controller", left.controller.name);
            Assert.AreEqual(rigPath, AssetDatabase.GetAssetPath(left.controller), "The reference stays inside the prefab.");
            Assert.AreEqual("Left Controller Visual", left.controllerVisual.name);
            Assert.IsNotNull(left.handPrefab);
            Assert.IsNotNull(hands.Wiring(Handedness.Right).handPrefab);
            Assert.IsNotNull(hands.ControllerPrefab);
        }

        [Test]
        public void APrefabWithoutARig_IsLeftAlone()
        {
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
            string path = Folder + "/NotARig.prefab";
            var plain = new GameObject("Not a rig");
            PrefabUtility.SaveAsPrefabAsset(plain, path);
            Object.DestroyImmediate(plain);

            Assert.IsFalse(ControllerHandsSetup.AddToPrefab(path, Folder));
            Assert.IsNull(AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentInChildren<ControllerHands>(true));
        }

        [Test]
        public void TheRigsControllerVisual_IsFoundByNameOrByBeingTheOneThingDrawn()
        {
            Assert.AreSame(leftVisual, ControllerHandsSetup.FindControllerVisual(leftController), "By its name.");
            Assert.IsNull(ControllerHandsSetup.FindControllerVisual(null));

            // A rig that names it otherwise: the child that draws a mesh and is not an interactor.
            var controller = new GameObject("Controller");
            controller.transform.SetParent(offset.transform, false);
            GameObject poke = Child(controller, "Poke Interactor");
            poke.AddComponent<XRPokeInteractor>();
            Child(poke, "Poke Point").AddComponent<MeshRenderer>();
            Child(controller, "Ray").AddComponent<LineRenderer>();
            GameObject model = Child(controller, "Model");
            Child(model, "Body").AddComponent<MeshRenderer>();
            Assert.AreSame(model, ControllerHandsSetup.FindControllerVisual(controller));

            // Two candidates is a guess, and a wrong guess hides the wrong thing.
            Child(Child(controller, "Tier 1 Anchor"), "Plate").AddComponent<MeshRenderer>();
            Assert.IsNull(ControllerHandsSetup.FindControllerVisual(controller));
        }
    }
}
