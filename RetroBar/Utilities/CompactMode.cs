using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using ManagedShell.Common.Logging;

namespace RetroBar.Utilities
{
    /// <summary>
    /// Applies the optional "make it more compact" layout tweaks on top of whatever
    /// the current theme defines. Everything is reverted when a toggle is turned off,
    /// so themes keep looking exactly as before by default.
    /// </summary>
    internal static class CompactMode
    {
        // Keys we currently shadow at application level. The originals always come
        // from the (merged) theme dictionaries, so removing our entry restores them.
        private static readonly HashSet<string> overriddenKeys = new HashSet<string>();

        /// <summary>Re-applies every override from scratch.</summary>
        public static void Apply()
        {
            Restore();

            try
            {
                if (Settings.Instance.CompactTaskButtons)
                {
                    ApplyCompactTaskButtons();
                }

                if (Settings.Instance.IconOnlyTaskButtons)
                {
                    ApplyIconOnlyTaskButtons();
                }

                if (Settings.Instance.CompactNotifyArea)
                {
                    ApplyCompactNotifyArea();
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"CompactMode: unable to apply compact layout: {ex.Message}");
            }
        }

        // Small task icon (see the "TaskIcon" style in the themes) plus its spacing, and an
        // allowance for the padding/borders a task button template adds around its content.
        private const double IconWidth = 16d;
        private const double IconSpacing = 3d;
        private const double ButtonChrome = 22d;

        private static void Restore()
        {
            foreach (string key in overriddenKeys)
            {
                Application.Current.Resources.Remove(key);
            }

            overriddenKeys.Clear();
        }

        private static void Override(string key, object value)
        {
            overriddenKeys.Add(key);
            Application.Current.Resources[key] = value;
        }

        private static T Get<T>(string key, T fallback)
        {
            return Application.Current.TryFindResource(key) is T value ? value : fallback;
        }

        private static void ApplyCompactTaskButtons()
        {
            double width = Get("TaskButtonWidth", 160d);
            double minWidth = Get("TaskButtonMinWidth", 45d);
            Thickness margin = Get("TaskButtonMargin", new Thickness(0, 0, 3, -1));

            Override("TaskButtonWidth", Math.Max(90d, Math.Round(width * 0.85)));
            Override("TaskButtonMinWidth", Math.Max(30d, Math.Round(minWidth * 0.8)));
            Override("TaskButtonMargin", new Thickness(margin.Left, margin.Top, Math.Max(1d, margin.Right - 2d), margin.Bottom));
        }

        private static void ApplyIconOnlyTaskButtons()
        {
            double margin = 0;

            if (Application.Current.TryFindResource("TaskButtonMargin") is Thickness currentMargin)
            {
                margin = currentMargin.Left + currentMargin.Right;
            }

            // A small icon is 16px wide with 3px spacing, and the themes' button templates
            // add about 18px of padding/borders. Anything narrower clips the icon, so this
            // stays comfortably above that.
            double iconWidth = IconWidth + IconSpacing + ButtonChrome;
            Override("TaskButtonWidth", Math.Max(40d, iconWidth + margin));
            Override("TaskButtonMinWidth", Math.Max(40d, iconWidth + margin));

            WrapStyle("TaskLabel", typeof(TextBlock), style => style.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed)));
        }

        private static void ApplyCompactNotifyArea()
        {
            WrapStyle("NotifyIcon", typeof(Image), style => style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 1, 0))));
            WrapStyle("Clock", typeof(TextBlock), style => style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0))));
        }

        /// <summary>
        /// Creates a copy of a theme style with one extra setter. Theme triggers
        /// (e.g. margins on a vertical taskbar) still take precedence.
        /// </summary>
        private static void WrapStyle(string key, Type targetType, Action<Style> customize)
        {
            if (!(Application.Current.TryFindResource(key) is Style baseStyle))
            {
                return;
            }

            Style style = new Style(targetType, baseStyle);
            customize(style);

            Override(key, style);
        }
    }
}
