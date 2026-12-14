namespace Rubickanov.Characters.Netcode
{
    /// <summary>What the owner does with a state built at the tick (<see cref="QuietSends"/>).</summary>
    public enum QuietVerdict
    {
        /// <summary>Equal to the last one sent, and neither a keep-alive nor held: not sent.</summary>
        Skip,

        /// <summary>Sent.</summary>
        Send,

        /// <summary>
        /// A change after skipped states: the last state sent goes out again first, stamped at the last skipped one, so
        /// a copy starts from rest on time instead of sliding over the whole quiet gap.
        /// </summary>
        Resume,
    }

    /// <summary>
    /// The owner's rule for a stream of states built at the tick rate: a state equal to the last one sent is skipped,
    /// but one goes out every <see cref="KeepAlive"/> anyway (a lost one or a late joiner is right soon), and after a
    /// change the stream keeps the tick rate for <see cref="Hold"/> (a lost change is repaired fast).
    /// </summary>
    public struct QuietSends
    {
        /// <summary>A quiet stream still sends this often, s.</summary>
        public const double KeepAlive = 0.5;

        /// <summary>After a change every state goes out for this long, s.</summary>
        public const double Hold = 0.5;

        /// <summary>Development switch: off, every state goes out as before quiet streams (an A/B check).</summary>
        public static bool On { get; set; } = true;

        // Tick times are sums of float steps: a keep-alive due on this tick must not slip to the next.
        private const double Slack = 1e-4;

        private bool _started;
        private bool _skipped;
        private double _sentAt;
        private double _holdUntil;

        /// <summary>The verdict for the state built at <paramref name="time"/>, recorded as done.</summary>
        /// <param name="same">The state equals the last one sent and nothing asked for it to go out.</param>
        public QuietVerdict Next(double time, bool same)
        {
            same &= On;
            if (!_started || !same)
            {
                bool resume = _started && _skipped;
                _started = true;
                _skipped = false;
                _sentAt = time;
                _holdUntil = time + Hold;
                return resume ? QuietVerdict.Resume : QuietVerdict.Send;
            }

            if (time < _holdUntil - Slack || time - _sentAt >= KeepAlive - Slack)
            {
                _skipped = false;
                _sentAt = time;
                return QuietVerdict.Send;
            }

            _skipped = true;
            return QuietVerdict.Skip;
        }

        /// <summary>Starts over: the next state goes out as a change (a new stream, a new sender).</summary>
        public void Reset() => this = default;
    }

    /// <summary>Development counters of what owners on this machine sent and skipped, since start (main thread).</summary>
    public static class CharacterNetStats
    {
        /// <summary>Character snapshots sent (a resume's repeated rest included).</summary>
        public static long Snapshots { get; private set; }

        /// <summary>Character snapshots built at the tick and skipped as equal to the last one sent.</summary>
        public static long SnapshotsSkipped { get; private set; }

        /// <summary>Ragdoll poses sent (a resume's repeated rest included).</summary>
        public static long Poses { get; private set; }

        /// <summary>Ragdoll poses skipped.</summary>
        public static long PosesSkipped { get; private set; }

        internal static void Count(QuietVerdict verdict, bool pose)
        {
            int sent = verdict == QuietVerdict.Resume ? 2 : verdict == QuietVerdict.Send ? 1 : 0;
            int skipped = verdict == QuietVerdict.Skip ? 1 : 0;
            if (pose)
            {
                Poses += sent;
                PosesSkipped += skipped;
            }
            else
            {
                Snapshots += sent;
                SnapshotsSkipped += skipped;
            }
        }
    }
}
