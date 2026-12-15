using System.Collections.Generic;
using Rubickanov.Log;
using Rubickanov.Rig;
using Unity.Profiling;
using UnityEngine;

namespace Rubickanov.Characters
{
    /// <summary>
    /// A body knocked off its feet on the ground does not tip over as a plank. For a moment the blow folds it where
    /// it landed (the bone hit and the bones next to it go soft), the legs give first so it sinks, and an awake body
    /// reaches with moderate strength for a guard clip's pose (hands to the head, folded over the belly, or arms out
    /// to catch the fall: by where the blow landed and which way it pushed; catching once the chest faces the
    /// ground). Once the trunk is down a guard on the head or belly holds a while, then the muscles ease to limp, the
    /// arms last. An unconscious body (<see cref="Ragdoll.Limp"/>) only crumples. A body that leaves the ground is
    /// the <see cref="FlailReflex"/>'s. Owned by <see cref="Ragdoll"/>, which creates it when the config's
    /// FallReflex is on; the guard clip plays on the character's animation, which <see cref="Ragdoll.SamplePose"/>
    /// reads.
    /// </summary>
    public sealed class FallReflex
    {
        private static readonly ProfilerMarker StepMarker = new("FallReflex.Step");
        private static readonly LogChannel Log = LogChannel.Get("Character");

        private readonly Ragdoll _ragdoll;
        private readonly RagdollConfig _config;
        private readonly IReadOnlyList<RagdollBone> _bones;
        private readonly int[] _parents;
        private readonly float[] _peak;
        private readonly bool[] _arm;
        private readonly bool[] _leg;
        private readonly int[] _hops;
        private float[] _inertia;

        // Each joint's drive as last set, what the ease starts from, and the ease's goal.
        private readonly Muscle[] _last;
        private readonly Muscle[] _from;
        private readonly Quaternion[] _goal;

        private float _time;
        private float _sinceChoice;
        private bool _awake;

        public FallReflex(Ragdoll ragdoll, RagdollConfig config, IReadOnlyList<RagdollBone> bones, int[] parents,
            float mass)
        {
            _ragdoll = ragdoll;
            _config = config;
            _bones = bones;
            _parents = parents;
            int n = bones.Count;
            _peak = new float[n];
            _arm = new bool[n];
            _leg = new bool[n];
            _hops = new int[n];
            _last = new Muscle[n];
            _from = new Muscle[n];
            _goal = new Quaternion[n];
            float scale = mass / Mathf.Max(1e-3f, config.FlailPeakMass);
            int spine = parents[Ragdoll.ChestIndex];
            for (int i = 1; i < n; i++)
            {
                _peak[i] = i - 1 < config.FlailPeakTorque.Length ? config.FlailPeakTorque[i - 1] * scale : 0f;
                _arm[i] = i != Ragdoll.HeadIndex && i != Ragdoll.ChestIndex && Descends(i, Ragdoll.ChestIndex, parents);
                _leg[i] = spine >= 0 && !Descends(i, spine, parents);
            }

            Guard = FallGuard.None;
        }

        public FallPhase Phase { get; private set; }

        /// <summary>The guard clip being reached for, or None.</summary>
        public FallGuard Guard { get; private set; }

        /// <summary>Counts the guards chosen, so a new choice fades in.</summary>
        public int Choices { get; private set; }

        /// <summary>Counts the falls begun: each starts its guard clip from the start.</summary>
        public int Falls { get; private set; }

        /// <summary>Whether the joints' drives are the reflex's, so the limp fade waits.</summary>
        public bool HoldsMuscles => Phase != FallPhase.Off;

        /// <summary>Whether the muscles reach for the guard clip playing, so the pose is read every frame.</summary>
        public bool ReadsPose => Phase is FallPhase.Falling or FallPhase.Ground && Guard != FallGuard.None;

        /// <summary>Works out the joints' inertia once, with the bones on.</summary>
        public void Bind() => _inertia ??= FlailReflex.BindInertia(_bones, _parents);

        /// <summary>Back to the passive body; the drives are left as they are.</summary>
        public void Reset()
        {
            Phase = FallPhase.Off;
            Guard = FallGuard.None;
        }

