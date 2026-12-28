using System;
using System.Threading;
using System.Windows;

namespace wSpot
{
    public partial class App : Application
    {
        private const string MutexName = @"Local\wSpot_SingleInstance_Mutex_v1";
        private const string ActivateEventName = @"Local\wSpot_Activate_Event_v1";

        private Mutex? _instanceMutex;
        private EventWaitHandle? _activateEvent;
        private RegisteredWaitHandle? _activateWaitRegistration;

        protected override void OnStartup(StartupEventArgs e)
        {
            _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);

            if (!createdNew)
            {
                // Another instance of wSpot is already running — signal it to show the search bar and exit cleanly.
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? existingEvent))
                    {
                        using (existingEvent)
                        {
                            existingEvent.Set();
                        }
                    }
                }
                catch
                {
                    // Non-fatal: simply exit the duplicate instance without fighting over the hotkey.
                }

                _instanceMutex.Dispose();
                _instanceMutex = null;
                Shutdown(0);
                return;
            }

            try
            {
                _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
                _activateWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
                    _activateEvent,
                    (_, _) =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (MainWindow is MainWindow main)
                                main.ShowFromExternalActivation();
                        });
                    },
                    state: null,
                    millisecondsTimeOutInterval: Timeout.Infinite,
                    executeOnlyOnce: false);
            }
            catch
            {
                // If named event setup fails, single-instance mutex still protects against duplicates.
            }

            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _activateWaitRegistration?.Unregister(null);
            _activateEvent?.Dispose();

            if (_instanceMutex is not null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }

            base.OnExit(e);
        }
    }
}
