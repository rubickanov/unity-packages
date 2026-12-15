using NUnit.Framework;

namespace Rubickanov.Rig.Tests
{
    public sealed class FallMathTests
    {
        private const float CatchAlong = 0.3f;

        private static readonly FallTimes Times = new() { Impact = 0.1f, Guard = 1f, Hold = 1.2f, Ease = 0.5f };

        [Test]
        public void Choose_HeadHit_GuardsTheHeadWhicheverWayItPushes()
        {
            Assert.AreEqual(FallGuard.Head, FallMath.Choose(FallPart.Head, -1f, CatchAlong));
            Assert.AreEqual(FallGuard.Head, FallMath.Choose(FallPart.Head, 1f, CatchAlong));
        }

        [Test]
        public void Choose_TrunkFromTheFront_FoldsOverTheBelly() =>
            Assert.AreEqual(FallGuard.Belly, FallMath.Choose(FallPart.Torso, -0.9f, CatchAlong));

        [Test]
        public void Choose_PushedFromBehind_CatchesTheFall()
        {
            Assert.AreEqual(FallGuard.Catch, FallMath.Choose(FallPart.Torso, 0.9f, CatchAlong));
            Assert.AreEqual(FallGuard.Catch, FallMath.Choose(FallPart.Leg, 0.9f, CatchAlong));
            Assert.AreEqual(FallGuard.Catch, FallMath.Choose(FallPart.Arm, 0.9f, CatchAlong));
        }

        [Test]
        public void Choose_LimbsFromTheFrontOrSide_ArmGuardsTheHeadLegFoldsOver()
        {
            Assert.AreEqual(FallGuard.Head, FallMath.Choose(FallPart.Arm, 0f, CatchAlong));
            Assert.AreEqual(FallGuard.Belly, FallMath.Choose(FallPart.Leg, 0f, CatchAlong));
        }

        [Test]
        public void Rechoose_ChestFacingTheGround_CatchesButNeverWakesAnUnguardedBody()
        {
            Assert.AreEqual(FallGuard.Catch, FallMath.Rechoose(FallGuard.Head, 0.8f, 0.5f));
            Assert.AreEqual(FallGuard.Belly, FallMath.Rechoose(FallGuard.Belly, 0.2f, 0.5f));
            Assert.AreEqual(FallGuard.None, FallMath.Rechoose(FallGuard.None, 1f, 0.5f));
        }

        [Test]
        public void Next_Falling_EndsOnTheTrunksTouchAfterTheImpactOrAtTheCap()
        {
            Assert.AreEqual(FallPhase.Falling, FallMath.Next(FallPhase.Falling, Times.Impact * 0.5f, true, FallGuard.Head, Times),
                "a touch within the impact is the blow, not the ground");
            Assert.AreEqual(FallPhase.Ground, FallMath.Next(FallPhase.Falling, Times.Impact, true, FallGuard.Head, Times));
            Assert.AreEqual(FallPhase.Falling, FallMath.Next(FallPhase.Falling, Times.Guard * 0.9f, false, FallGuard.Head, Times));
            Assert.AreEqual(FallPhase.Ground, FallMath.Next(FallPhase.Falling, Times.Guard, false, FallGuard.Head, Times));
        }

        [Test]
        public void Next_Ground_HoldsHeadAndBellyGuardsOnlyThenEases()
        {
            float midHold = Times.Hold * 0.5f;
            Assert.AreEqual(FallPhase.Ground, FallMath.Next(FallPhase.Ground, midHold, true, FallGuard.Head, Times));
            Assert.AreEqual(FallPhase.Ground, FallMath.Next(FallPhase.Ground, midHold, true, FallGuard.Belly, Times));
            Assert.AreEqual(FallPhase.Easing, FallMath.Next(FallPhase.Ground, 0f, true, FallGuard.Catch, Times));
            Assert.AreEqual(FallPhase.Easing, FallMath.Next(FallPhase.Ground, 0f, true, FallGuard.None, Times));
            Assert.AreEqual(FallPhase.Easing, FallMath.Next(FallPhase.Ground, Times.Hold, true, FallGuard.Head, Times));
        }

        [Test]
        public void Next_Easing_EndsAfterTheEase()
        {
            Assert.AreEqual(FallPhase.Easing, FallMath.Next(FallPhase.Easing, Times.Ease * 0.5f, true, FallGuard.None, Times));
            Assert.AreEqual(FallPhase.Off, FallMath.Next(FallPhase.Easing, Times.Ease, true, FallGuard.None, Times));
        }
    }
}
