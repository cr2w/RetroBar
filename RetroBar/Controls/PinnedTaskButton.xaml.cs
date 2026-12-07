using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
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
            Item?.Launch();
        }

        private void OpenMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            Launch();
        }

        private void ContextMenu_OnOpened(object sender, RoutedEventArgs e)
        {
            UnpinMenuItem.Visibility = Settings.Instance.PreservePinnedTaskOrder ? Visibility.Visible : Visibility.Collapsed;

            bool arrangeable = Settings.Instance.PreservePinnedTaskOrder && Settings.Instance.ShowClosedPinnedApps;
            int index = IndexOfThisPin();

            MoveLeftMenuItem.Visibility = arrangeable ? Visibility.Visible : Visibility.Collapsed;
            MoveRightMenuItem.Visibility = arrangeable ? Visibility.Visible : Visibility.Collapsed;
            MoveLeftMenuItem.IsEnabled = index > 0;
            MoveRightMenuItem.IsEnabled = index >= 0 && index < PinnedTaskbarOrder.GetPinnedItems().Count - 1;
        }

        private int IndexOfThisPin()
        {
            PinnedTaskbarItem item = Item;

            if (item == null)
            {
                return -1;
            }

            IReadOnlyList<PinnedTaskbarItem> pins = PinnedTaskbarOrder.GetPinnedItems();

            for (int i = 0; i < pins.Count; i++)
            {
                if (pins[i].Equals(item))
                {
                    return i;
                }
            }

            return -1;
        }

        private void UnpinMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            if (PinnedAppManager.TryUnpin(Item))
            {
                RefreshHost();
            }
        }

        private void MoveLeftMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            Move(-1);
        }

        private void MoveRightMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            Move(1);
        }

        private void Move(int offset)
        {
            if (PinnedAppManager.Move(Item, offset))
            {
                RefreshHost();
            }
        }

        private void RefreshHost()
        {
            (Window.GetWindow(this) as Taskbar)?.RefreshPinnedApps();
        }

        private void OpenLocationMenuItem_OnClick(object sender, RoutedEventArgs e)
        {
            if (Item == null || !Item.HasShortcut)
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