        /// <summary>
        /// A fall starts: knocked by <paramref name="impulse"/> (N·s) landing on bone <paramref name="hit"/>.
        /// <paramref name="awake"/>: the body reacts; <paramref name="guards"/>: the guard clips are there.
        /// </summary>
        public void Begin(int hit, Vector3 impulse, bool awake, bool guards)
        {
            Phase = FallPhase.Falling;
            _time = 0f;
            _sinceChoice = 0f;
            _awake = awake;
            Falls++;
            RagdollMath.Hops(_parents, hit, _config.FallImpactReach, _hops);
            FallGuard guard = FallGuard.None;
            if (awake && guards)
            {
                Vector3 forward = Vector3.ProjectOnPlane(_ragdoll.Facing(0) * Vector3.forward, Vector3.up);
                Vector3 push = Vector3.ProjectOnPlane(impulse, Vector3.up);
                float along = forward.sqrMagnitude > 1e-6f && push.sqrMagnitude > 1e-6f
                    ? Vector3.Dot(forward.normalized, push.normalized)
                    : 0f;
                guard = FallMath.Choose(Part(hit), along, _config.FallCatchAlong);
            }

            Guard = guard;
            Choices++;
            Log.Info($"{_ragdoll.Name} falls {(awake ? "awake" : "limp")}, hit on " +
                     $"{_bones[hit].name}, guard {guard}");
        }

        /// <summary>
        /// Drives for the next step. <paramref name="awake"/>: not limp by the caller; <paramref name="trunkDown"/>:
        /// the trunk touches something or the body sleeps. True while the reflex holds the muscles; false once it has
        /// let go, <paramref name="ended"/> on the step it let go.
        /// </summary>
        public bool Step(bool awake, bool trunkDown, float dt, out bool ended)
        {
            using ProfilerMarker.AutoScope scope = StepMarker.Auto();
            ended = false;
            if (Phase == FallPhase.Off)
            {
                return false;
            }

            if (!awake && _awake)
            {
                // Switched off mid-fall: the guard goes, the body only crumples.
                _awake = false;
                SetGuard(FallGuard.None);
            }

            _time += dt;
            if (Phase == FallPhase.Falling && Guard != FallGuard.None
                && (_sinceChoice += dt) >= _config.FallChooseTime)
            {
                _sinceChoice = 0f;
                float chestDown = Vector3.Dot(_ragdoll.Facing(Ragdoll.ChestIndex) * Vector3.forward, Vector3.down);
                SetGuard(FallMath.Rechoose(Guard, chestDown, _config.FallCatchFacing));
            }

            var times = new FallTimes
            {
                Impact = _config.FallImpactTime,
                Guard = _config.FallGuardTime,
                Hold = _config.FallGroundHold,
                Ease = Mathf.Max(_config.FallEaseTime, _config.FallArmsTime),
            };
            FallPhase next = FallMath.Next(Phase, _time, trunkDown, Guard, times);
            if (next != Phase)
            {
                if (next == FallPhase.Ground)
                {
                    Log.Info($"{_ragdoll.Name} down after {_time:F2} s " +
                             $"({(trunkDown ? "trunk touched" : "cap")}), guard {Guard}");
                }

                Phase = next;
                _time = 0f;
                if (next == FallPhase.Easing)
                {
                    BeginEase();
                }
                else if (next == FallPhase.Off)
                {
                    Guard = FallGuard.None;
                    ended = true;
                    return false;
                }
            }

            switch (Phase)
            {
                case FallPhase.Falling:
                    Fall();
                    break;
                case FallPhase.Ground:
                    Hold();
                    break;
                default:
                    Ease();
                    break;
            }

            return true;
        }

        private void SetGuard(FallGuard guard)
        {
            if (guard != Guard)
            {
                Guard = guard;
                Choices++;
            }
        }

        private FallPart Part(int hit)
        {
            if (hit == Ragdoll.HeadIndex)
            {
                return FallPart.Head;
            }

            return _arm[hit] ? FallPart.Arm : _leg[hit] ? FallPart.Leg : FallPart.Torso;
        }

        // The blow folds the body where it lands, the legs give, the rest holds its tone or reaches for the guard.
        private void Fall()
        {
            float t = _time;
            float limp = _config.LimpMuscleWeight;
            for (int i = 1; i < _peak.Length; i++)
            {
                if (!_ragdoll.HasJoint(i))
                {
                    continue;
                }

                bool struck = _hops[i] >= 0;
                if (struck && t < _config.FallImpactTime)
                {
                    Tone(i, 0f);
                }
                else if (_leg[i] && Guard != FallGuard.None && t < 2f * _config.FallBuckleTime)
                {
                    // Awake, the knees bend into the guard's crouch as they give.
                    float give = t / Mathf.Max(1e-4f, 2f * _config.FallBuckleTime);
                    Reach(i, _config.FallGuardStrength * (1f - give), 1f);
                }
                else if (_leg[i])
                {
                    Tone(i, Mathf.Lerp(_config.FallToneWeight, limp, t / Mathf.Max(1e-4f, _config.FallBuckleTime)));
                }
                else if (Guard == FallGuard.None)
                {
                    // Switched off it sags quickly; awake without guard clips it holds the pose it fell in a while.
                    float span = _awake ? _config.LimpTime : _config.FallUnconsciousTime;
                    Tone(i, Mathf.Lerp(_config.FallToneWeight, _awake ? limp : 0f, t / Mathf.Max(1e-4f, span)));
                }
                else
                {
                    // A bone the blow folded comes back to the guard after the impact.
                    float ramp = struck ? SmoothStep(t - _config.FallImpactTime, _config.FallGuardRampTime) : 1f;
                    Reach(i, _config.FallGuardStrength, ramp);
                }
            }
        }

