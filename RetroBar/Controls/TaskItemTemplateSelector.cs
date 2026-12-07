using System.Windows;
using System.Windows.Controls;
using RetroBar.Utilities;

namespace RetroBar.Controls
{
    /// <summary>
    /// Picks the taskbar button template: a normal button for running windows and a
    /// launch button for pinned apps that are not running.
    /// </summary>
    public class TaskItemTemplateSelector : DataTemplateSelector
    {
        public DataTemplate WindowTemplate { get; set; }
        public DataTemplate ShortcutTemplate { get; set; }

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            if (item is PinnedTaskbarItem)
            {
                return ShortcutTemplate;
            }

            return WindowTemplate;
        }
    }
}
