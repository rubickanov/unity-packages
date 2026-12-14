using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Rubickanov.Characters.Netcode.Tests
{
    /// <summary>
    /// An owner that does not change sends keep-alives only, and any change at once; a copy fed such a stream starts
    /// moving from rest on time, without a pop or a rush, and replays each event once.
    /// </summary>
    public sealed class QuietSendsTests
    {
        private const double Tick = 1.0 / 30;
        private const float Speed = 5f;

        [Test]
        public void Next_EqualStates_SkipsButForHoldAndKeepAlives()
        {
            var sends = new QuietSends();
            var sent = new List<int>();
            QuietVerdict? firstAfterGap = null;
            for (int k = 0; k <= 60; k++)
            {
                // A change at tick 0, equal states after it, a change again at tick 50.
                QuietVerdict verdict = sends.Next(k * Tick, k != 0 && k != 50);
                if (verdict != QuietVerdict.Skip)
                {
                    sent.Add(k);
                }

                if (k == 50)
                {
                    firstAfterGap = verdict;
                }
            }

            int hold = (int)System.Math.Round(QuietSends.Hold / Tick);
            int keepAlive = (int)System.Math.Round(QuietSends.KeepAlive / Tick);
            for (int k = 0; k < hold; k++)
            {
                Assert.That(sent, Has.Member(k), $"Tick {k} is in the hold after the change.");
            }

            Assert.That(sent, Has.No.Member(hold + 1), "Past the hold an equal state is skipped.");
            Assert.That(sent, Has.Member(hold - 1 + keepAlive), "A keep-alive after the last state sent.");
            Assert.That(firstAfterGap, Is.EqualTo(QuietVerdict.Resume), "A change after skipped states resumes.");
            Assert.That(sent, Has.Member(51), "After the change the tick rate holds again.");
        }

        [Test]
        public void SameAs_ComparesEverythingButTime()
        {
            CharacterNetSnapshot a = Snapshot(1.0, Vector3.zero, 0);
            CharacterNetSnapshot b = a;
            b.Time = 2.0;
            b.Position += new Vector3(0.0005f, 0f, 0f);
            Assert.That(b.SameAs(a), Is.True, "Half a millimetre and another time are the same.");

            b.Position = a.Position + new Vector3(0.01f, 0f, 0f);
            Assert.That(b.SameAs(a), Is.False, "A centimetre is a change.");

            b = a;
            b.Aim = Quaternion.Euler(0f, 1f, 0f) * a.Aim;
            Assert.That(b.SameAs(a), Is.False, "A degree of aim is a change.");

            b = a;
            b.Swimming = true;
            Assert.That(b.SameAs(a), Is.False, "A flag is a change.");

            var writer = new CharacterNetPartWriter();
            writer.WriteByte(1);
            a.TryAddPart(3, writer);
            b = a;
            Assert.That(b.SameAs(a), Is.True);
            writer = new CharacterNetPartWriter();
            writer.WriteByte(2);
            b.Parts.Clear();
            b.TryAddPart(3, writer);
            Assert.That(b.SameAs(a), Is.False, "A part's byte is a change.");
        }

        [Test]
        public void Remote_QuietThenMoving_StartsOnTimeWithoutAPop()
        {
            var random = new System.Random(11);
            var body = new GameObject("RemoteBody").transform;
            try
            {
                var remote = new RemoteCharacterMotion(body, 0.1f, 5f);
                int jumps = 0;
                remote.Jumped += () => jumps++;

                // The owner: still to 2.2 s, walks a second (a jump at 2.5), still to 5.25 s (a jump in place at 4), walks
                // a second, still after; each start is between keep-alives. Its snapshots go through the quiet rule, each arriving 20-60 ms later.
                var sends = new QuietSends();
                CharacterNetSnapshot last = default;
                double skipped = 0;
                var inFlight = new List<(double Arrives, CharacterNetSnapshot Snapshot)>();
                int quietSends = 0;
                for (int k = 0; k * Tick < 8; k++)
                {
                    double t = k * Tick;
                    CharacterNetSnapshot snapshot = Snapshot(t, PathAt(t), (byte)((t >= 2.5 ? 1 : 0) + (t >= 4 ? 1 : 0)));
                    QuietVerdict verdict = sends.Next(t, snapshot.SameAs(last));
                    if (verdict == QuietVerdict.Skip)
                    {
                        skipped = t;
                        continue;
                    }

                    double arrives = t + 0.02 + 0.04 * random.NextDouble();
                    if (verdict == QuietVerdict.Resume)
                    {
                        CharacterNetSnapshot rest = last;
                        rest.Time = skipped;
                        inFlight.Add((arrives, rest));
                    }

                    inFlight.Add((arrives, snapshot));
                    last = snapshot;
                    if (t > 0.6 && t < 1.95)
                    {
                        quietSends++;
                    }
                }

                inFlight.Sort((a, b) => a.Arrives.CompareTo(b.Arrives));
                const float dt = 1f / 144;
                int next = 0;
                Vector3 shown = Vector3.zero;
                float fastest = 0f, worstError = 0f;
                double seenFirst = -1, seenSecond = -1;
                for (double now = 0; now < 8; now += dt)
                {
                    while (next < inFlight.Count && inFlight[next].Arrives <= now)
                    {
                        remote.Add(inFlight[next++].Snapshot);
                    }

                    remote.Update(dt);
                    if (now > 0.5)
                    {
                        fastest = Mathf.Max(fastest, Vector3.Distance(body.position, shown) / dt);
                        worstError = Mathf.Max(worstError, Vector3.Distance(body.position, PathAt(remote.Playback)));
                    }

                    if (seenFirst < 0 && body.position.x > 0.01f)
                    {
                        seenFirst = now;
                    }

                    if (seenSecond < 0 && body.position.x > Speed + 0.01f)
                    {
                        seenSecond = now;
                    }

                    shown = body.position;
                }

                double lag = System.Math.Max(seenFirst - 2.2, seenSecond - 5.25);
                TestContext.WriteLine($"{quietSends} sends in 1.35 quiet s, fastest shown {fastest:F2} m/s (walks at " +
                                      $"{Speed}), off the path {worstError * 100:F1} cm, starts {lag * 1000:F0} ms late");
                Assert.That(quietSends, Is.LessThanOrEqualTo(3), "Quiet, keep-alives only.");
                Assert.That(fastest, Is.LessThan(Speed * 1.15f), "No pop and no rush leaving quiet.");
                Assert.That(worstError, Is.LessThan(0.05f), "The copy stays on its owner's path.");
                Assert.That(lag, Is.LessThan(0.1 + 0.06 + Tick), "It starts within the delay, the latency and a tick.");
                Assert.That(jumps, Is.EqualTo(2), "Each jump is replayed once.");
            }
            finally
            {
                Object.DestroyImmediate(body.gameObject);
            }
        }

        private static CharacterNetSnapshot Snapshot(double time, Vector3 position, byte jumps) => new()
        {
            Time = time,
            Position = position,
            Rotation = Quaternion.identity,
            Aim = Vector3.forward,
            Grounded = true,
            Jumps = jumps,
        };

        private static Vector3 PathAt(double t)
        {
            float first = (float)System.Math.Clamp(t - 2.2, 0.0, 1.0);
            float second = (float)System.Math.Clamp(t - 5.25, 0.0, 1.0);
            return new Vector3(Speed * (first + second), 0f, 0f);
        }
    }
}
