using GongSolutions.Wpf.DragDrop;
using RetroBar.Controls;

namespace RetroBar.Utilities
{
    public class NotifyIconDropHandler : IDropTarget
    {
        private NotifyIconList _notifyIconList;

        public IDropInfo DropInFlight { get; set; }

        public NotifyIconDropHandler(NotifyIconList notifyIconList)
        {
            _notifyIconList = notifyIconList;
        }

        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (Settings.Instance.LockTaskButtons)
            {
                // The button order is locked: dragging tray icons around is just as easy to
                // do by accident as dragging task buttons.
                dropInfo.Effects = System.Windows.DragDropEffects.None;
                return;
            }

            DragDrop.DefaultDropHandler.DragOver(dropInfo);
        }

#if !NETCOREAPP3_1_OR_GREATER
        public void DragEnter(IDropInfo dropInfo)
        {
            DragDrop.DefaultDropHandler.DragEnter(dropInfo);
        }

        public void DragLeave(IDropInfo dropInfo)
        {
            DragDrop.DefaultDropHandler.DragLeave(dropInfo);
        }
#endif

        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            DropInFlight = dropInfo;
            DragDrop.DefaultDropHandler.Drop(dropInfo);

            // Save post-drop state
            _notifyIconList.UpdateIconOrder(dropInfo);
            DropInFlight = null;
        }
    }
}
