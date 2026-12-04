// HKCU logon registration and unified, application-owned sound notifications.
// No administrator rights, external tools, services or scheduled tasks.
using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace AppShelf
{
    public static class WindowsStartup
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "AppShelf";

        public sealed class State
        {
            public string RawValue;
            public bool Enabled;
            public bool InTray;
            public bool PointsToCurrentExe;
        }

        public static bool IsTrayLaunch()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
                if (String.Equals(args[i], "--tray", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string CurrentExecutable()
        {
            string filename = Process.GetCurrentProcess().MainModule.FileName;
            if (String.IsNullOrWhiteSpace(filename) ||
                filename.IndexOf('"') >= 0 || !Path.IsPathRooted(filename))
                throw new InvalidOperationException(UiLanguage.T("Не удалось определить путь к AppShelf.exe.", "Could not determine the AppShelf.exe path."));
            return Path.GetFullPath(filename);
        }

        private static string Command(bool inTray)
        {
            return "\"" + CurrentExecutable() + "\"" + (inTray ? " --tray" : "");
        }

        public static State Read()
        {
            string value = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                if (key != null) value = key.GetValue(AppValueName) as string;
            bool enabled = !String.IsNullOrWhiteSpace(value);
            return new State
            {
                RawValue = value,
                Enabled = enabled,
                InTray = enabled && value.TrimEnd().EndsWith(" --tray", StringComparison.OrdinalIgnoreCase),
                PointsToCurrentExe = enabled &&
                    (String.Equals(value, Command(false), StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(value, Command(true), StringComparison.OrdinalIgnoreCase))
            };
        }

        public static void Apply(bool enabled, bool inTray)
        {
            WriteRaw(enabled ? Command(inTray) : null);
        }

        // Restore an exact previous Run value if saving AppShelf config fails.
        public static void WriteRaw(string command)
        {
            if (String.IsNullOrWhiteSpace(command))
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    if (key != null) key.DeleteValue(AppValueName, false);
                return;
            }
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (key == null) throw new InvalidOperationException(UiLanguage.T("Нет доступа к автозапуску Windows.", "Windows startup settings are inaccessible."));
                key.SetValue(AppValueName, command, RegistryValueKind.String);
            }
        }
    }

    // Typed delivery boundary. UI routing and suppression will build on this
    // without moving reminder, timer or update state into the transport.
    internal enum NotificationKind
    {
        CoreUpdate, PluginUpdate, MixedUpdates, NewPlugin, Reminder, Countdown, Pomodoro, Plugin
    }

    // Navigation is intentionally separated from notification delivery.
    // Only a transport that identifies the activated request may select a
    // specific destination. An unidentified callback always opens the shell.
    internal enum NotificationDestination
    {
        Main, CoreUpdates, PluginUpdates, UpdateCenter, Catalog, Reminders, Countdown, Pomodoro, Plugin
    }

    internal static class NotificationNavigation
    {
        internal static NotificationDestination Resolve(NotificationRequest identifiedRequest)
        {
            if (identifiedRequest == null) return NotificationDestination.Main;
            switch (identifiedRequest.Kind)
            {
                case NotificationKind.CoreUpdate: return NotificationDestination.CoreUpdates;
                case NotificationKind.PluginUpdate: return NotificationDestination.PluginUpdates;
                case NotificationKind.MixedUpdates: return NotificationDestination.UpdateCenter;
                case NotificationKind.NewPlugin: return NotificationDestination.Catalog;
                case NotificationKind.Reminder: return NotificationDestination.Reminders;
                case NotificationKind.Countdown: return NotificationDestination.Countdown;
                case NotificationKind.Pomodoro: return NotificationDestination.Pomodoro;
                case NotificationKind.Plugin: return NotificationDestination.Plugin;
                default: return NotificationDestination.Main;
            }
        }
    }

    internal sealed class NotificationRequest
    {
        internal NotificationKind Kind { get; private set; }
        internal int TimeoutMilliseconds { get; private set; }
        internal string Title { get; private set; }
        internal string Message { get; private set; }
        internal DateTime CreatedUtc { get; private set; }
        private readonly string[] targets;

        internal NotificationRequest(NotificationKind kind, int timeoutMilliseconds, string title, string message, params string[] targetIds)
        {
            Kind = kind;
            TimeoutMilliseconds = timeoutMilliseconds;
            Title = title;
            Message = message;
            CreatedUtc = DateTime.UtcNow;
            targets = targetIds == null ? new string[0] : (string[])targetIds.Clone();
        }

        internal string[] TargetIds { get { return (string[])targets.Clone(); } }
    }

    internal static class NotificationService
    {
        // True means handed to the transport, not that Windows displayed it.
        // A missing transport is distinct from a delivery exception; existing
        // callers retain their fallback and error-handling policies.
        internal static bool TryDeliver(NotificationRequest request, Func<bool> available, Action<NotificationRequest> deliver)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (available == null) throw new ArgumentNullException("available");
            if (deliver == null) throw new ArgumentNullException("deliver");
            if (!available()) return false;
            deliver(request);
            return true;
        }
    }

    public static class NotificationAudio
    {
        public static bool ShouldPlayPomodoro(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.PomodoroSoundEnabled != false;
        }

        public static bool ShouldPlayReminder(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.RemindersSoundEnabled == true;
        }

        public static bool ShouldPlayCountdown(AppConfig config)
        {
            return config != null && config.SoundsEnabled != false &&
                config.CountdownSoundEnabled != false;
        }

        public static void PlayPomodoro(AppConfig config)
        {
            if (!ShouldPlayPomodoro(config)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { } // No sound should interrupt a timer.
        }

        public static void PlayReminder(AppConfig config)
        {
            if (!ShouldPlayReminder(config)) return;
            try { System.Media.SystemSounds.Exclamation.Play(); }
            catch (Exception) { }
        }

        public static void PlayCountdown(AppConfig config)
        {
            if (!ShouldPlayCountdown(config)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { }
        }
    }
}
