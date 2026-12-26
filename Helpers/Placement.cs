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

        /// <summary>The same relative place on another monitor (pixels), whatever its size and scale.</summary>
        public static System.Windows.Point SameSpot(double centerX, double top, double scale, System.Drawing.Rectangle from, System.Drawing.Rectangle to, double toScale)
        {
            const double height = 34;
            double x = Math.Clamp((centerX - from.Left) / from.Width, 0, 1);
            double above = (top - from.Top) / scale, below = (from.Bottom - top) / scale - height;
            // Keeps the distance to the nearest edge, so an island close to the top stays close to the top
            double y = above <= below ? to.Top + above * toScale : to.Bottom - (below + height) * toScale;
            return new System.Windows.Point(to.Left + x * to.Width, y);
        }
    }
}
