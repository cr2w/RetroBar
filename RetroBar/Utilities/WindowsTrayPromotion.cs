using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;
using ManagedShell.WindowsTray;
using RetroBar.Extensions;

namespace RetroBar.Utilities
{
    /// <summary>
    /// Reads which notification area icons Windows itself keeps on the taskbar
    /// ("always show all icons"/promoted icons in Settings ▸ Taskbar), so RetroBar
    /// can mirror the same set instead of only its own pinned list.
    /// </summary>
    internal static class WindowsTrayPromotion
    {
        private const string NotifyIconSettingsKey = @"Control Panel\NotifyIconSettings";
        private const string TrayNotifyKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\TrayNotify";

        private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(10);
        private static readonly object SyncRoot = new object();

        private static HashSet<string> _promotedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static DateTime _loadedAt = DateTime.MinValue;

        /// <summary>True when the given tray icon is promoted (shown on the Windows taskbar).</summary>
        public static bool IsPromoted(NotifyIcon icon)
        {
            if (icon == null)
            {
                return false;
            }

            string path = icon.Path;

            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            Refresh(false);

            lock (SyncRoot)
            {
                return _promotedPaths.Contains(path);
            }
        }

        /// <summary>Drops the cached list, so the next check reads the registry again.</summary>
        public static void Invalidate()
        {
            lock (SyncRoot)
            {
                _loadedAt = DateTime.MinValue;
            }
        }

        /// <summary>
        /// Reads the registry again and reports whether the promoted set changed.
        /// Used to refresh the tray only when Windows actually changed something.
        /// </summary>
        public static bool RefreshAndCheckChanged()
        {
            lock (SyncRoot)
            {
                HashSet<string> previous = _promotedPaths;
                Refresh(true);
                return !previous.SetEquals(_promotedPaths);
            }
        }

        private static bool Refresh(bool force)
        {
            lock (SyncRoot)
            {
                if (!force && DateTime.Now - _loadedAt < CacheLifetime)
                {
                    return false;
                }

                HashSet<string> promoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    ReadNotifyIconSettings(promoted);
                }
                catch (Exception)
                {
                    // Key missing (older Windows builds) - use the legacy list below.
                }

                if (promoted.Count == 0)
                {
                    try
                    {
                        ReadLegacyPromotedIcons(promoted);
                    }
                    catch (Exception)
                    {
                    }
                }

                _promotedPaths = promoted;
                _loadedAt = DateTime.Now;
                return true;
            }
        }

        /// <summary>
        /// Windows 10 1709+ / Windows 11: one subkey per tray icon, "IsPromoted" = 1
        /// when the icon is shown on the taskbar.
        /// </summary>
        private static void ReadNotifyIconSettings(HashSet<string> promoted)
        {
            using (RegistryKey root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsKey))
            {
                if (root == null)
                {
                    return;
                }

                foreach (string subKeyName in root.GetSubKeyNames())
                {
                    using (RegistryKey subKey = root.OpenSubKey(subKeyName))
                    {
                        if (subKey == null)
                        {
                            continue;
                        }

                        object isPromoted = subKey.GetValue("IsPromoted");

                        if (!(isPromoted is int value) || value == 0)
                        {
                            continue;
                        }

                        if (subKey.GetValue("ExecutablePath") is string executablePath && executablePath.Length > 0)
                        {
                            promoted.Add(executablePath);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Windows 7/8/early 10: "PromotedIcon1"/"PromotedIcon2" binary blobs that
        /// contain the executable path of the promoted icon.
        /// </summary>
        private static void ReadLegacyPromotedIcons(HashSet<string> promoted)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(TrayNotifyKey))
            {
                if (key == null)
                {
                    return;
                }

                foreach (string valueName in new[] { "PromotedIcon1", "PromotedIcon2" })
                {
                    if (!(key.GetValue(valueName) is byte[] blob) || blob.Length == 0)
                    {
                        continue;
                    }

                    foreach (string path in ExtractPaths(blob))
                    {
                        promoted.Add(path);
                    }
                }
            }
        }

        private static IEnumerable<string> ExtractPaths(byte[] blob)
        {
            // The blobs store the path as UTF-16; read the whole buffer as
            // wide chars and pull out anything that looks like an executable.
            StringBuilder builder = new StringBuilder(blob.Length / 2);

            for (int i = 0; i + 1 < blob.Length; i += 2)
            {
                char c = (char)(blob[i] | (blob[i + 1] << 8));

                if (c == '\0')
                {
                    builder.Append('|');
                }
                else if (!char.IsControl(c))
                {
                    builder.Append(c);
                }
            }

            foreach (string part in builder.ToString().Split('|'))
            {
                string candidate = part.Trim();

                if (candidate.Length > 4 && candidate.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) > 0
                    && (candidate.IndexOf(":\\", StringComparison.Ordinal) > 0 || candidate.StartsWith(@"\\", StringComparison.Ordinal)))
                {
                    yield return candidate;
                }
            }
        }
    }
}
