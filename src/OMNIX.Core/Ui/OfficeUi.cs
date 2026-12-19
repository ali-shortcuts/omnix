using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace OMNIX.Core.Ui
{
    // VSTO can enter WPF without a SynchronizationContext or Application.Current.
    // Install a context only while starting the operation; its awaits retain the Office dispatcher.
    internal static class OfficeUi
    {
        public static Task RunAsync(Dispatcher dispatcher, Func<Task> operation)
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
                }).Task.Unwrap();
            }
            catch (InvalidOperationException)
            {
                // Dispatcher shut down between the check and the queue.
                return Task.FromResult(0);
            }
        }
    }
}
