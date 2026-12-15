namespace Rubickanov.Rig
{
    /// <summary>The pose a falling body's arms and trunk reach for while it is awake.</summary>
    public enum FallGuard
    {
        None = -1,
        /// <summary>Hands to the head, chin down.</summary>
        Head = 0,
        /// <summary>Folded over, hands to the belly.</summary>
        Belly = 1,
        /// <summary>Arms out ahead to catch the fall.</summary>
        Catch = 2,
    }

    /// <summary>Where a blow landed on the body.</summary>
    public enum FallPart
    {
        Head,
        Torso,
        Arm,
        Leg,
    }

    public enum FallPhase
    {
        Off,
        /// <summary>Knocked off its feet: the blow folds the body where it lands, the legs give, the guard reaches.</summary>
        Falling,
        /// <summary>The trunk is down: a guard on the head or the belly holds a while.</summary>
        Ground,
        /// <summary>The muscles ease to limp, the arms last.</summary>
        Easing,
    }

    /// <summary>The fall reflex's times, s.</summary>
    public struct FallTimes
    {
        public float Impact;
        public float Guard;
        public float Hold;
        public float Ease;
    }

    /// <summary>The fall reflex's choices, apart from any body so tests can call them.</summary>
    public static class FallMath
    {
        /// <summary>
        /// The guard for a blow on <paramref name="part"/> that pushes the body <paramref name="along"/> the way it
        /// faces (-1 straight back, 1 straight ahead): a head hit guards the head; pushed ahead past
        /// <paramref name="catchAlong"/> it catches the fall; else the trunk and legs fold over the belly and an arm
        /// guards the head.
        /// </summary>
        public static FallGuard Choose(FallPart part, float along, float catchAlong)
        {
            if (part == FallPart.Head)
            {
                return FallGuard.Head;
            }

            if (along > catchAlong)
            {
                return FallGuard.Catch;
            }

            return part == FallPart.Arm ? FallGuard.Head : FallGuard.Belly;
        }

        /// <summary>
        /// Mid-fall, a guarding body whose chest faces the ground more than <paramref name="catchFacing"/>
        /// (<paramref name="chestDown"/>: the chest's forward against down) catches the fall instead.
        /// </summary>
        public static FallGuard Rechoose(FallGuard current, float chestDown, float catchFacing) =>
            current != FallGuard.None && chestDown > catchFacing ? FallGuard.Catch : current;

        /// <summary>
        /// The phase after <paramref name="time"/> s in <paramref name="phase"/>: falling ends when the trunk
        /// touches after the impact, or at the guard's cap; the ground holds the head or belly guard; the ease ends.
        /// </summary>
        public static FallPhase Next(FallPhase phase, float time, bool trunkDown, FallGuard guard, FallTimes times)
        {
            switch (phase)
            {
                case FallPhase.Falling:
                    return (trunkDown && time >= times.Impact) || time >= times.Guard ? FallPhase.Ground : phase;
                case FallPhase.Ground:
                    float hold = guard is FallGuard.Head or FallGuard.Belly ? times.Hold : 0f;
                    return time >= hold ? FallPhase.Easing : phase;
                case FallPhase.Easing:
                    return time >= times.Ease ? FallPhase.Off : phase;
                default:
                    return phase;
            }
        }
    }
}
