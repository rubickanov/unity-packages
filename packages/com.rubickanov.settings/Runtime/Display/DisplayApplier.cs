using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using R3;
using UnityEngine;

namespace Rubickanov.Settings
{
    /// <summary>
    /// Puts <see cref="DisplaySettings"/> on the screen at start and as they change. Nothing is switched that already is,
    /// so the first start with default settings changes nothing. The window and its size are left alone in the editor
    /// (the Game view is not the player's screen); vsync and the frame cap are not.
    /// </summary>
    public sealed class DisplayApplier : IDisposable
    {
        private readonly DisplaySettings _settings;
        private readonly IDisplayModes _modes;
        private readonly Action<string>? _log;
        private readonly CompositeDisposable _subscriptions = new();
        private bool _moving;
        private bool _disposed;

        /// <param name="log">Each apply, what was asked and, a frame later, what the screen became.</param>
        public DisplayApplier(DisplaySettings settings, IDisplayModes modes, Action<string>? log = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _modes = modes ?? throw new ArgumentNullException(nameof(modes));
            _log = log;
        }

        /// <summary>Applies now and on each change.</summary>
        public void Start()
        {
            _subscriptions.Add(_settings.Monitor.Live.Subscribe(_ => MoveAsync().Forget()));
            _subscriptions.Add(_settings.Window.Live.Subscribe(_ => ApplyScreen()));
            _subscriptions.Add(_settings.Size.Live.Subscribe(_ => ApplyScreen()));
            _subscriptions.Add(_settings.VSync.Live.Subscribe(_ => ApplyFrames()));
            _subscriptions.Add(_settings.FrameCap.Live.Subscribe(_ => ApplyFrames()));
        }

        public void Dispose()
        {
            _disposed = true;
            _subscriptions.Dispose();
        }

        /// <summary>The frame cap for a vsync and a cap setting: none while vsync paces the frames or with no cap.</summary>
        public static int TargetFrameRate(bool vsync, int cap) => vsync || cap <= 0 ? -1 : cap;

        public static FullScreenMode Mode(WindowMode window) =>
            window == WindowMode.Windowed ? FullScreenMode.Windowed : FullScreenMode.FullScreenWindow;

        /// <summary>
        /// The size to set for a saved one. A size past the desktop (another monitor, a hand-edited file) counts as
        /// native. Native is the desktop in a full screen window; in a window it is the size it already has, or from a
        /// full screen the largest offered size under the desktop (four fifths of it when none is).
        /// </summary>
        public static ScreenSize Resolve(ScreenSize saved, FullScreenMode mode, ScreenSize desktop, ScreenSize current,
            bool windowedNow, IReadOnlyList<ScreenSize> offered)
        {
            if (!saved.IsNative && (desktop.IsNative || (saved.Width <= desktop.Width && saved.Height <= desktop.Height)))
            {
                return saved;
            }

            if (mode != FullScreenMode.Windowed || desktop.IsNative)
            {
                return desktop;
            }

            if (windowedNow && !current.IsNative && current.Width < desktop.Width && current.Height < desktop.Height)
            {
                return current;
            }

            ScreenSize best = ScreenSize.Native;
            foreach (ScreenSize size in offered)
            {
                if (size.Width < desktop.Width && size.Height < desktop.Height)
                {
                    best = size;
                }
            }

            return best.IsNative ? new ScreenSize(desktop.Width * 4 / 5, desktop.Height * 4 / 5) : best;
        }

        // The window goes to the saved monitor first and takes its mode and size there: the desktop is that monitor's,
        // and a full screen window moved on Windows comes out at the native size. A window manager may refuse the move.
        private async UniTaskVoid MoveAsync()
        {
            if (Application.isEditor || _moving) return;
            string tried = "";
            while (!_disposed && _settings.Monitor.Value != tried)
            {
                tried = _settings.Monitor.Value;
                if (tried == _modes.Monitor || !ScreenModes.TryFind(tried, out DisplayInfo display)) continue;
                _moving = true;
                try
                {
                    await Screen.MoveMainWindowTo(in display, Corner(display));
                    await UniTask.DelayFrame(2);
                }
                catch (Exception e)
                {
                    _log?.Invoke($"Display: could not move to {tried}: {e.Message}");
                }
                finally
                {
                    _moving = false;
                }

                _log?.Invoke($"Display: asked for monitor {tried}, on {_modes.Monitor}.");
                if (!_disposed) ApplyScreen();
            }
        }

        // A window in the middle of the monitor's work area, a full screen one in its corner.
        private static Vector2Int Corner(DisplayInfo display)
        {
            if (Screen.fullScreenMode != FullScreenMode.Windowed) return Vector2Int.zero;
            RectInt area = display.workArea;
            return new Vector2Int(Math.Max(0, (area.width - Screen.width) / 2), Math.Max(0, (area.height - Screen.height) / 2));
        }

        private void ApplyScreen()
        {
            if (Application.isEditor || _moving) return;

            FullScreenMode mode = Mode(_settings.Window.Value);
            ScreenSize size = Resolve(_settings.Size.Value, mode, _modes.Desktop, _modes.Current,
                Screen.fullScreenMode == FullScreenMode.Windowed, _modes.Sizes);
            if (Screen.fullScreenMode == mode && Screen.width == size.Width && Screen.height == size.Height) return;

            Screen.SetResolution(size.Width, size.Height, mode);
            if (_log == null) return;
            _log($"Display: asked {size} {mode} (window {_settings.Window.Text}, size {_settings.Size.Text}).");
            LogLaterAsync().Forget();
        }

        private void ApplyFrames()
        {
            int vsync = _settings.VSync.Value ? 1 : 0;
            int rate = TargetFrameRate(_settings.VSync.Value, _settings.FrameCap.Value);
            if (QualitySettings.vSyncCount == vsync && Application.targetFrameRate == rate) return;
            QualitySettings.vSyncCount = vsync;
            Application.targetFrameRate = rate;
            _log?.Invoke($"Display: vsync {vsync}, frame rate {rate}.");
        }

        private async UniTaskVoid LogLaterAsync()
        {
            await UniTask.DelayFrame(1);
            _log?.Invoke($"Display: got {Screen.width}x{Screen.height} {Screen.fullScreenMode}.");
        }
    }
}
