using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OMNIX.Core.Ui
{
    // VSTO can enter WPF without a SynchronizationContext or Application.Current.
    // Install a context only while starting the operation; its awaits retain the Office dispatcher.
    internal static class OfficeUi
    {
        public static Task RunAsync(Dispatcher dispatcher, Func<Task> operation)
        {
            return RunAsync(dispatcher, operation,
                DispatcherPriority.Normal);
        }

        /// <summary>Priority-aware post. Send uses Background
        /// (below Input and Render): the click handler returns
        /// immediately and queued clicks/painting run before the
        /// request setup touches COM/disk, so pressing Send can
        /// never look like a hang (Ali 2026-12-31).</summary>
        public static Task RunAsync(Dispatcher dispatcher,
            Func<Task> operation, DispatcherPriority priority)
        {
            if (dispatcher == null) throw new ArgumentNullException("dispatcher");
            if (operation == null) throw new ArgumentNullException("operation");
            // Pane/Office teardown: queueing onto a shutting-down dispatcher
            // would strand the caller's async-void wrapper on a task that
            // may never run. Dropping the operation is the shutdown-correct
            // outcome; the view it would have painted is going away.
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return Task.FromResult(0);
            try
            {
                return dispatcher.InvokeAsync(() =>
                {
                    var previous = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                    try
                    {
                        Task task = operation();
                        return task ?? Task.FromResult(0);
                    }
                    finally { SynchronizationContext.SetSynchronizationContext(previous); }
                }, priority).Task.Unwrap();
            }
            catch (InvalidOperationException)
            {
                // Dispatcher shut down between the check and the queue.
                return Task.FromResult(0);
            }
        }

        // Nested-scroll wheel chaining: an inner scroller at its
        // limit (model list, execution history, confirm details)
        // swallowed the wheel, so the page below was unreachable
        // until the pointer moved off it. Forward the wheel to
        // the parent when the inner scroller cannot move.
        public static void AttachScrollChaining(UIElement element)
        {
            if (element == null) return;
            element.PreviewMouseWheel += (sender, args) =>
            {
                var viewer = FindScrollViewer(element);
                if (viewer == null) return;
                bool atTop = viewer.VerticalOffset <= 0;
                bool atBottom = viewer.VerticalOffset >=
                    viewer.ScrollableHeight;
                if ((args.Delta > 0 && !atTop) ||
                    (args.Delta < 0 && !atBottom))
                    return;
                var parent = VisualTreeHelper.GetParent(element)
                    as UIElement;
                if (parent == null) return;
                args.Handled = true;
                parent.RaiseEvent(new MouseWheelEventArgs(
                    args.MouseDevice, args.Timestamp, args.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = element
                });
            };
        }

        private static ScrollViewer FindScrollViewer(
            DependencyObject root)
        {
            var viewer = root as ScrollViewer;
            if (viewer != null) return viewer;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                viewer = FindScrollViewer(
                    VisualTreeHelper.GetChild(root, i));
                if (viewer != null) return viewer;
            }
            return null;
        }
    }
}
