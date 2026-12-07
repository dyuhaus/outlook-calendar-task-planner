using System;

namespace TaskPlanner.Core.Views
{
    /// <summary>The main window's size and place: what the owner last chose, else the default, always within the screen (v0.3.1, place from v0.3.2).</summary>
    public static class WindowSize
    {
        public const double DefaultWidth = 1240;
        public const double DefaultHeight = 820;
        public const double MinWidth = 560;
        public const double MinHeight = 400;

        /// <summary>Height of the title bar, which must be on a screen for the window to be dragged.</summary>
        public const double TitleBar = 40;

        /// <summary>How much of the title bar's width must be on a screen for a kept place to be used.</summary>
        public const double MinVisible = 100;

        /// <summary>
        /// Width and height to open with, in device-independent pixels, for a screen work area of the given size. With no kept
        /// size, the width is half the work area (from v0.3.2, Gate 3 check W2), so the window fits beside Outlook.
        /// </summary>
        public static (double Width, double Height) Fit(double? savedWidth, double? savedHeight, double workAreaWidth, double workAreaHeight)
        {
            var saved = Usable(savedWidth) && Usable(savedHeight);
            var width = saved ? savedWidth!.Value : Usable(workAreaWidth) ? Math.Min(DefaultWidth, workAreaWidth / 2) : DefaultWidth;
            var height = saved ? savedHeight!.Value : Math.Min(DefaultHeight, 0.95 * workAreaHeight);
            if (Usable(workAreaWidth))
            {
                width = Math.Min(width, workAreaWidth);
            }

            if (Usable(workAreaHeight))
            {
                height = Math.Min(height, workAreaHeight);
            }

            return (Math.Max(MinWidth, width), Math.Max(MinHeight, height));
        }

        /// <summary>
        /// The kept place (left and top edges) to open at, or null to open centred: nothing kept, a damaged value, or a place no
        /// longer on the screens (the virtual screen, which spans every monitor). The title bar must be on a screen, with at least
        /// <see cref="MinVisible"/> pixels of its width showing, so the window can always be dragged.
        /// </summary>
        public static (double Left, double Top)? Place(double? savedLeft, double? savedTop, double width, double height, double screenLeft, double screenTop, double screenWidth, double screenHeight)
        {
            if (!Finite(savedLeft) || !Finite(savedTop) || !Usable(width) || !Usable(height) || !Usable(screenWidth) || !Usable(screenHeight)
                || !Finite(screenLeft) || !Finite(screenTop))
            {
                return null;
            }

            var left = savedLeft!.Value;
            var top = savedTop!.Value;
            var titleBarOnScreen = top >= screenTop && top + TitleBar <= screenTop + screenHeight;
            var showing = Math.Min(left + width, screenLeft + screenWidth) - Math.Max(left, screenLeft);
            return titleBarOnScreen && showing >= MinVisible ? (left, top) : ((double Left, double Top)?)null;
        }

        private static bool Finite(double? value) => value != null && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);

        private static bool Usable(double? value) => value != null && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) && value.Value > 0;
    }
}
