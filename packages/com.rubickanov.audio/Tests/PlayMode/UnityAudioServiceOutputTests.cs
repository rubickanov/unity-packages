#if UNITY_EDITOR
// The SoundConfig API stays for older users; the package itself still serves it.
#pragma warning disable CS0618

using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.TestTools;

namespace Rubickanov.Audio.Tests
{
    // AudioSettings.Reset stops every source, as a new output device does. The clip is an asset: one made in code loses
    // its samples in a reset and cannot play again.
    public class UnityAudioServiceOutputTests
    {
        private const string ClipPath = "Packages/com.rubickanov.audio/Tests/PlayMode/Silence.wav";

        private AudioServiceConfig _config = null!;
        private UnityAudioService _service = null!;
        private GameObject _listener = null!;
        private AudioClip _clip = null!;
        private SoundCue _cue = null!;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _listener = new GameObject("Listener", typeof(AudioListener));
            _clip = UnityEditor.AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
            _cue = SoundCue.Create(new AudioResource[] { _clip }, maxInstances: 1);
            _config = ScriptableObject.CreateInstance<AudioServiceConfig>();
            _service = new UnityAudioService(_config);

            var probe = new GameObject("Probe").AddComponent<AudioSource>();
            probe.clip = _clip;
            probe.Play();
            yield return new WaitForSecondsRealtime(0.1f);
            bool live = probe.timeSamples > 0;
            Object.Destroy(probe.gameObject);
            if (!live) Assert.Ignore("No live audio output.");
        }

        [TearDown]
        public void TearDown()
        {
            AudioListener.pause = false;
            _service?.Dispose();
            Object.Destroy(_listener);
            Object.Destroy(_cue);
            Object.Destroy(_config);
        }

        [UnityTest]
        public IEnumerator Loop_OutputReset_PlaysOnAtItsVolume()
        {
            var loop = _service.Loop(_cue, 0.5f);
            var source = Source(_clip);
            yield return new WaitForSecondsRealtime(0.1f);

            Reset();
            yield return new WaitForSecondsRealtime(0.1f);

            Assert.IsTrue(_service.IsPlaying(loop));
            Assert.Greater(source.timeSamples, 0);
            Assert.AreEqual(0.5f, source.volume, 1e-4f);
        }

        [UnityTest]
        public IEnumerator Loop_OutputResetWhilePaused_PlaysOnAfterThePause()
        {
            _service.Loop(_cue);
            var source = Source(_clip);
            AudioListener.pause = true;
            yield return null;

            Reset();
            yield return new WaitForSecondsRealtime(0.1f);
            Assert.AreEqual(0, source.timeSamples, "paused");
            AudioListener.pause = false;
            yield return new WaitForSecondsRealtime(0.1f);

            Assert.IsTrue(source.isPlaying);
            Assert.Greater(source.timeSamples, 0);
        }

        [UnityTest]
        public IEnumerator Loop_StoppedBeforeOutputReset_StaysStopped()
        {
            var loop = _service.Loop(_cue);
            var source = Source(_clip);
            _service.Stop(loop);

            Reset();
            yield return null;

            Assert.IsFalse(source.isPlaying);
        }

        [UnityTest]
        public IEnumerator PlayMusic_OutputReset_PlaysOn()
        {
            object music = default(MusicConfig);
            typeof(MusicConfig).GetField("_resource", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(music, _clip);
            _service.PlayMusic((MusicConfig)music, 0f);
            var source = Source(_clip);

            Reset();
            yield return new WaitForSecondsRealtime(0.1f);

            Assert.IsTrue(source.isPlaying);
            Assert.Greater(source.timeSamples, 0);
        }

        [UnityTest]
        public IEnumerator Play_OutputReset_FreesItsCopy()
        {
            _service.Play(_cue);

            Reset();
            yield return null;
            yield return null;

            Assert.IsTrue(_service.Play(_cue).IsValid, "the copy that was cut no longer counts");
        }

        private static void Reset() => Assert.IsTrue(AudioSettings.Reset(AudioSettings.GetConfiguration()));

        private static AudioSource Source(AudioResource resource) =>
            Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude).Single(source => source.resource == resource);
    }
}
#endif
