using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Erupt.Robot.Tests
{
    /// <summary>
    /// The collision tint: the links a planner reports in collision are tinted on the robot
    /// for as long as they are reported, over whatever the link showed before, which comes
    /// back afterwards. No material is created.
    /// </summary>
    public class LinkCollisionIndicatorTests
    {
        private GameObject robot;
        private LinkCollisionIndicator indicator;
        private Transform link1, link2, flange;
        private Renderer visual1, visual2;

        [SetUp]
        public void SetUp()
        {
            // A base with two nested links that have something to draw, and a flange that has not.
            robot = new GameObject("arm");
            robot.AddComponent<ArticulationBody>();
            visual1 = Link(robot.transform, "link1", true, out link1);
            visual2 = Link(link1, "link2", true, out link2);
            Link(link2, "flange", false, out flange);
            indicator = LinkCollisionIndicator.For(robot);
            indicator.ReleaseSeconds = 0f;
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(robot);

        [Test]
        public void For_FindsTheRobotsIndicator_OrAddsOne()
        {
            Assert.IsNotNull(indicator);
            Assert.AreSame(indicator, LinkCollisionIndicator.For(robot), "One per robot.");
            Assert.IsNull(LinkCollisionIndicator.For(null));
        }

        [Test]
        public void AReportedLink_IsTinted_AndTheLinkBelowItIsNot()
        {
            Material before = visual1.sharedMaterial;

            indicator.Show(new[] { link1 });

            Assert.IsTrue(indicator.IsIndicating(link1));
            AssertSameColor(indicator.CollisionColor, TintOf(visual1));
            Assert.IsFalse(visual2.HasPropertyBlock(), "The link further down the arm is not in collision.");
            Assert.AreSame(before, visual1.sharedMaterial, "The tint is laid over the material: no material is created or swapped.");
        }

        [Test]
        public void EveryReport_ReplacesTheLast()
        {
            indicator.Show(new[] { link1, link2 });
            Assert.AreEqual(2, indicator.ActiveCount);

            indicator.Show(new[] { link2 });

            Assert.IsFalse(indicator.IsIndicating(link1), "No longer reported: no longer tinted.");
            Assert.IsFalse(visual1.HasPropertyBlock());
            Assert.IsTrue(indicator.IsIndicating(link2));

            indicator.Show(null);
            Assert.AreEqual(0, indicator.ActiveCount, "A report that names nothing: the robot is clear.");
            Assert.IsFalse(visual2.HasPropertyBlock());
        }

        [UnityTest]
        public IEnumerator ALinkThatIsNoLongerReported_KeepsItsTintForAMoment()
        {
            indicator.ReleaseSeconds = 0.3f;
            indicator.Show(new[] { link1 });
            float reported = Time.unscaledTime;

            // Touching and clearing from one answer to the next must not flicker.
            indicator.Show(null);
            Assert.IsTrue(indicator.IsIndicating(link1), "Still tinted right after it cleared.");
            indicator.Show(new[] { link1 });
            indicator.Show(null);
            float cleared = Time.unscaledTime;
            Assert.IsTrue(indicator.IsIndicating(link1), "Reported again and cleared again: the moment starts again.");

            float deadline = Time.realtimeSinceStartup + 5f;
            while (indicator.ActiveCount > 0 && Time.realtimeSinceStartup < deadline) yield return null;

            Assert.AreEqual(0, indicator.ActiveCount);
            Assert.GreaterOrEqual(Time.unscaledTime - cleared, 0.3f - 1e-4f, "Not before the moment was over.");
            Assert.GreaterOrEqual(cleared, reported);
            Assert.IsFalse(visual1.HasPropertyBlock());
        }

        [Test]
        public void Clear_TakesEveryTintAway_AtOnce()
        {
            indicator.ReleaseSeconds = 10f;
            indicator.Show(new[] { link1, link2 });

            indicator.Clear();

            Assert.AreEqual(0, indicator.ActiveCount, "Nothing is known any more: nothing is claimed.");
            Assert.IsFalse(visual1.HasPropertyBlock());
            Assert.IsFalse(visual2.HasPropertyBlock());
        }

        [Test]
        public void TheTint_LiesOverTheJointLimitTint_WhichComesBack()
        {
            var limit = new Color(1f, 0f, 1f, 1f);
            RendererTint.Set(visual1, RendererTint.Layer.JointLimit, limit);

            indicator.Show(new[] { link1 });
            AssertSameColor(indicator.CollisionColor, TintOf(visual1));

            indicator.Show(null);
            AssertSameColor(limit, TintOf(visual1));
            RendererTint.Clear(visual1, RendererTint.Layer.JointLimit);
            Assert.IsFalse(visual1.HasPropertyBlock());
        }

        [Test]
        public void ALinkWithNothingToDraw_IsShownOnTheLinkAboveIt()
        {
            indicator.Show(new[] { flange });

            Assert.IsTrue(indicator.IsIndicating(flange));
            Assert.IsTrue(indicator.IsIndicating(link2), "The flange has no renderer: the link it is fixed to shows it.");
            AssertSameColor(indicator.CollisionColor, TintOf(visual2));
            Assert.AreEqual(1, indicator.ActiveCount);

            // The flange and its link both reported, then only the link: the tint stays.
            indicator.Show(new[] { flange, link2 });
            indicator.Show(new[] { link2 });
            Assert.IsTrue(visual2.HasPropertyBlock());

            indicator.Show(null);
            Assert.IsFalse(visual2.HasPropertyBlock());
        }

        [Test]
        public void AnObjectTheRobotCarries_IsTintedWhole()
        {
            GameObject carried = GameObject.CreatePrimitive(PrimitiveType.Cube);
            carried.transform.SetParent(flange, false);
            Renderer carriedVisual = carried.GetComponent<Renderer>();

            indicator.Show(new[] { carried.transform });

            Assert.IsTrue(indicator.IsIndicating(carried.transform));
            AssertSameColor(indicator.CollisionColor, TintOf(carriedVisual));
            Assert.IsFalse(visual2.HasPropertyBlock(), "The link that carries it is not what collides.");
        }

        [Test]
        public void ADisabledIndicator_ShowsNothing()
        {
            indicator.Show(new[] { link1 });

            indicator.enabled = false;
            Assert.IsFalse(visual1.HasPropertyBlock());

            indicator.Show(new[] { link1 });
            Assert.AreEqual(0, indicator.ActiveCount);
            Assert.IsFalse(visual1.HasPropertyBlock());
        }

        private static void AssertSameColor(Color expected, Color actual)
        {
            for (int channel = 0; channel < 4; channel++)
                Assert.AreEqual(expected[channel], actual[channel], 1e-3f, $"channel {channel}");
        }

        private static Color TintOf(Renderer renderer)
        {
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block);
            return block.GetColor(MaterialColor.BaseColorId);
        }

        private static Renderer Link(Transform parent, string name, bool visible, out Transform link)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<ArticulationBody>().jointType = ArticulationJointType.RevoluteJoint;
            link = go.transform;
            if (!visible) return null;

            GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visual.name = name + " visual";
            Object.DestroyImmediate(visual.GetComponent<Collider>());
            visual.transform.SetParent(link, false);
            return visual.GetComponent<Renderer>();
        }
    }
}
