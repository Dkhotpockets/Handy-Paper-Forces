using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using HandyPaperForces.Data;

namespace HandyPaperForces.Services;

/// <summary>
/// Locks the app after a period of no mouse/keyboard activity (Settings > General > Auto-lock,
/// stored per computer). Locking hides the main window and asks for a sign-in again.
/// </summary>
public static class AutoLockService
{
    private static DateTime _lastActivity = DateTime.Now;
    private static DispatcherTimer? _timer;
    private static bool _locked;

    public static void Start()
    {
        if (_timer != null) return;
        InputManager.Current.PreProcessInput += (_, e) =>
        {
            if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs or TouchEventArgs)
                _lastActivity = DateTime.Now;
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    private static void Check()
    {
        var minutes = AppConfig.GetAutoLockMinutes();
        if (minutes <= 0 || _locked) return;
        if ((DateTime.Now - _lastActivity).TotalMinutes < minutes) return;
        Lock();
    }

    public static void Lock()
    {
        var main = Application.Current.MainWindow;
        if (main == null || _locked) return;
        _locked = true;
        // Revoke any remembered session token so restarting the app cannot bypass the lock screen.
        ViewModels.LoginViewModel.RevokeCurrentRememberedSession();

        // Hide entire windows (not just their Content) so taskbar previews and window titles don't leak sensitive names.
        var hidden = new System.Collections.Generic.List<Window>();
        bool shuttingDown = false;
        try
        {
            foreach (Window w in Application.Current.Windows)
                if (w.IsVisible)
                {
                    hidden.Add(w);
                    w.Hide();
                }

            var previousUserId = CurrentSession.CurrentUser?.Id;

            var login = new Views.LoginWindow { Title = "Mettle Shop Manager - Locked", Topmost = true };
            if (login.ShowDialog() != true || login.LoggedInUser == null)
            {
                shuttingDown = true;
                foreach (var w in hidden) UnsavedChangesGuard.ForceBypass(w);
                Application.Current.Shutdown();
                return;
            }

            CurrentSession.CurrentUser = login.LoggedInUser;
            AppDbContext.CurrentUserName = login.LoggedInUser.Username;

            if (login.LoggedInUser.Id != previousUserId)
            {
                // Different person signed in: force-close all previous user's windows (including dirty ones)
                // so no sensitive Admin editor can remain open under a lower-privileged session.
                foreach (var w in hidden) UnsavedChangesGuard.ForceBypass(w);
                SessionPresence.Stop();
                SessionPresence.Start(AppDbContext.CurrentUserName);
                foreach (var w in hidden)
                    if (w != main) { try { w.Close(); } catch { } }
                var next = new MainWindow();
                Application.Current.MainWindow = next;
                next.Show();
                try { main.Close(); } catch { }
                hidden.Clear();
            }
        }
        finally
        {
            if (!shuttingDown)
            {
                foreach (var w in hidden)
                    try { w.Show(); } catch { }
            }
            _locked = false;
            _lastActivity = DateTime.Now;
        }
    }
}
