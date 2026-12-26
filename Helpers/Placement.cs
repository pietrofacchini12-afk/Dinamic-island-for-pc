using System;
using System.Windows;

namespace DynamicIsland.Helpers
{
    public static class Placement
    {
        /// <summary>
        /// Where the island goes: it grows from its center downwards, but stays whole inside the monitor's work
        /// area. Near the right edge it therefore grows to the left, near the bottom it grows upwards.
        /// </summary>
        public static Rect Fit(double centerX, double top, double width, double height, Rect work)
        {
            const double margin = 4;
            double left = Math.Max(work.Left + margin, Math.Min(centerX - width / 2, work.Right - margin - width));
            double y = Math.Max(work.Top + margin, Math.Min(top, work.Bottom - margin - height));
            return new Rect(left, y, width, height);
        }
    }
}
