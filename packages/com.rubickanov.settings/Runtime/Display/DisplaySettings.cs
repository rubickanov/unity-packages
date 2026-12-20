using System;
using System.Collections.Generic;
using System.Globalization;

namespace Rubickanov.Settings
{
    /// <summary>
    /// The ready-made display settings: window or full screen, monitor, size, vsync, frame cap. Ids are
    /// <c>prefix.window</c>, <c>prefix.monitor</c>, <c>prefix.size</c>, <c>prefix.vsync</c>, <c>prefix.frameCap</c>. <see cref="DisplayApplier"/> puts them on the screen.
    /// </summary>
    public sealed class DisplaySettings
    {
        /// <summary>The frame caps offered; 0 is none.</summary>
        public static readonly int[] FrameCaps = { 30, 60, 90, 120, 144, 165, 240, 0 };

        private static readonly WindowMode[] Windows = { WindowMode.Fullscreen, WindowMode.Windowed };

        public DisplaySettings(SettingsStore store, string prefix = "display", WindowMode window = WindowMode.Fullscreen,
            bool vsync = true, int frameCap = 60)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            Prefix = prefix;
            Window = store.Enum(prefix + ".window", window);
            Monitor = store.Text(prefix + ".monitor", "");
            Size = store.Add(new Setting<ScreenSize>(prefix + ".size", ScreenSize.Native, SettingFormats.ScreenSize));
            VSync = store.Toggle(prefix + ".vsync", vsync);
            FrameCap = store.Choice(prefix + ".frameCap", frameCap, FrameCaps, SettingFormats.Int);
        }

        public string Prefix { get; }

        public Setting<WindowMode> Window { get; }

        /// <summary>The monitor's name (<see cref="IDisplayModes.Monitors"/>); empty leaves the game where it opens.</summary>
        public Setting<string> Monitor { get; }

        /// <summary>The window's or the full screen's size; <see cref="ScreenSize.Native"/> is the screen's own.</summary>
        public Setting<ScreenSize> Size { get; }

        public Setting<bool> VSync { get; }

        public ChoiceSetting<int> FrameCap { get; }

        /// <summary>
        /// Window, monitor (shown with more than one) and size (all keep-or-revert: picked freely, put on by APPLY under them and kept or reverted then;
        /// the sizes read when the section opens, native shown as the size it is now), vsync, and the frame cap (off
        /// while vsync is on).
        /// </summary>
        /// <param name="apply">
        /// False: no APPLY row; a new window or size goes on at once and asks to be kept (each change, as it is made).
        /// </param>
        public void AddRows(SectionBuilder section, IDisplayModes modes, bool apply = true)
        {
            if (modes == null) throw new ArgumentNullException(nameof(modes));
            string windowKey = Window.Id + "/";
            section.Choice(Window.Id, Window, Windows, mode => windowKey + SettingFormats.Enum<WindowMode>().Show(mode))
                .Resets(Window)
                .KeepOrRevert(apply);

            section.Choice(Monitor.Id, new ShownMonitor(Monitor, modes), () => modes.Monitors, name => name)
                .Resets(Monitor)
                .Visible(() => modes.Monitors.Count > 1)
                .KeepOrRevert(apply);

            var shown = new ShownSize(Size, modes);
            section.Choice(Size.Id, shown, () => Offered(modes, shown.Value), (size, text) => Show(size, text))
                .Resets(Size)
                .KeepOrRevert(apply);
            if (apply) section.ApplyRow();

            section.Toggle(VSync);
            section.Choice(FrameCap.Id, FrameCap, FrameCaps, (cap, text) => ShowCap(cap, text))
                .Enabled(() => !VSync.Value);
        }

        // Native shown as the size it is now; a revert puts native back, not that size.
        private sealed class ShownSize : ISettingValue<ScreenSize>, IRemembered
        {
            private readonly Setting<ScreenSize> _size;
            private readonly IDisplayModes _modes;

            public ShownSize(Setting<ScreenSize> size, IDisplayModes modes)
            {
                _size = size;
                _modes = modes;
            }

            public ScreenSize Value
            {
                get => _size.Value.IsNative ? _modes.Current : _size.Value;
                set => _size.Value = value;
            }

            public Action Remember()
            {
                ScreenSize was = _size.Value;
                return () => _size.Value = was;
            }
        }

        // The monitor it is on while none is saved or the saved one is gone; a revert goes back to that monitor.
        private sealed class ShownMonitor : ISettingValue<string>, IRemembered
        {
            private readonly Setting<string> _monitor;
            private readonly IDisplayModes _modes;

            public ShownMonitor(Setting<string> monitor, IDisplayModes modes)
            {
                _monitor = monitor;
                _modes = modes;
            }

            public string Value
            {
                get
                {
                    foreach (string name in _modes.Monitors)
                    {
                        if (name == _monitor.Value) return name;
                    }

                    return _modes.Monitor;
                }
                set => _monitor.Value = value;
            }

            public Action Remember()
            {
                string was = Value;
                return () => _monitor.Value = was;
            }
        }

        // The screen's sizes, and the size it has now when a dragged window is none of them.
        private static IReadOnlyList<ScreenSize> Offered(IDisplayModes modes, ScreenSize shown)
        {
            var sizes = new List<ScreenSize>(modes.Sizes) { shown };
            IReadOnlyList<ScreenSize> offered = ScreenModes.Distinct(sizes);
            return offered.Count > 0 ? offered : new[] { ScreenSize.Native };
        }

        private static string Show(ScreenSize size, ISettingsText text) => size.IsNative
            ? text.Get("settings.native")
            : size.Width.ToString(CultureInfo.InvariantCulture) + " × " + size.Height.ToString(CultureInfo.InvariantCulture);

        private static string ShowCap(int cap, ISettingsText text) =>
            cap > 0 ? cap.ToString(CultureInfo.InvariantCulture) : text.Get("settings.nocap");
    }
}
