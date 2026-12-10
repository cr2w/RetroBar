using GongSolutions.Wpf.DragDrop;
using ManagedShell.AppBar;
using ManagedShell.WindowsTray;
using RetroBar.Extensions;
using RetroBar.Utilities;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using Tray = ManagedShell.WindowsTray;

namespace RetroBar.Controls
{
    /// <summary>
    /// Interaction logic for NotifyIconList.xaml
    /// </summary>
    public partial class NotifyIconList : UserControl
    {
        private bool _isLoaded;
        private ObservableCollection<Tray.NotifyIcon> promotedIcons = new ObservableCollection<Tray.NotifyIcon>();
        private NotifyIconDropHandler dropHandler;
        private static readonly TimeSpan TrayChangeClickGuard = TimeSpan.FromMilliseconds(400);

        private DateTime _lastTrayChange = DateTime.MinValue;
        private ListCollectionView collectionView;
        private ListCollectionView hiddenCollectionView;
        private DispatcherTimer traySyncTimer;

        public static DependencyProperty NotificationAreaProperty = DependencyProperty.Register(nameof(NotificationArea), typeof(NotificationArea), typeof(NotifyIconList), new PropertyMetadata(NotificationAreaChangedCallback));

        public NotificationArea NotificationArea
        {
            get { return (NotificationArea)GetValue(NotificationAreaProperty); }
            set { SetValue(NotificationAreaProperty, value); }
        }

        public NotifyIconList()
        {
            InitializeComponent();
        }

        /// <summary>
        /// True when icons are hidden behind the chevron. In popup mode the tray
        /// stays collapsed while the popup is open (like Windows XP).
        /// </summary>
        private bool IsCollapsed()
        {
            return Settings.Instance.CollapseNotifyIcons
                && (Settings.Instance.CollapsedTrayPopup || NotifyIconToggleButton.IsChecked != true);
        }

        /// <summary>
        /// True when the icon belongs on the visible taskbar (either because the user
        /// pinned it here, or because Windows keeps it on the real taskbar and the
        /// tray is set to mirror Windows).
        /// </summary>
        private bool IsInTray(Tray.NotifyIcon icon)
        {
            if (!IsCollapsed())
            {
                return true;
            }

            if (icon.IsPinned)
            {
                return true;
            }

            return Settings.Instance.SyncTrayWithWindows && WindowsTrayPromotion.IsPromoted(icon);
        }

