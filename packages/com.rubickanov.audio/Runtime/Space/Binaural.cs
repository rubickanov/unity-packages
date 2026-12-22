using System;
using System.Runtime.InteropServices;
using AOT;
using Rubickanov.Log;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Rubickanov.Audio
{
    /// <summary>
    /// HRTF for kinds marked <see cref="SoundKind.Binaural"/>: Steam Audio's spatializer, direct path only. Distance
    /// stays on the kind's rolloff curve, air and occlusion on its low-pass, reverb on the zones; Steam Audio only
    /// places the sound around the head. Off until a game calls <see cref="Start"/>.
    /// </summary>
    public static class Binaural
    {
        public const string PluginName = "Steam Audio Spatializer";

        private static readonly LogChannel Channel = LogChannel.Get("Audio");

        // Steam's HRTF gain, so a binaural source sums as loud in both ears as the panned one once any panned 3D sound
        // has played (before that the spatializer is ~2.7 dB louder; measured, README).
        internal const float HrtfVolume = 1.46f;

        // Kept alive for the context's life: native code calls it, and a collected delegate would crash it.
        private static readonly Native.LogCallback LogKept = Log;

        private static IntPtr _context;
        private static IntPtr _hrtf;
        private static bool _loaded;
        // The output an HRTF was last asked for.
        private static int _rate;
        private static int _frame;
        private static bool _on = true;
        private static int _scopes;

        /// <summary>Steam Audio is up: its context and HRTF are handed to the spatializer.</summary>
        public static bool Ready { get; private set; }

        /// <summary>What <see cref="Start"/> failed on, or null.</summary>
        public static string? Error { get; private set; }

        /// <summary>The A/B switch: false puts every kind back on Unity's panner and head shadow.</summary>
        public static bool On
        {
            get => _on;
            set
            {
                if (_on == value) return;
                _on = value;
                SoundSpace.Reshape();
            }
        }

        /// <summary>The kind gets HRTF now.</summary>
        public static bool Applies(SoundKind kind) => Ready && _on && kind.Binaural;

        /// <summary>Sources without the spatializer whose spread 0 was raised by <see cref="KeepSpread"/> (consoles).</summary>
        public static int SpreadRaised { get; private set; }

        private const float SpreadSweepEvery = 2f;
        private const float AnchorEvery = 0.5f;
        private static float _nextSweep;
        private static float _nextAnchor;
        private static AudioSource? _anchor;

        /// <summary>
        /// While HRTF is on, every 2 s: a playing scene's sources without the spatializer get at least
        /// <see cref="SoundMath.MinSpread"/>, those the game or a plugin left at 0 (see MinSpread: one of them would put
        /// every HRTF sound 3 dB up until another sound plays). The first few are logged, to fix at their source.
        /// </summary>
        internal static void KeepSpread(float now)
        {
            if (!Ready || !_on) return;
            if (now >= _nextAnchor)
            {
                // The state follows the last voice started without the spatializer: a sound of ours a plugin's
                // spread-0 one cannot outlast for more than this.
                _nextAnchor = now + AnchorEvery;
                Anchor()?.Play();
            }

            if (now < _nextSweep) return;
            _nextSweep = now + SpreadSweepEvery;
            foreach (AudioSource s in Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude))
            {
                if (s.spatialize || s.spread >= SoundMath.MinSpread) continue;
                s.spread = SoundMath.MinSpread;
                if (++SpreadRaised <= 20) Channel.Info($"spread 0 raised to {SoundMath.MinSpread} on {s.name}");
            }
        }

        /// <summary>A kind-less source marked binaural (<see cref="SoundSpace.ShapeBinaural"/>) gets HRTF now.</summary>
        public static bool AppliesLoose => Ready && _on;

        /// <summary>
        /// Loads Steam Audio with its default HRTF and hands both to its spatializer, once per process: after
        /// <see cref="Stop"/> it is reused. Safe to call again; false (and <see cref="Error"/>) when the platform or the
        /// libraries are missing, in which case every kind stays panned. The project must pick the spatializer (Audio
        /// settings, Spatializer Plugin): a player cannot, and reports no name early, so it is not checked here.
        /// </summary>
        public static bool Start()
        {
            if (Ready) return true;
            if (!_loaded)
            {
                try
                {
                    // A context left by an earlier domain (an editor reload drops these statics, not the plugin's).
                    Native.iplUnityTerminate();
                    var settings = new Native.ContextSettings
                    {
                        Version = Native.Version,
                        Log = LogKept,
                        Simd = Native.SimdLevel.Avx2,
                    };
                    if (Native.iplContextCreate(ref settings, out _context) != Native.Status.Success)
                        return Fail("context");

                    if (!MakeHrtf(out _hrtf))
                    {
                        Native.iplContextRelease(ref _context);
                        return Fail("HRTF");
                    }

                    Native.iplUnityInitialize(_context);
                    Native.iplUnitySetHRTF(_hrtf);
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
                {
                    return Fail(e.Message);
                }

                _loaded = true;
            }

            Ready = true;
            Error = null;
            SoundSpace.Reshape();
            return true;
        }

        // The default HRTF at the output's rate and block.
        private static bool MakeHrtf(out IntPtr made)
        {
            AudioSettings.GetDSPBufferSize(out _frame, out _);
            _rate = AudioSettings.outputSampleRate;
            var audio = new Native.AudioSettings { SamplingRate = _rate, FrameSize = _frame };
            var hrtf = new Native.HrtfSettings { Type = Native.HrtfType.Default, Volume = HrtfVolume, NormType = Native.HrtfNorm.None };
            return Native.iplHRTFCreate(_context, ref audio, ref hrtf, out made) == Native.Status.Success;
        }

        // A new output device or AudioSettings.Reset: every spatializer is back at its own parameters, a clip made in
        // code has lost its samples (the anchor's), and another rate or block needs an HRTF of its own. The old HRTF is
        // left alone, as in Stop: the audio thread may be inside it.
        private static void OnOutputChanged(bool deviceChanged)
        {
            if (_anchor != null) Object.Destroy(_anchor.gameObject);
            _anchor = null;
            _nextAnchor = 0f;
            if (_loaded)
            {
                AudioSettings.GetDSPBufferSize(out int frame, out _);
                int was = _rate;
                if (was != AudioSettings.outputSampleRate || _frame != frame)
                {
                    if (MakeHrtf(out IntPtr made))
                    {
                        _hrtf = made;
                        Native.iplUnitySetHRTF(_hrtf);
                        Channel.Info($"HRTF made again: {was} -> {_rate} Hz");
                    }
                    else
                    {
                        Channel.Warn($"HRTF not made for {_rate} Hz, the one for {was} Hz stays");
                    }
                }
            }

            SoundSpace.Reconfigure();
        }

        /// <summary>
        /// <see cref="Start"/> for a scope's life: binaural while any scope lives, and the last one disposed calls
        /// <see cref="Stop"/>.
        /// </summary>
        public static IDisposable Begin()
        {
            _scopes++;
            Start();
            return new Scope();
        }

        /// <summary>
        /// Every kind back on Unity's panner and head shadow, playing sources too. Steam Audio stays loaded for the
        /// next <see cref="Start"/>: the audio thread may still be inside the spatializer of a source just switched,
        /// and releasing the HRTF under it would crash.
        /// </summary>
        public static void Stop()
        {
            if (!Ready) return;
            Ready = false;
            SoundSpace.Reshape();
        }

        /// <summary>The spatializer's parameters on a binaural source: HRTF on the direct path, nothing else.</summary>
        internal static void Configure(AudioSource source)
        {
            source.SetSpatializerFloat(Native.ApplyAirAbsorption, 0f);
            source.SetSpatializerFloat(Native.ApplyDistanceAttenuation, 1f);
            source.SetSpatializerFloat(Native.UseUnityCurve, 1f);
            source.SetSpatializerFloat(Native.Interpolation, 1f);
            source.SetSpatializerFloat(Native.DirectBinaural, 1f);
        }

        // A silent 2D voice at the least spread, restarted by KeepSpread. Never in tests or edit mode.
        private static AudioSource? Anchor()
        {
            if (_anchor != null || !Application.isPlaying) return _anchor;
            var go = new GameObject("[Binaural spread anchor]") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(go);
            _anchor = go.AddComponent<AudioSource>();
            _anchor.clip = AudioClip.Create("silence", 256, 1, Mathf.Max(8000, AudioSettings.outputSampleRate), false);
            _anchor.spatialBlend = 0f;
            _anchor.spread = SoundMath.MinSpread;
            _anchor.priority = 0;
            _anchor.playOnAwake = false;
            _anchor.ignoreListenerPause = true;
            _anchor.bypassReverbZones = true;
            return _anchor;
        }

        private sealed class Scope : IDisposable
        {
            private bool _done;

            public void Dispose()
            {
                if (_done) return;
                _done = true;
                if (--_scopes == 0) Stop();
            }
        }

        // Play Mode without a domain reload keeps statics: a new session starts with no scopes and the switch on.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSession()
        {
            _scopes = 0;
            _on = true;
            Ready = false;
            // Before any service is made, so its loops start again on an HRTF that fits the output.
            AudioSettings.OnAudioConfigurationChanged -= OnOutputChanged;
            AudioSettings.OnAudioConfigurationChanged += OnOutputChanged;
        }

        // Tests: Ready without the native plugin (a batch editor has no audio).
        internal static void Pretend(bool ready)
        {
            _nextSweep = 0f;
            _nextAnchor = 0f;
            Ready = ready;
            SoundSpace.Reshape();
        }

        private static bool Fail(string what)
        {
            Error = what;
            Channel.Warn("Binaural off: " + what);
            return false;
        }

        [MonoPInvokeCallback(typeof(Native.LogCallback))]
        private static void Log(Native.LogLevel level, string message)
        {
            if (level == Native.LogLevel.Error) Channel.Error("Steam Audio: " + message);
            else if (level == Native.LogLevel.Warning) Channel.Warn("Steam Audio: " + message);
        }

        // Steam Audio 4.8's C API, only what the direct path needs.
        private static class Native
        {
            public const uint Version = (4u << 16) | (8u << 8) | 1u;

            // The spatializer's parameter indices (spatialize_effect.cpp, Params).
            public const int ApplyDistanceAttenuation = 0;
            public const int ApplyAirAbsorption = 1;
            public const int Interpolation = 7;
            public const int UseUnityCurve = 9;
            public const int DirectBinaural = 29;

            public enum Status { Success, Failure, OutOfMemory, Initialization }
            public enum LogLevel { Info, Warning, Error, Debug }
            public enum SimdLevel { Sse2, Sse4, Avx, Avx2, Avx512 }
            public enum HrtfType { Default, Sofa }
            public enum HrtfNorm { None, Rms }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            public delegate void LogCallback(LogLevel level, string message);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            public delegate IntPtr AllocateCallback(UIntPtr size, UIntPtr alignment);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            public delegate void FreeCallback(IntPtr block);

            [StructLayout(LayoutKind.Sequential)]
            public struct ContextSettings
            {
                public uint Version;
                public LogCallback Log;
                public AllocateCallback? Allocate;
                public FreeCallback? Free;
                public SimdLevel Simd;
                public int Flags;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct AudioSettings
            {
                public int SamplingRate;
                public int FrameSize;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HrtfSettings
            {
                public HrtfType Type;
                public string? SofaFileName;
                public IntPtr SofaData;
                public int SofaDataSize;
                public float Volume;
                public HrtfNorm NormType;
            }

            [DllImport("phonon")]
            public static extern Status iplContextCreate(ref ContextSettings settings, out IntPtr context);

            [DllImport("phonon")]
            public static extern void iplContextRelease(ref IntPtr context);

            [DllImport("phonon")]
            public static extern Status iplHRTFCreate(IntPtr context, ref AudioSettings audio, ref HrtfSettings settings, out IntPtr hrtf);

            [DllImport("phonon")]
            public static extern void iplHRTFRelease(ref IntPtr hrtf);

            [DllImport("audioplugin_phonon")]
            public static extern void iplUnityInitialize(IntPtr context);

            [DllImport("audioplugin_phonon")]
            public static extern void iplUnitySetHRTF(IntPtr hrtf);

            [DllImport("audioplugin_phonon")]
            public static extern void iplUnityTerminate();
        }
    }
}
