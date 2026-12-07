using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using ManagedShell.Common.Helpers;
using ManagedShell.Common.Logging;

namespace RetroBar.Utilities
{
    /// <summary>
    /// Display name and icon for packaged (Store/UWP/WinUI) apps that are pinned to the
    /// taskbar without a shortcut file. Those pins are only identified by their
    /// AppUserModelID, so the shell has to be asked for the rest.
    /// </summary>
    internal static class ShellAppItem
    {
        private const uint SigdnNormalDisplay = 0x00000000;
        private const int SiigbfBiggerSizeOk = 0x1;
        private const int SiigbfIconOnly = 0x4;

        private static readonly Dictionary<string, string> NameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ImageSource> IconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static string GetDisplayName(string appUserModelId)
        {
            if (string.IsNullOrEmpty(appUserModelId))
            {
                return null;
            }

            lock (NameCache)
            {
                if (NameCache.TryGetValue(appUserModelId, out string cached))
                {
                    return cached;
                }
            }

            string name = null;

            try
            {
                IShellItem item = CreateShellItem(appUserModelId);

                if (item != null && item.GetDisplayName(SigdnNormalDisplay, out IntPtr namePointer) == 0 && namePointer != IntPtr.Zero)
                {
                    name = Marshal.PtrToStringUni(namePointer);
                    Marshal.FreeCoTaskMem(namePointer);
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Debug($"ShellAppItem: unable to get the name of {appUserModelId}: {ex.Message}");
            }

            lock (NameCache)
            {
                NameCache[appUserModelId] = name;
            }

            return name;
        }

        public static ImageSource GetIcon(string appUserModelId)
        {
            if (string.IsNullOrEmpty(appUserModelId))
            {
                return null;
            }

            lock (IconCache)
            {
                if (IconCache.TryGetValue(appUserModelId, out ImageSource cached))
                {
                    return cached;
                }
            }

            ImageSource icon = null;

            try
            {
                IShellItem item = CreateShellItem(appUserModelId);
                IShellItemImageFactory factory = item as IShellItemImageFactory;

                if (factory != null
                    && factory.GetImage(new NativeSize(32, 32), SiigbfIconOnly | SiigbfBiggerSizeOk, out IntPtr bitmap) == 0
                    && bitmap != IntPtr.Zero)
                {
                    icon = IconImageConverter.GetImageFromHBitmap(bitmap);
                    (icon as Freezable)?.Freeze();
                }
            }
            catch (Exception ex)
            {
                ShellLogger.Debug($"ShellAppItem: unable to get the icon of {appUserModelId}: {ex.Message}");
            }

            lock (IconCache)
            {
                IconCache[appUserModelId] = icon;
            }

            return icon;
        }

        /// <summary>A readable name for an AppUserModelID when the shell has nothing better.</summary>
        public static string NameFromAppUserModelId(string appUserModelId)
        {
            if (string.IsNullOrEmpty(appUserModelId))
            {
                return string.Empty;
            }

            string name = appUserModelId;

            int bang = name.IndexOf('!');

            if (bang > 0)
            {
                name = name.Substring(0, bang);
            }

            // Package families look like "Microsoft.WindowsCalculator_8wekyb3d8bbwe".
            int underscore = name.LastIndexOf('_');

            if (underscore > 0)
            {
                name = name.Substring(0, underscore);
            }

            int dot = name.LastIndexOf('.');

            if (dot >= 0 && dot < name.Length - 1)
            {
                name = name.Substring(dot + 1);
            }

            return name;
        }

        private static IShellItem CreateShellItem(string appUserModelId)
        {
            string parsingName = @"shell:AppsFolder\" + appUserModelId;
            Guid interfaceId = typeof(IShellItem).GUID;

            SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref interfaceId, out object item);

            return item as IShellItem;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;

            public NativeSize(int width, int height)
            {
                Width = width;
                Height = height;
            }
        }

        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig]
            int BindToHandler(IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);

            [PreserveSig]
            int GetParent(out IShellItem ppsi);

            [PreserveSig]
            int GetDisplayName(uint sigdnName, out IntPtr ppszName);

            [PreserveSig]
            int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

            [PreserveSig]
            int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage([In] NativeSize size, [In] int flags, out IntPtr phbm);
        }
    }
}
