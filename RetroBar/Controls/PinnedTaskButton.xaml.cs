using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ManagedShell.Common.Helpers;
using ManagedShell.Common.Logging;
using RetroBar.Utilities;

namespace RetroBar.Controls
{
    /// <summary>
    /// Taskbar button for a pinned application that is not running.
    /// </summary>
    public partial class PinnedTaskButton : UserControl
    {
        private PinnedTaskbarItem Item => DataContext as PinnedTaskbarItem;

        public PinnedTaskButton()
        {
            InitializeComponent();
        }

        private void AppButton_OnClick(object sender, RoutedEventArgs e)
        {
            Launch();
        }

        private void Launch()
        {
            if (Item == null)
            {
                return;
            }

            try
            {
                ShellHelper.StartProcess(Item.LinkPath);
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"PinnedTaskButton: unable to launch {Item.LinkPath}: {ex.Message}");
            }
        }

        private void OpenMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            Launch();
        }

        private void OpenLocationMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            if (Item == null)
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{Item.LinkPath}\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShellLogger.Error($"PinnedTaskButton: unable to open {Item.LinkPath}: {ex.Message}");
            }
        }
    }
}