        private bool IsHiddenByUser(Tray.NotifyIcon notifyIcon)
        {
            return notifyIcon.IsHidden || notifyIcon.GetBehavior() == NotifyIconBehavior.Remove;
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Settings.CollapseNotifyIcons)
                || e.PropertyName == nameof(Settings.CollapsedTrayPopup)
                || e.PropertyName == nameof(Settings.SyncTrayWithWindows))
            {
                if (!Settings.Instance.CollapseNotifyIcons || !Settings.Instance.CollapsedTrayPopup)
                {
                    HiddenIconsPopup.IsOpen = false;
                }

                if (!Settings.Instance.CollapseNotifyIcons)
                {
                    NotifyIconToggleButton.IsChecked = false;
                }

                WindowsTrayPromotion.Invalidate();
                UpdateTraySyncTimer();
                RefreshTray();
                SetToggleVisibility();
            }
            else if (e.PropertyName == nameof(Settings.InvertIconsMode) || e.PropertyName == nameof(Settings.InvertNotifyIcons) || e.PropertyName == nameof(Settings.NotifyIconOrder))
            {
                // Reload icons
                RefreshTray();
            }
        }

        private void RefreshTray()
        {
            _lastTrayChange = DateTime.UtcNow;
            collectionView?.Refresh();
            hiddenCollectionView?.Refresh();
        }

        private void SetNotificationAreaCollections()
        {
            if (!_isLoaded && NotificationArea != null)
            {
                NotificationArea.NotificationBalloonShown += NotificationArea_NotificationBalloonShown;
                NotificationArea.UnpinnedIcons.CollectionChanged += UnpinnedIcons_CollectionChanged;
                NotificationArea.UnpinnedIcons.Filter = UnpinnedNotifyIcons_Filter;
                Settings.Instance.PropertyChanged += Settings_PropertyChanged;

                collectionView = new ListCollectionView(NotificationArea.TrayIcons);
                collectionView.CustomSort = new NotifyIconComparer(this);
                collectionView.Filter = NotifyIcons_Filter;
                var collectionViewShaping = collectionView as ICollectionViewLiveShaping;
                collectionViewShaping.IsLiveFiltering = true;
                collectionViewShaping.LiveFilteringProperties.Add("IsHidden");
                collectionViewShaping.LiveFilteringProperties.Add("IsPinned");
                NotifyIcons.ItemsSource = collectionView;

                hiddenCollectionView = new ListCollectionView(NotificationArea.TrayIcons);
                hiddenCollectionView.CustomSort = new NotifyIconComparer(this);
                hiddenCollectionView.Filter = HiddenNotifyIcons_Filter;
                var hiddenCollectionViewShaping = hiddenCollectionView as ICollectionViewLiveShaping;
                hiddenCollectionViewShaping.IsLiveFiltering = true;
                hiddenCollectionViewShaping.LiveFilteringProperties.Add("IsHidden");
                hiddenCollectionViewShaping.LiveFilteringProperties.Add("IsPinned");
                HiddenNotifyIcons.ItemsSource = hiddenCollectionView;

                // The popup lives outside the taskbar window, so it needs to be told
                // which taskbar the icons belong to.
                HiddenNotifyIcons.Tag = Window.GetWindow(this);

                _isLoaded = true;

                UpdateTraySyncTimer();
                SetToggleVisibility();
            }
        }

        private void UpdateTraySyncTimer()
        {
            bool needed = _isLoaded
                && Settings.Instance.CollapseNotifyIcons
                && Settings.Instance.SyncTrayWithWindows;

            if (needed)
            {
                if (traySyncTimer == null)
                {
                    traySyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    traySyncTimer.Tick += TraySyncTimer_Tick;
                }

                if (!traySyncTimer.IsEnabled)
                {
                    traySyncTimer.Start();
                }
            }
            else if (traySyncTimer != null && traySyncTimer.IsEnabled)
            {
                traySyncTimer.Stop();
            }
        }

        private void TraySyncTimer_Tick(object sender, EventArgs e)
        {
            // Only rebuild the tray when Windows actually promoted or unpromoted an icon.
            if (WindowsTrayPromotion.RefreshAndCheckChanged())
            {
                RefreshTray();
                SetToggleVisibility();
            }
        }

        private static void NotificationAreaChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is NotifyIconList notifyIconList && e.OldValue == null && e.NewValue != null)
            {
                notifyIconList.SetNotificationAreaCollections();
            }
        }

        private bool NotifyIcons_Filter(object icon)
        {
            if (icon is Tray.NotifyIcon notifyIcon)
            {
                return IsInTray(notifyIcon) && !IsHiddenByUser(notifyIcon);
            }
            return false;
        }

        private bool HiddenNotifyIcons_Filter(object icon)
        {
            if (icon is Tray.NotifyIcon notifyIcon)
            {
                return !IsHiddenByUser(notifyIcon) && !IsInTray(notifyIcon);
            }
            return false;
        }

        private bool UnpinnedNotifyIcons_Filter(object obj)
        {
            // This filter is used when we check if the toggle should hide
            if (obj is Tray.NotifyIcon notifyIcon)
            {
                return !notifyIcon.IsPinned && !notifyIcon.IsHidden && notifyIcon.GetBehavior() != NotifyIconBehavior.Remove;
            }

            return true;
        }

        private void NotificationArea_NotificationBalloonShown(object sender, NotificationBalloonEventArgs e)
        {
            // This is used to promote unpinned icons to show when the tray is collapsed.

            if (NotificationArea == null)
            {
                return;
            }

            Tray.NotifyIcon notifyIcon = e.Balloon.NotifyIcon;

            if (NotificationArea.PinnedIcons.Contains(notifyIcon))
            {
                // Do not promote pinned icons (they're already there!)
                return;
            }

            if (notifyIcon.GetBehavior() != NotifyIconBehavior.HideWhenInactive)
            {
                // Do not promote icons that are always hidden
                return;
            }

            if (promotedIcons.Contains(notifyIcon))
            {
                // Do not duplicate promoted icons
                return;
            }

            notifyIcon.IsPinned = true;
            promotedIcons.Add(notifyIcon);

            DispatcherTimer unpromoteTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(e.Balloon.Timeout + 500) // Keep it around for a few ms for the animation to complete
            };
            unpromoteTimer.Tick += (object sender, EventArgs e) =>
            {
                if (promotedIcons.Contains(notifyIcon))
                {
                    if (!(Settings.Instance.NotifyIconBehaviors.Find(setting => setting.Identifier == notifyIcon.Identifier) is NotifyIconBehaviorSetting iconSetting && iconSetting.Behavior == NotifyIconBehavior.AlwaysShow))
                    {
                        // Don't unpin if settings were changed to always show
                        notifyIcon.IsPinned = false;
                    }
                    promotedIcons.Remove(notifyIcon);
                }
                unpromoteTimer.Stop();
            };
            unpromoteTimer.Start();
        }

        private void NotifyIconList_Loaded(object sender, RoutedEventArgs e)
        {
            SetNotificationAreaCollections();

            // The popup lives outside the taskbar window, so it needs to be told
            // which taskbar its icons belong to.
            HiddenNotifyIcons.Tag = Window.GetWindow(this);

            // Set up drag/drop handler
            if (dropHandler == null)
            {
                dropHandler = new NotifyIconDropHandler(this);
                GongSolutions.Wpf.DragDrop.DragDrop.SetDropHandler(NotifyIcons, dropHandler);
            }
        }

        private void NotifyIconList_OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded)
            {
                return;
            }

            if (NotificationArea != null)
            {
                NotificationArea.NotificationBalloonShown -= NotificationArea_NotificationBalloonShown;
                NotificationArea.UnpinnedIcons.CollectionChanged -= UnpinnedIcons_CollectionChanged;
                NotificationArea.UnpinnedIcons.Filter = UnpinnedNotifyIcons_Filter;
                Settings.Instance.PropertyChanged -= Settings_PropertyChanged;
            }

            traySyncTimer?.Stop();
            HiddenIconsPopup.IsOpen = false;

            _isLoaded = false;
        }

        private void UnpinnedIcons_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            _lastTrayChange = DateTime.UtcNow;
            SetToggleVisibility();
        }

        private void NotifyIconToggleButton_OnClick(object sender, RoutedEventArgs e)
        {
            // The chevron sits at the edge of a tray whose icons come and go, so it can slide
            // under the cursor between press and release: such a click was meant for an icon,
            // not for the popup.
            if (DateTime.UtcNow - _lastTrayChange < TrayChangeClickGuard)
            {
                NotifyIconToggleButton.IsChecked = false;
                return;
            }

            if (Settings.Instance.CollapsedTrayPopup)
            {
                if (NotifyIconToggleButton.IsChecked == true)
                {
                    OpenHiddenIconsPopup();
                }
                else
                {
                    HiddenIconsPopup.IsOpen = false;
                }
            }
            else
            {
                RefreshTray();
            }
        }

        private void OpenHiddenIconsPopup()
        {
            hiddenCollectionView?.Refresh();
            UpdatePopupPlacement();

            // Opening the popup from inside the click handler let that same click close it
            // again immediately (the popup takes the mouse as soon as it opens). Open it once
            // the click has been fully processed instead.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (NotifyIconToggleButton.IsChecked == true)
                {
                    HiddenIconsPopup.IsOpen = true;
                }
            }), DispatcherPriority.Input);
        }

        private void HiddenIconsPopup_OnOpened(object sender, EventArgs e)
        {
            if (NotifyIconToggleButton.IsChecked != true)
            {
                NotifyIconToggleButton.IsChecked = true;
            }
        }

        private void UpdatePopupPlacement()
        {
            // The popup opens towards the middle of the screen, regardless of the
            // taskbar edge, and stays next to the chevron.
            switch (Settings.Instance.Edge)
            {
                case AppBarEdge.Top:
                    HiddenIconsPopup.Placement = PlacementMode.Bottom;
                    break;
                case AppBarEdge.Left:
                    HiddenIconsPopup.Placement = PlacementMode.Right;
                    break;
                case AppBarEdge.Right:
                    HiddenIconsPopup.Placement = PlacementMode.Left;
                    break;
                default:
                    HiddenIconsPopup.Placement = PlacementMode.Top;
                    break;
            }
        }

        private void HiddenIconsPopup_OnClosed(object sender, EventArgs e)
        {
            if (NotifyIconToggleButton.IsChecked == true)
            {
                NotifyIconToggleButton.IsChecked = false;
            }
        }

        private void SetToggleVisibility()
        {
            if (!Settings.Instance.CollapseNotifyIcons)
            {
                NotifyIconToggleButton.Visibility = Visibility.Collapsed;

                if (NotifyIconToggleButton.IsChecked == true)
                {
                    NotifyIconToggleButton.IsChecked = false;
                }

                HiddenIconsPopup.IsOpen = false;
                return;
            }

            hiddenCollectionView?.Refresh();

            // Windows XP keeps the chevron on the tray whenever icons can be hidden, even
            // when nothing is hidden right now. Tying it to the hidden icon count made the
            // chevron disappear - and the open popup close itself - whenever that count was
            // momentarily zero, which happens constantly while the tray syncs with Windows.
            NotifyIconToggleButton.Visibility = Visibility.Visible;
        }

        public void UpdateIconOrder(IDropInfo dropInfo)
        {
            if (NotificationArea == null || collectionView == null) return;

            var visibleIcons = collectionView.Cast<Tray.NotifyIcon>().ToList();

            if (IsCollapsed())
            {
                // Do not save temporary promoted icons
                visibleIcons = visibleIcons.Where(i => !promotedIcons.Contains(i)).ToList();
            }

            // Update the dragged icon's position in the list
            if (dropInfo.Data is Tray.NotifyIcon draggedIcon)
            {
                int insertIndex = dropInfo.InsertIndex;
                if (insertIndex > 0 && visibleIcons.IndexOf(draggedIcon) < insertIndex && visibleIcons.Remove(draggedIcon))
                {
                    insertIndex--;
                }
                else
                {
                    visibleIcons.Remove(draggedIcon);
                }
                visibleIcons.Insert(insertIndex, draggedIcon);
            }
            else
            {
                return;
            }
            
            // Never overwrite the list to prevent clearing out settings for non-visible icons
            var oldOrder = Settings.Instance.NotifyIconOrder ?? new List<string>();
            var result = new List<string>();
            int replaceIndex = 0;
            
            foreach (var id in oldOrder)
            {
                if (visibleIcons.Find(i => i.IsEqualByIdentifier(id)) != null)
                {
                    if (replaceIndex < visibleIcons.Count)
                    {
                        result.Add(visibleIcons[replaceIndex++].Identifier);
                    }
                }
                else
                {
                    result.Add(id);
                }
            }

            while (replaceIndex < visibleIcons.Count)
            {
                result.Add(visibleIcons[replaceIndex++].Identifier);
            }

            Settings.Instance.NotifyIconOrder = result;
        }

        public class NotifyIconComparer : System.Collections.IComparer
        {
            private NotifyIconList _host;

            public NotifyIconComparer(NotifyIconList host)
            {
                _host = host;
            }

            public int Compare(object x, object y)
            {
                if (x is not Tray.NotifyIcon xIcon || y is not Tray.NotifyIcon yIcon)
                {
                    return 0;
                }

                if (ReferenceEquals(xIcon, yIcon))
                {
                    return 0;
                }

                if (_host.IsCollapsed())
                {
                    // Icons temporarily promoted by a balloon belong at the leading edge,
                    // like a freshly shown icon on Windows XP.
                    bool xPromoted = _host.promotedIcons.Contains(xIcon);
                    bool yPromoted = _host.promotedIcons.Contains(yIcon);

                    if (xPromoted != yPromoted)
                    {
                        return xPromoted ? -1 : 1;
                    }
                }

                List<string> setting = Settings.Instance.NotifyIconOrder;
                int xIndex = setting == null ? -1 : setting.FindIndex(s => xIcon.IsEqualByIdentifier(s));
                int yIndex = setting == null ? -1 : setting.FindIndex(s => yIcon.IsEqualByIdentifier(s));

                // Icons the user never arranged must go *after* the arranged ones. Keeping
                // them all at index -1 made the comparer inconsistent, and an inconsistent
                // comparer is why the tray reordered itself at random.
                if (xIndex >= 0 && yIndex < 0)
                {
                    return -1;
                }

                if (xIndex < 0 && yIndex >= 0)
                {
                    return 1;
                }

                if (xIndex >= 0 && yIndex >= 0 && xIndex != yIndex)
                {
                    return xIndex.CompareTo(yIndex);
                }

                // Everything else still needs a total order, otherwise the list comes back
                // in whatever order the view happens to enumerate.
                int byTitle = string.Compare(xIcon.Title, yIcon.Title, StringComparison.CurrentCultureIgnoreCase);

                if (byTitle != 0)
                {
                    return byTitle;
                }

                return string.Compare(xIcon.Identifier, yIcon.Identifier, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
