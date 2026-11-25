using UnityEngine;

namespace Rubickanov.DevConsole
{
    /// <summary>Which rows of a long suggestion list the dropdown shows.</summary>
    internal static class SuggestionScroll
    {
        /// <summary>
        /// The first shown row after <paramref name="selected"/> became the highlighted one: <paramref name="first"/>
        /// if the selection is already in view, else the nearest window that holds it.
        /// </summary>
        public static int Follow(int first, int selected, int count, int visible)
        {
            if (selected < first) first = selected;
            else if (selected >= first + visible) first = selected - visible + 1;
            return Clamp(first, count, visible);
        }

        /// <summary><paramref name="first"/> kept so the window stays inside the list.</summary>
        public static int Clamp(int first, int count, int visible) => Mathf.Clamp(first, 0, Mathf.Max(0, count - visible));
    }
}
