using ManagedShell.Common.Enums;
using ManagedShell.Common.Helpers;
using ManagedShell.Common.Logging;
using ManagedShell.ShellFolders;
using ManagedShell.ShellFolders.Interfaces;
using ManagedShell.WindowsTasks;
using Microsoft.Win32;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace RetroBar.Utilities
{
    /// <summary>
    /// A single pinned taskbar item: either a pinned shortcut (.lnk) or a packaged app
    /// that only exists as an AppUserModelID.
    /// </summary>
    internal sealed class PinnedTaskbarItem
    {
        private ImageSource _icon;
        private bool _iconLoaded;
        private string _displayName;

        public string LinkPath { get; init; }
        public string TargetPath { get; init; }
        public string AppUserModelId { get; init; }
        public bool IsPackaged { get; init; }

        /// <summary>True when the pin has a shortcut file that can be launched/explored.</summary>
        public bool HasShortcut => !string.IsNullOrEmpty(LinkPath) && File.Exists(LinkPath);

        /// <summary>True when Windows would show this pin (packaged pins have no file).</summary>
        public bool Exists => IsPackaged || HasShortcut;

        /// <summary>Name shown on the taskbar button.</summary>
        public string DisplayName
        {
            get
            {
                if (_displayName != null)
                {
                    return _displayName;
                }

                if (IsPackaged)
                {
                    _displayName = ShellAppItem.GetDisplayName(AppUserModelId);

                    if (string.IsNullOrEmpty(_displayName))
                    {
                        _displayName = ShellAppItem.NameFromAppUserModelId(AppUserModelId);
                    }
                }
                else
                {
                    _displayName = string.IsNullOrEmpty(LinkPath) ? string.Empty : Path.GetFileNameWithoutExtension(LinkPath);
                }

                return _displayName;
            }
        }

        /// <summary>Icon of the pin, loaded on first use.</summary>
        public ImageSource Icon
        {
            get
            {
                if (_iconLoaded)
                {
                    return _icon;
                }

                _iconLoaded = true;

                try
                {
                    if (IsPackaged)
                    {
                        _icon = ShellAppItem.GetIcon(AppUserModelId);
                    }

                    if (_icon == null && HasShortcut)
                    {
                        _icon = IconImageConverter.GetImageFromAssociatedIcon(LinkPath, IconSize.Small);
                    }

                    if (_icon == null && !string.IsNullOrEmpty(TargetPath) && File.Exists(TargetPath)
                        && !string.Equals(Path.GetFileName(TargetPath), "explorer.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // Fall back to the target executable, but not for UWP shortcuts
                        // (those point at explorer.exe and would show Explorer's icon).
                        _icon = IconImageConverter.GetImageFromAssociatedIcon(TargetPath, IconSize.Small);
                    }

                    (_icon as Freezable)?.Freeze();
                }
                catch (Exception)
                {
                    _icon = null;
                }

                return _icon;
            }
        }

        /// <summary>Starts the pinned app, the same way clicking its taskbar button would.</summary>
        public bool Launch()
        {
            try
            {
                if (HasShortcut)
                {
                    return ShellHelper.StartProcess(LinkPath);
                }

                if (!string.IsNullOrEmpty(AppUserModelId) && IsPackaged)
                {
                    return ShellHelper.ActivateApplication(AppUserModelId);
                }

                if (!string.IsNullOrEmpty(TargetPath))
                {
                    return ShellHelper.StartProcess(TargetPath);
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"PinnedTaskbarItem: unable to launch {DisplayName}: {ex.Message}");
            }

            return false;
        }

        public override bool Equals(object obj)
        {
            return obj is PinnedTaskbarItem other
                && string.Equals(Identity, other.Identity, StringComparison.OrdinalIgnoreCase);
        }

        public override int GetHashCode()
        {
            return Identity == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(Identity);
        }

        private string Identity => !string.IsNullOrEmpty(LinkPath) ? LinkPath : AppUserModelId;
    }

    /// <summary>
    /// Reads the user's pinned taskbar items in their real (native) order.
    ///
    /// Windows keeps the pinned shortcuts in
    /// %AppData%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar and the
    /// authoritative order in the binary value "FavoritesResolve" of
    /// HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband. That value is a
    /// run of records (a little-endian u32 size followed by a shell link), one record per
    /// pin, left to right on the taskbar. A classic app's record links to its .lnk (its
    /// ID list ends in the .lnk name); a packaged app's record only carries its
    /// AppUserModelID ("Package_hash!App") and no file at all - which is why reading the
    /// .lnk folder alone misses those pins and shifts everything after them.
    ///
    /// (The undocumented IPinnedList3 COM interface exposes the same list, but its
    /// vtable is not stable across builds - reading it from a third party process risks
    /// crashing Explorer, so we use the registry representation instead.)
    /// </summary>
    internal static class PinnedTaskbarOrder
    {
        private const string TaskbandKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
        private const string FavoritesResolveValue = "FavoritesResolve";
        private const string ImplicitAppShortcutsPath = @"%AppData%\Microsoft\Internet Explorer\Quick Launch\User Pinned\ImplicitAppShortcuts";

        private const int MaxRecordSize = 1024 * 1024;

        private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

        private static readonly Regex PackagedAppIdPattern = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9._\-]*![A-Za-z0-9._\-]+$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex AppUserModelIdPattern = new Regex(
            @"[A-Za-z0-9._\-]+![A-Za-z0-9._\-]+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<string, ResolvedShortcut> ResolvedLinks = new Dictionary<string, ResolvedShortcut>(StringComparer.OrdinalIgnoreCase);

        private static List<PinnedTaskbarItem> _items = new List<PinnedTaskbarItem>();

        private static Dictionary<string, int> _aumidKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, int> _familyKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, int> _pathKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, int> _fileKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, int> _stemKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private static string _signature = string.Empty;
        private static DateTime _lastRefresh = DateTime.MinValue;
        private static FileSystemWatcher _watcher;
        private static DispatcherTimer _timer;
        private static bool _initialized;

        /// <summary>
        /// Raised (on the UI thread) when the pinned items or their order changed.
        /// </summary>
        public static event EventHandler OrderChanged;

        public static string PinnedFolder =>
            Environment.ExpandEnvironmentVariables(@"%AppData%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        /// <summary>All pinned items, in taskbar order (left to right).</summary>
        public static IReadOnlyList<PinnedTaskbarItem> GetPinnedItems()
        {
            Refresh(false);

            lock (SyncRoot)
            {
                return _items.ToList();
            }
        }

        /// <summary>
        /// Starts watching for pin/unpin/reorder events. Called when the feature is enabled.
        /// </summary>
        public static void EnsureWatcher()
        {
            lock (SyncRoot)
            {
                if (_initialized)
                {
                    return;
                }

                _initialized = true;

                try
                {
                    string folder = PinnedFolder;

                    if (Directory.Exists(folder))
                    {
                        _watcher = new FileSystemWatcher(folder, "*.lnk")
                        {
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        };
                        _watcher.Created += OnPinnedFolderChanged;
                        _watcher.Deleted += OnPinnedFolderChanged;
                        _watcher.Changed += OnPinnedFolderChanged;
                        _watcher.Renamed += OnPinnedFolderChanged;
                        _watcher.EnableRaisingEvents = true;
                    }
                }
                catch (Exception)
                {
                    // Watching is an optimization only; polling below still works.
                }

                // Explorer rewrites the Taskband value when pins are reordered, which does
                // not necessarily touch the shortcut files. Poll at a low rate so reordering
                // in Windows is picked up without restarting RetroBar.
                _timer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = RefreshInterval
                };
                _timer.Tick += (sender, args) => Refresh(false);
                _timer.Start();
            }
        }

        private static void OnPinnedFolderChanged(object sender, FileSystemEventArgs e)
        {
            Invalidate();
            Refresh(true);
        }

        /// <summary>
        /// Drops the cached pin data so the next query re-reads the registry.
        /// </summary>
        public static void Invalidate()
        {
            lock (SyncRoot)
            {
                _lastRefresh = DateTime.MinValue;
                ResolvedLinks.Clear();
            }
        }

        /// <summary>
        /// Returns the position of the window's app in the Windows pin order, or
        /// int.MaxValue when the app is not pinned.
        /// </summary>
        public static int GetPinnedOrderIndex(ApplicationWindow window)
        {
            if (window == null)
            {
                return int.MaxValue;
            }

            Refresh(false);

            lock (SyncRoot)
            {
                if (_items.Count == 0)
                {
                    return int.MaxValue;
                }

                string appUserModelId = window.AppUserModelID;

                if (!string.IsNullOrEmpty(appUserModelId))
                {
                    if (_aumidKeys.TryGetValue(appUserModelId, out int aumidIndex))
                    {
                        return aumidIndex;
                    }

                    int bang = appUserModelId.IndexOf('!');

                    if (bang > 0 && _familyKeys.TryGetValue(appUserModelId.Substring(0, bang), out int familyIndex))
                    {
                        return familyIndex;
                    }
                }

                string winFileName = window.WinFileName;

                if (!string.IsNullOrEmpty(winFileName))
                {
                    string fullPath = NormalizePath(winFileName);

                    if (fullPath != null && _pathKeys.TryGetValue(fullPath, out int pathIndex))
                    {
                        return pathIndex;
                    }

                    string fileName = Path.GetFileName(winFileName);

                    if (!string.IsNullOrEmpty(fileName) && _fileKeys.TryGetValue(fileName, out int fileIndex))
                    {
                        return fileIndex;
                    }

                    string stem = Path.GetFileNameWithoutExtension(winFileName);

                    if (!string.IsNullOrEmpty(stem) && _stemKeys.TryGetValue(stem, out int stemIndex))
                    {
                        return stemIndex;
                    }
                }
            }

            return int.MaxValue;
        }

        private static void Refresh(bool force)
        {
            lock (SyncRoot)
            {
                if (!force && _lastRefresh != DateTime.MinValue && DateTime.UtcNow - _lastRefresh < RefreshInterval)
                {
                    return;
                }

                _lastRefresh = DateTime.UtcNow;

                List<PinnedTaskbarItem> items = new List<PinnedTaskbarItem>();

                foreach (PinEntry entry in ReadPinnedEntries())
                {
                    ResolvedShortcut resolved = entry.LinkPath != null ? ResolveShortcut(entry.LinkPath) : new ResolvedShortcut();

                    string appUserModelId = entry.AppUserModelId ?? resolved.AppUserModelId ?? string.Empty;
                    bool isPackaged = appUserModelId.IndexOf('!') > 0;

                    items.Add(new PinnedTaskbarItem
                    {
                        LinkPath = entry.LinkPath,
                        TargetPath = resolved.TargetPath,
                        AppUserModelId = appUserModelId,
                        IsPackaged = isPackaged
                    });
                }

                Dictionary<string, int> aumidKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> familyKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> pathKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> fileKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> stemKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < items.Count; i++)
                {
                    PinnedTaskbarItem item = items[i];

                    if (!string.IsNullOrEmpty(item.AppUserModelId))
                    {
                        aumidKeys.TryAdd(item.AppUserModelId, i);

                        int bang = item.AppUserModelId.IndexOf('!');

                        if (bang > 0)
                        {
                            familyKeys.TryAdd(item.AppUserModelId.Substring(0, bang), i);
                        }
                    }

                    if (string.IsNullOrEmpty(item.TargetPath))
                    {
                        continue;
                    }

                    string targetFileName = Path.GetFileName(item.TargetPath);

                    if (item.IsPackaged && string.Equals(targetFileName, "explorer.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // UWP shortcuts are explorer.exe with a shell:AppsFolder argument;
                        // keying them by explorer.exe would make every Explorer window
                        // look like that pin.
                        continue;
                    }

                    string normalizedPath = NormalizePath(item.TargetPath);

                    if (normalizedPath != null)
                    {
                        pathKeys.TryAdd(normalizedPath, i);
                    }

                    if (!string.IsNullOrEmpty(targetFileName))
                    {
                        fileKeys.TryAdd(targetFileName, i);

                        string targetStem = Path.GetFileNameWithoutExtension(targetFileName);

                        if (!string.IsNullOrEmpty(targetStem))
                        {
                            stemKeys.TryAdd(targetStem, i);
                        }
                    }
                }

                string signature = string.Join("|", items.Select(item => item.LinkPath ?? item.AppUserModelId));

                _items = items;
                _aumidKeys = aumidKeys;
                _familyKeys = familyKeys;
                _pathKeys = pathKeys;
                _fileKeys = fileKeys;
                _stemKeys = stemKeys;

                if (!string.Equals(signature, _signature, StringComparison.OrdinalIgnoreCase))
                {
                    _signature = signature;

                    if (Settings.Instance.DebugLogging)
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            ShellLogger.Debug($"PinnedTaskbarOrder: pin {i}: link='{items[i].LinkPath}' aumid='{items[i].AppUserModelId}' target='{items[i].TargetPath}'");
                        }
                    }

                    RaiseOrderChanged();
                }
            }
        }

        private static void RaiseOrderChanged()
        {
            EventHandler handler = OrderChanged;

            if (handler == null)
            {
                return;
            }

            Dispatcher dispatcher = Application.Current?.Dispatcher;

            if (dispatcher == null)
            {
                return;
            }

            dispatcher.BeginInvoke(new Action(() => handler(null, EventArgs.Empty)), DispatcherPriority.Background);
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                return Path.GetFullPath(expanded).TrimEnd('\\').ToLowerInvariant();
            }
            catch (Exception)
            {
                return path.Trim().Trim('"').ToLowerInvariant();
            }
        }

        #region Reading the pinned list

        private sealed class PinEntry
        {
            public string LinkPath;
            public string AppUserModelId;
        }

        /// <summary>
        /// The pins in taskbar order. Reads the Taskband records first (the only source
        /// that also covers packaged apps); falls back to the shortcut folder.
        /// </summary>
        private static List<PinEntry> ReadPinnedEntries()
        {
            List<PinEntry> entries = null;

            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(TaskbandKeyPath, false);

                if (key?.GetValue(FavoritesResolveValue) is byte[] data && data.Length > 8)
                {
                    entries = ParseRecords(data);

                    if (entries.Count == 0)
                    {
                        // No record could be split out: the value is probably laid out
                        // differently on this build, so scan the raw bytes for .lnk paths.
                        entries = ParseByScanning(data);
                    }
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Debug($"PinnedTaskbarOrder: unable to read the pin list: {ex.Message}");
            }

            entries = CleanUp(entries);

            if (entries.Count == 0)
            {
                entries = ReadPinnedFolder();
            }

            return entries;
        }

        private static List<PinEntry> CleanUp(List<PinEntry> entries)
        {
            List<PinEntry> unique = new List<PinEntry>();

            if (entries == null)
            {
                return unique;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PinEntry entry in entries)
            {
                if (entry == null)
                {
                    continue;
                }

                bool hasFile = !string.IsNullOrEmpty(entry.LinkPath) && File.Exists(entry.LinkPath);
                bool hasIdentity = !string.IsNullOrEmpty(entry.AppUserModelId) && entry.AppUserModelId.IndexOf('!') > 0;

                if (!hasFile && !hasIdentity)
                {
                    // The pin points at a shortcut that no longer exists - Windows would not
                    // show it either, and keeping it would shift every following pin.
                    continue;
                }

                string identity = hasFile ? entry.LinkPath : entry.AppUserModelId;

                if (seen.Add(identity))
                {
                    unique.Add(entry);
                }
            }

            return unique;
        }

        /// <summary>
        /// "FavoritesResolve" is a run of records: a little-endian u32 size followed by
        /// that many bytes of a shell link. Order in the value is order on the taskbar.
        /// </summary>
        private static List<PinEntry> ParseRecords(byte[] data)
        {
            List<PinEntry> entries = new List<PinEntry>();
            int position = 0;

            while (position + 4 <= data.Length)
            {
                uint size = BitConverter.ToUInt32(data, position);

                if (size == 0 || size > MaxRecordSize)
                {
                    break;
                }

                int start = position + 4;

                if ((long)start + size > data.Length)
                {
                    break;
                }

                PinEntry entry = ParseRecord(data, start, (int)size);

                if (entry != null)
                {
                    entries.Add(entry);
                }

                position = start + (int)size;
            }

            return entries;
        }

        private static PinEntry ParseRecord(byte[] data, int offset, int length)
        {
            List<string> strings = ExtractStrings(data, offset, length);

            string linkPath = null;
            string packagedId = null;

            foreach (string value in strings)
            {
                if (packagedId == null && PackagedAppIdPattern.IsMatch(value))
                {
                    packagedId = value;
                }
            }

            // Prefer a shortcut inside the pinned folders, then any .lnk we can resolve.
            foreach (string value in strings.Where(value => value.IndexOf(@"\user pinned\", StringComparison.OrdinalIgnoreCase) >= 0
                                                            || value.IndexOf(@"\implicitappshortcuts\", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                linkPath = ResolveLinkCandidate(value);

                if (linkPath != null)
                {
                    break;
                }
            }

            if (linkPath == null)
            {
                foreach (string value in strings.Where(value => value.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
                {
                    linkPath = ResolveLinkCandidate(value);

                    if (linkPath != null)
                    {
                        break;
                    }
                }
            }

            if (linkPath == null && packagedId == null)
            {
                return null;
            }

            // A record of a classic app may carry an AppUserModelID property too; that one
            // is not the pin's identity (the shortcut is), and using it for matching would
            // let the pin steal windows of an unrelated app.
            return new PinEntry
            {
                LinkPath = linkPath,
                AppUserModelId = linkPath == null ? packagedId : null
            };
        }

        /// <summary>
        /// Fallback for layouts we cannot split into records: scan the raw value for
        /// .lnk paths, in the order they appear in the value.
        /// </summary>
        private static List<PinEntry> ParseByScanning(byte[] data)
        {
            List<PinEntry> entries = new List<PinEntry>();

            foreach (string path in ExtractStrings(data, 0, data.Length).Where(value => value.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
            {
                string resolved = ResolveLinkCandidate(path);

                if (resolved != null)
                {
                    entries.Add(new PinEntry { LinkPath = resolved });
                }
            }

            return entries;
        }

        private static List<PinEntry> ReadPinnedFolder()
        {
            List<string> files = new List<string>();

            try
            {
                if (Directory.Exists(PinnedFolder))
                {
                    files.AddRange(Directory.GetFiles(PinnedFolder, "*.lnk"));
                }

                string implicitRoot = Environment.ExpandEnvironmentVariables(ImplicitAppShortcutsPath);

                if (Directory.Exists(implicitRoot))
                {
                    foreach (string folder in Directory.GetDirectories(implicitRoot))
                    {
                        files.AddRange(Directory.GetFiles(folder, "*.lnk"));
                    }
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Debug($"PinnedTaskbarOrder: unable to list the pinned folder: {ex.Message}");
            }

            // Without the registry order, the shortcut creation time is the closest thing
            // to the order in which the pins were added.
            return files
                .OrderBy(GetCreationTime)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => new PinEntry { LinkPath = path })
                .ToList();
        }

        private static DateTime GetCreationTime(string path)
        {
            try
            {
                return File.GetCreationTimeUtc(path);
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        /// <summary>
        /// Turns a string from a pin record into an existing shortcut path. Records may
        /// carry the full path or only the .lnk file name (the ID list ends with it).
        /// </summary>
        private static string ResolveLinkCandidate(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string candidate = value.Trim();

            try
            {
                if (Path.IsPathRooted(candidate))
                {
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch (Exception)
            {
                // Not a valid path; try it as a file name below.
            }

            string fileName;

            try
            {
                fileName = Path.GetFileName(candidate);
            }
            catch (Exception)
            {
                return null;
            }

            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                string direct = Path.Combine(PinnedFolder, fileName);

                if (File.Exists(direct))
                {
                    return direct;
                }

                string implicitRoot = Environment.ExpandEnvironmentVariables(ImplicitAppShortcutsPath);

                if (Directory.Exists(implicitRoot))
                {
                    foreach (string folder in Directory.GetDirectories(implicitRoot))
                    {
                        string nested = Path.Combine(folder, fileName);

                        if (File.Exists(nested))
                        {
                            return nested;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            return null;
        }

        /// <summary>
        /// Pulls the readable strings out of a record, in the order they appear. The
        /// shell writes paths as UTF-16, but some builds keep plain ASCII runs, so both
        /// are collected.
        /// </summary>
        private static List<string> ExtractStrings(byte[] data, int offset, int length)
        {
            List<string> results = new List<string>();
            int end = offset + length;

            if (end > data.Length)
            {
                end = data.Length;
            }

            // UTF-16LE
            StringBuilder builder = new StringBuilder(128);

            for (int i = offset; i + 1 < end; i += 2)
            {
                char value = (char)(data[i] | (data[i + 1] << 8));

                if (IsStringCharacter(value))
                {
                    if (builder.Length < 1024)
                    {
                        builder.Append(value);
                    }
                }
                else
                {
                    FlushString(results, builder);
                }
            }

            FlushString(results, builder);

            // ASCII
            builder = new StringBuilder(128);

            for (int i = offset; i < end; i++)
            {
                char value = (char)data[i];

                if (value >= 32 && value < 127)
                {
                    if (builder.Length < 1024)
                    {
                        builder.Append(value);
                    }
                }
                else
                {
                    FlushString(results, builder);
                }
            }

            FlushString(results, builder);

            return results;
        }

        private static void FlushString(List<string> results, StringBuilder builder)
        {
            if (builder.Length >= 4 && results.Count < 4096)
            {
                results.Add(builder.ToString());
            }

            builder.Clear();
        }

        private static bool IsStringCharacter(char value)
        {
            if (value < 32 || value == '\uFFFF' || value == '\uFFFE')
            {
                return false;
            }

            return !char.IsControl(value);
        }

        #endregion

        #region Shortcut resolution

        private static ResolvedShortcut ResolveShortcut(string linkPath)
        {
            if (ResolvedLinks.TryGetValue(linkPath, out ResolvedShortcut cached))
            {
                return cached;
            }

            ResolvedShortcut resolved = new ResolvedShortcut();

            try
            {
                resolved.TargetPath = ShellLinkHelper.GetLinkTarget(IntPtr.Zero, linkPath) ?? string.Empty;
            }
            catch (Exception)
            {
                resolved.TargetPath = string.Empty;
            }

            try
            {
                IShellLink link = ShellLinkHelper.Load(IntPtr.Zero, linkPath);

                if (link != null)
                {
                    StringBuilder arguments = new StringBuilder(1024);
                    link.GetArguments(arguments, arguments.Capacity);

                    resolved.AppUserModelId = ExtractAppUserModelId(arguments.ToString());

                    Marshal.FinalReleaseComObject(link);
                }
            }
            catch (Exception)
            {
                resolved.AppUserModelId = string.Empty;
            }

            ResolvedLinks[linkPath] = resolved;

            return resolved;
        }

        private static string ExtractAppUserModelId(string arguments)
        {
            if (string.IsNullOrEmpty(arguments))
            {
                return string.Empty;
            }

            Match match = AppUserModelIdPattern.Match(arguments);

            return match.Success ? match.Value : string.Empty;
        }

        private sealed class ResolvedShortcut
        {
            public string TargetPath = string.Empty;
            public string AppUserModelId = string.Empty;
        }

        #endregion
    }

    /// <summary>
    /// Orders taskbar buttons so pinned apps come first, in the same order as the
    /// Windows taskbar, followed by everything else in its normal order.
    /// </summary>
    internal sealed class TaskOrderComparer : IComparer
    {
        private readonly Tasks _tasks;
        private Dictionary<IntPtr, int> _sourceIndexes = new Dictionary<IntPtr, int>();

        public TaskOrderComparer(Tasks tasks)
        {
            _tasks = tasks;
        }

        /// <summary>
        /// Snapshots the task collection order so windows that are not pinned keep a
        /// stable position among themselves (ListCollectionView sorting is not stable).
        /// </summary>
        public void RebuildSourceIndexes()
        {
            Dictionary<IntPtr, int> indexes = new Dictionary<IntPtr, int>();

            if (_tasks?.GroupedWindows?.SourceCollection is IEnumerable source)
            {
                int index = 0;

                foreach (object item in source)
                {
                    if (item is ApplicationWindow window)
                    {
                        indexes[window.Handle] = index;
                    }

                    index++;
                }
            }

            _sourceIndexes = indexes;
        }

        public int Compare(object x, object y)
        {
            if (x is not ApplicationWindow first || y is not ApplicationWindow second)
            {
                return 0;
            }

            int firstPinned = PinnedTaskbarOrder.GetPinnedOrderIndex(first);
            int secondPinned = PinnedTaskbarOrder.GetPinnedOrderIndex(second);

            if (firstPinned != secondPinned)
            {
                return firstPinned.CompareTo(secondPinned);
            }

            // Same app (or both unpinned): keep the order Windows reports.
            int firstIndex = _sourceIndexes.TryGetValue(first.Handle, out int firstSource) ? firstSource : 0;
            int secondIndex = _sourceIndexes.TryGetValue(second.Handle, out int secondSource) ? secondSource : 0;
            int sourceComparison = firstIndex.CompareTo(secondIndex);

            if (sourceComparison != 0)
            {
                return sourceComparison;
            }

            return string.Compare(first.Title, second.Title, StringComparison.OrdinalIgnoreCase);
        }
    }
}