        // The trunk is down: the guard holds weakly, the legs lie limp.
        private void Hold()
        {
            for (int i = 1; i < _peak.Length; i++)
            {
                if (!_ragdoll.HasJoint(i))
                {
                    continue;
                }

                if (_leg[i] || Guard == FallGuard.None)
                {
                    Tone(i, _config.LimpMuscleWeight);
                }
                else
                {
                    Reach(i, _config.FallGroundStrength, 1f);
                }
            }
        }

        // The drive the limp fade would write, at weight w, toward the pose the body fell in.
        private void Tone(int i, float w)
        {
            Set(i, new Muscle
            {
                Target = _ragdoll.HoldTarget(i),
                Stiffness = _config.Spring * w,
                Damping = _config.Damper * w + _config.LimpDamper,
                MaxTorque = float.MaxValue,
            });
        }

        // Toward the guard clip's pose with a share of the joint's peak torque, as the flail reaches.
        private void Reach(int i, float strength, float ramp)
        {
            float ceiling = strength * _peak[i];
            float inertia = _inertia[i];
            float stiffness = FlailReflex.Stiffness(inertia, _config.FlailHz, ceiling, _config.FlailSoftestDegrees,
                _config.FlailStiffestDegrees);
            Set(i, new Muscle
            {
                Target = _ragdoll.PoseTarget(i),
                Stiffness = ramp * stiffness,
                Damping = FlailReflex.CriticalDamping(stiffness, inertia, Mathf.Max(ramp, 0.3f)),
                MaxTorque = ramp * ceiling,
            });
        }

        private void Set(int i, Muscle muscle)
        {
            _last[i] = muscle;
            _ragdoll.SetMuscle(i, muscle.Stiffness, muscle.Damping, muscle.MaxTorque, muscle.Target);
        }

        private void BeginEase()
        {
            for (int i = 1; i < _peak.Length; i++)
            {
                _from[i] = _last[i];
                _goal[i] = _arm[i] ? _from[i].Target : _ragdoll.HoldTarget(i);
            }
        }

        // From the last drive to the limp one, the arms last (as the flail eases).
        private void Ease()
        {
            float t = Mathf.Clamp01(_time / Mathf.Max(1e-6f, _config.FallEaseTime));
            float s = t * t * (3f - 2f * t);
            float armShare = SmoothStep(_time, _config.FallArmsTime);
            float tone = _config.Spring * _config.LimpMuscleWeight;
            float toneDamper = _config.Damper * _config.LimpMuscleWeight + _config.LimpDamper;
            for (int i = 1; i < _peak.Length; i++)
            {
                if (!_ragdoll.HasJoint(i))
                {
                    continue;
                }

                Muscle from = _from[i];
                Quaternion goal = _goal[i];
                float share = s;
                if (_arm[i])
                {
                    goal = Quaternion.Slerp(goal, _ragdoll.HoldTarget(i), armShare).normalized;
                    share = Mathf.Min(s, armShare);
                }

                float stiffness = from.Stiffness > 0f && tone > 0f
                    ? Mathf.Exp(Mathf.Lerp(Mathf.Log(from.Stiffness), Mathf.Log(tone), share))
                    : Mathf.Lerp(from.Stiffness, tone, share);
                float maxTorque = float.IsInfinity(from.MaxTorque) || from.MaxTorque >= float.MaxValue
                    ? float.MaxValue
                    : Mathf.Lerp(from.MaxTorque, Mathf.Max(from.MaxTorque, _peak[i]), share);
                _ragdoll.SetMuscle(i, stiffness, Mathf.Lerp(from.Damping, toneDamper, share), maxTorque,
                    Quaternion.Slerp(from.Target, goal, share).normalized);
            }
        }

        private static float SmoothStep(float value, float span)
        {
            float u = Mathf.Clamp01(value / Mathf.Max(1e-6f, span));
            return u * u * (3f - 2f * u);
        }

        private static bool Descends(int bone, int ancestor, int[] parents)
        {
            for (int at = bone; at >= 0; at = parents[at])
            {
                if (at == ancestor)
                {
                    return true;
                }
            }

            return false;
        }

        private struct Muscle
        {
            public Quaternion Target;
            public float Stiffness;
            public float Damping;
            public float MaxTorque;
        }
    }
}
