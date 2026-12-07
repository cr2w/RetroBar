using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ManagedShell.Common.Logging;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Interfaces;
using ManagedShell.WindowsTasks;

namespace RetroBar.Utilities
{
    /// <summary>
    /// Pin/unpin and button arrangement for the pinned apps shown on the RetroBar taskbar.
    ///
    /// Pinning writes a shortcut into the Windows pinned folder (the same place Explorer
    /// uses), unpinning removes it again. The order the user arranges by dragging or with
    /// the context menu is kept in the settings, so it survives restarts and is not undone
    /// by the pin order Windows reports.
    /// </summary>
    internal static class PinnedAppManager
    {
        /// <summary>True when a button for this window is a pinned app.</summary>
        public static bool IsPinned(ApplicationWindow window)
        {
            return window != null && PinnedTaskbarOrder.GetPinnedOrderIndex(window) != int.MaxValue;
        }

        /// <summary>The pinned item a window belongs to, or null.</summary>
        public static PinnedTaskbarItem GetPin(ApplicationWindow window)
        {
            if (window == null)
            {
                return null;
            }

            int index = PinnedTaskbarOrder.GetPinnedOrderIndex(window);

            if (index == int.MaxValue)
            {
                return null;
            }

            IReadOnlyList<PinnedTaskbarItem> pins = PinnedTaskbarOrder.GetPinnedItems();

            return index >= 0 && index < pins.Count ? pins[index] : null;
        }

        /// <summary>Pins a running app: creates its shortcut in the Windows pinned folder.</summary>
        public static bool TryPin(ApplicationWindow window)
        {
            if (window == null || IsPinned(window))
            {
                return false;
            }

            string target = window.WinFileName;

            if (string.IsNullOrEmpty(target))
            {
                // Packaged app: pin it through its AppUserModelID shortcut.
                string appUserModelId = window.AppUserModelID;

                if (string.IsNullOrEmpty(appUserModelId))
                {
                    return false;
                }

                return CreateShortcut("explorer.exe", @"shell:AppsFolder\" + appUserModelId, window.WinFileDescription, appUserModelId);
            }

            return CreateShortcut(target, string.Empty, window.WinFileDescription, null);
        }

        private static bool CreateShortcut(string target, string arguments, string description, string appUserModelId)
        {
            try
            {
                string name = SanitizeName(string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(target) : description);
                string folder = PinnedTaskbarOrder.PinnedFolder;
                Directory.CreateDirectory(folder);

                string linkPath = Path.Combine(folder, name + ".lnk");
                int counter = 2;

                while (File.Exists(linkPath))
                {
                    linkPath = Path.Combine(folder, $"{name} ({counter++}).lnk");
                }

                IShellLink link = ShellLinkHelper.Create();

                if (link == null)
                {
                    return false;
                }

                link.SetPath(target);

                if (!string.IsNullOrEmpty(arguments))
                {
                    link.SetArguments(arguments);
                }

                string workingDirectory = Path.GetDirectoryName(target);

                if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                {
                    link.SetWorkingDirectory(workingDirectory);
                }

                link.SetDescription(string.IsNullOrWhiteSpace(description) ? name : description);
                ShellLinkHelper.Save(link, linkPath);

                if (appUserModelId != null)
                {
                    // The AppUserModelID is part of the identity; remember the pin order so the
                    // new button lands at the end of the pinned buttons.
                    RemoveHidden(linkPath);
                    RemoveHidden(appUserModelId);
                }
                else
                {
                    RemoveHidden(linkPath);
                }

                PinnedTaskbarOrder.Invalidate();
                ShellLogger.Info($"PinnedAppManager: pinned {linkPath}");
                return true;
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"PinnedAppManager: unable to pin {target}: {ex.Message}");
                return false;
            }
        }

        /// <summary>Unpins the app the window belongs to.</summary>
        public static bool TryUnpin(ApplicationWindow window)
        {
            return TryUnpin(GetPin(window));
        }

        /// <summary>Unpins a pin: removes its shortcut, or hides pins that only exist in Windows.</summary>
        public static bool TryUnpin(PinnedTaskbarItem pin)
        {
            if (pin == null)
            {
                return false;
            }

            bool removed = false;

            try
            {
                if (pin.HasShortcut && IsInPinnedFolders(pin.LinkPath))
                {
                    File.Delete(pin.LinkPath);
                    removed = true;
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"PinnedAppManager: unable to unpin {pin.DisplayName}: {ex.Message}");
            }

            if (!removed)
            {
                // Nothing to delete (packaged pin or a pin whose file lives elsewhere): hide it
                // instead of touching Windows' own state.
                List<string> hidden = Settings.Instance.HiddenPinnedApps ?? new List<string>();

                if (!hidden.Contains(pin.Identity, StringComparer.OrdinalIgnoreCase))
                {
                    hidden.Add(pin.Identity);
                    Settings.Instance.HiddenPinnedApps = hidden;
                }
            }

            ForgetInOrder(pin.Identity);
            PinnedTaskbarOrder.Invalidate();
            ShellLogger.Info($"PinnedAppManager: unpinned {pin.DisplayName}");

            return true;
        }

        /// <summary>Moves a pinned button one place to the left or right.</summary>
        public static bool Move(PinnedTaskbarItem pin, int offset)
        {
            if (pin == null || offset == 0)
            {
                return false;
            }

            List<string> order = PinnedTaskbarOrder.GetPinnedItems().Select(item => item.Identity).Where(identity => !string.IsNullOrEmpty(identity)).ToList();
            int index = order.FindIndex(identity => string.Equals(identity, pin.Identity, StringComparison.OrdinalIgnoreCase));
            int target = index + offset;

            if (index < 0 || target < 0 || target >= order.Count)
            {
                return false;
            }

            order.RemoveAt(index);
            order.Insert(target, pin.Identity);
            SaveOrder(order);

            return true;
        }

        /// <summary>
        /// Saves the order the user arranged. Every pin that is currently shown is included,
        /// so the arrangement is complete and stable.
        /// </summary>
        public static void SaveOrder(IEnumerable<string> identities)
        {
            List<string> order = identities.Where(identity => !string.IsNullOrEmpty(identity)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            Settings.Instance.PinnedAppOrder = order;
            PinnedTaskbarOrder.Invalidate();
        }

        /// <summary>The order currently shown, as identities.</summary>
        public static List<string> GetCurrentOrder()
        {
            return PinnedTaskbarOrder.GetPinnedItems().Select(item => item.Identity).Where(identity => !string.IsNullOrEmpty(identity)).ToList();
        }

        public static void ForgetInOrder(string identity)
        {
            if (string.IsNullOrEmpty(identity))
            {
                return;
            }

            List<string> order = Settings.Instance.PinnedAppOrder;

            if (order != null && order.RemoveAll(item => string.Equals(item, identity, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Settings.Instance.PinnedAppOrder = order;
            }
        }

        private static void RemoveHidden(string identity)
        {
            List<string> hidden = Settings.Instance.HiddenPinnedApps;

            if (hidden != null && hidden.RemoveAll(item => string.Equals(item, identity, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Settings.Instance.HiddenPinnedApps = hidden;
            }
        }

        private static bool IsInPinnedFolders(string path)
        {
            try
            {
                string folder = PinnedTaskbarOrder.PinnedFolder;

                return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "Pinned app";
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            string sanitized = new string(name.Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim();

            if (sanitized.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                sanitized = sanitized.Substring(0, sanitized.Length - 4);
            }

            return string.IsNullOrWhiteSpace(sanitized) ? "Pinned app" : sanitized;
        }
    }
}
