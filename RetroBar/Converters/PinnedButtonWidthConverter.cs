using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using RetroBar.Utilities;

namespace RetroBar.Converters
{
    /// <summary>
    /// Width of a pinned-but-closed app button: the same width as every other task button,
    /// except in icon-only mode where it shrinks to just the icon container instead.
    ///
    /// values[0..3] = the same inputs the normal task button width uses
    ///                (item index, base width, extra pixel count, buttons per row)
    /// values[4]    = Settings.IconOnlyTaskButtons (bool)
    /// values[5]    = Settings.ClosedPinnedAppStyle (ClosedPinnedAppDisplay)
    /// values[6]    = the task button margin the active theme uses (Thickness)
    /// </summary>
    public class PinnedButtonWidthConverter : IMultiValueConverter
    {
        // Small icon (16) + its spacing (3) + the padding/borders a task button template adds.
        private const double IconOnlyWidth = 41d;

        private readonly TaskButtonWidthConverter _taskButtonWidth = new TaskButtonWidthConverter();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 4)
            {
                return Binding.DoNothing;
            }

            object baseWidth = _taskButtonWidth.Convert(values, targetType, parameter, culture);
            object width = ToDouble(baseWidth);

            bool globalIconOnly = values.Length > 4 && values[4] is bool flag && flag;
            bool ownIconOnly = values.Length > 5 && values[5] is ClosedPinnedAppDisplay style && style == ClosedPinnedAppDisplay.IconOnly;

            if (width == null)
            {
                return Binding.DoNothing;
            }

            if (!globalIconOnly && !ownIconOnly)
            {
                return width;
            }

            double margin = 0;

            if (values.Length > 6 && values[6] is Thickness thickness)
            {
                margin = thickness.Left + thickness.Right;
            }

            // Never wider than the normal task button.
            return Math.Min((double)width, IconOnlyWidth + margin);
        }

        private static object ToDouble(object value)
        {
            return value is double width ? width : (object)null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
