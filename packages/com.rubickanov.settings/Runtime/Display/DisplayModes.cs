using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Rubickanov.Settings
{
    /// <summary>What the screen can be set to, apart from where the numbers come from (tests give their own).</summary>
    public interface IDisplayModes
    {
        /// <summary>The sizes the screen offers, smallest first, each once.</summary>
        IReadOnlyList<ScreenSize> Sizes { get; }

        /// <summary>The size the game shows now.</summary>
        ScreenSize Current { get; }

        /// <summary>The desktop's size on the monitor the game is on.</summary>
        ScreenSize Desktop { get; }

        /// <summary>The connected monitors' names, each its own; empty where they cannot be told.</summary>
        IReadOnlyList<string> Monitors { get; }

        /// <summary>The monitor the game is on, one of <see cref="Monitors"/>; empty when unknown.</summary>
        string Monitor { get; }
    }

    /// <summary>The screen's own sizes (<see cref="Screen.resolutions"/>) without the repeats for each refresh rate.</summary>
    public sealed class ScreenModes : IDisplayModes
    {
        public IReadOnlyList<ScreenSize> Sizes
        {
            get
            {
                Resolution[] resolutions = Screen.resolutions;
                var sizes = new ScreenSize[resolutions.Length];
                for (int i = 0; i < resolutions.Length; i++) sizes[i] = new ScreenSize(resolutions[i].width, resolutions[i].height);
                return Distinct(sizes);
            }
        }

        public ScreenSize Current => new(Screen.width, Screen.height);

        // Not Screen.currentResolution: on Windows a full screen window under the native size reads its own size there.
        public ScreenSize Desktop
        {
            get
            {
                DisplayInfo info = Screen.mainWindowDisplayInfo;
                return info.width > 0 && info.height > 0
                    ? new ScreenSize(info.width, info.height)
                    : new ScreenSize(Screen.currentResolution.width, Screen.currentResolution.height);
            }
        }

        public IReadOnlyList<string> Monitors => Names(Layout());

        public string Monitor
        {
            get
            {
                List<DisplayInfo> layout = Layout();
                int index = layout.IndexOf(Screen.mainWindowDisplayInfo);
                return index < 0 ? "" : Names(layout)[index];
            }
        }

        /// <summary>The connected monitor of that name; false when it is not there.</summary>
        public static bool TryFind(string monitor, out DisplayInfo display)
        {
            List<DisplayInfo> layout = Layout();
            int index = Array.IndexOf(Names(layout), monitor);
            display = index < 0 ? default : layout[index];
            return index >= 0;
        }

        /// <summary>The names as monitors are told apart: one without a name by its number, a second alike gets "(2)".</summary>
        public static string[] Distinct(IReadOnlyList<string> names)
        {
            var distinct = new string[names.Count];
            for (int i = 0; i < distinct.Length; i++)
            {
                string name = string.IsNullOrWhiteSpace(names[i]) ? (i + 1).ToString(CultureInfo.InvariantCulture) : names[i].Trim();
                string own = name;
                for (int n = 2; Array.IndexOf(distinct, own, 0, i) >= 0; n++) own = $"{name} ({n})";
                distinct[i] = own;
            }

            return distinct;
        }

        private static string[] Names(List<DisplayInfo> layout)
        {
            var names = new string[layout.Count];
            for (int i = 0; i < names.Length; i++) names[i] = layout[i].name;
            return Distinct(names);
        }

        private static List<DisplayInfo> Layout()
        {
            var layout = new List<DisplayInfo>();
            Screen.GetDisplayLayout(layout);
            return layout;
        }

        /// <summary>Each size once, without native, smallest area first (then narrowest).</summary>
        public static IReadOnlyList<ScreenSize> Distinct(IEnumerable<ScreenSize> sizes)
        {
            var list = new List<ScreenSize>();
            foreach (ScreenSize size in sizes)
            {
                if (!size.IsNative && !list.Contains(size)) list.Add(size);
            }

            list.Sort((a, b) =>
            {
                int area = (a.Width * a.Height).CompareTo(b.Width * b.Height);
                return area != 0 ? area : a.Width.CompareTo(b.Width);
            });
            return list;
        }
    }
}
