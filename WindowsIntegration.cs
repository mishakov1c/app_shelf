// HKCU logon registration and unified, application-owned sound notifications.
// No administrator rights, external tools, services or scheduled tasks.
using System;
using System.Diagnostics;
using System.Collections.Generic;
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

    // Opaque per-process activation tickets. Windows receives only a random
    // identifier; titles, targets and navigation actions remain in memory.
    // Never infer a request from the last delivered toast or accept stale
    // tickets from a previous process. The callback may arrive on a COM thread.
    internal sealed class NotificationActivationTickets : IDisposable
    {
        internal const int DefaultCapacity = 128;
        internal static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);
        private sealed class Entry
        {
            internal string Token;
            internal NotificationRequest Request;
            internal DateTime ExpiresUtc;
        }

        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly int capacity;
        private readonly TimeSpan lifetime;
        private readonly Func<DateTime> utcNow;
        private bool closed;

        internal NotificationActivationTickets()
            : this(DefaultCapacity, DefaultLifetime, delegate { return DateTime.UtcNow; }) { }

        internal NotificationActivationTickets(int capacity, TimeSpan lifetime, Func<DateTime> utcNow)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException("capacity");
            if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException("lifetime");
            if (utcNow == null) throw new ArgumentNullException("utcNow");
            this.capacity = capacity;
            this.lifetime = lifetime;
            this.utcNow = utcNow;
        }

        private void Purge(DateTime now)
        {
            entries.RemoveAll(delegate(Entry item) { return item.ExpiresUtc <= now; });
        }

        internal string Issue(NotificationRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException("NotificationActivationTickets");
                DateTime now = utcNow();
                Purge(now);
                // Retain the newest bounded set, not an unbounded notification history.
                if (entries.Count >= capacity) entries.RemoveAt(0);
                string token;
                do { token = "as:" + Guid.NewGuid().ToString("N"); }
                while (Find(token) >= 0);
                entries.Add(new Entry { Token = token, Request = request, ExpiresUtc = now.Add(lifetime) });
                return token;
            }
        }

        private int Find(string token)
        {
            return entries.FindIndex(delegate(Entry item) { return String.Equals(item.Token, token, StringComparison.Ordinal); });
        }

        internal bool TryConsume(string token, out NotificationRequest request)
        {
            request = null;
            if (token == null || token.Length != 35 || !token.StartsWith("as:", StringComparison.Ordinal)) return false;
            lock (gate)
            {
                if (closed) return false;
                Purge(utcNow());
                int index = Find(token);
                if (index < 0) return false;
                request = entries[index].Request;
                entries.RemoveAt(index); // atomic one-time consumption
                return true;
            }
        }

        // The transport must discard tickets when a send fails.
        internal void Discard(string token)
        {
            lock (gate)
            {
                int index = Find(token);
                if (index >= 0) entries.RemoveAt(index);
            }
        }

        public void Dispose()
        {
            lock (gate) { closed = true; entries.Clear(); }
        }
    }

    // The sender reports Unavailable only before attempting submission.
    // A blocked Windows notification is handled, never retried via balloons.
    // A thrown submission error is ambiguous and must not produce a second
    // system notification. The caller retains its existing non-toast policy.
    internal enum NativeNotificationDelivery
    {
        Unavailable, Suppressed, Submitted
    }

    internal sealed class NativeNotificationSession : IDisposable
    {
        private readonly NotificationActivationTickets tickets;
        private readonly Func<string, NotificationRequest, NativeNotificationDelivery> send;
        private readonly Action<NotificationRequest> postNavigation;

        internal NativeNotificationSession(NotificationActivationTickets tickets,
            Func<string, NotificationRequest, NativeNotificationDelivery> send,
            Action<NotificationRequest> postNavigation)
        {
            if (tickets == null) throw new ArgumentNullException("tickets");
            if (send == null) throw new ArgumentNullException("send");
            if (postNavigation == null) throw new ArgumentNullException("postNavigation");
            this.tickets = tickets;
            this.send = send;
            this.postNavigation = postNavigation;
        }

        // Returns false only when it is safe for the caller to use the legacy
        // transport. Retain a ticket solely for an accepted native submission.
        internal bool TryDeliver(NotificationRequest request)
        {
            string token = tickets.Issue(request);
            bool retain = false;
            try
            {
                NativeNotificationDelivery result = send(token, request);
                switch (result)
                {
                    case NativeNotificationDelivery.Unavailable: return false;
                    case NativeNotificationDelivery.Suppressed: return true;
                    case NativeNotificationDelivery.Submitted: retain = true; return true;
                    default: throw new InvalidOperationException("Unknown native delivery result.");
                }
            }
            finally
            {
                if (!retain) tickets.Discard(token);
            }
        }

        // Invoke the supplied dispatcher-posting callback, not WPF directly.
        // Production navigation must still check its own shutdown guard.
        internal bool TryActivate(string token)
        {
            NotificationRequest request;
            if (!tickets.TryConsume(token, out request)) return false;
            postNavigation(request);
            return true;
        }

        public void Dispose() { tickets.Dispose(); }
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
        // Original, deterministic PCM cues generated from simple sine waves.
        // No downloaded sound files, dependencies or temporary paths.
        private static readonly object CustomSoundGate = new object();
        private static bool customSoundBusy;
        private static int customSoundGeneration;
        private static int previewGeneration;
        internal static string NormalizeProfile(string profile)
        {
            switch (profile)
            {
                case "none": case "soft": case "melody": case "timer": case "reminder": return profile;
                default: return "system";
            }
        }

        internal static int NormalizeVolume(int? volume)
        {
            return !volume.HasValue || volume.Value < 0 || volume.Value > 100 ? 70 : volume.Value;
        }

        // Mono PCM16 WAV, 22050 Hz. A small attack/release envelope avoids
        // clicks; volume scales samples, never the system mixer.
        internal static byte[] CreateProfileWave(string profile, int volume)
        {
            const int rate = 22050;
            double[] notes;
            int noteMs, gapMs;
            switch (NormalizeProfile(profile))
            {
                case "soft": notes = new[] { 523.25, 659.25 }; noteMs = 240; gapMs = 45; break;
                case "melody": notes = new[] { 440.0, 554.37, 659.25, 880.0 }; noteMs = 240; gapMs = 35; break;
                case "timer": notes = new[] { 659.25, 880.0, 659.25, 880.0 }; noteMs = 190; gapMs = 90; break;
                case "reminder": notes = new[] { 587.33, 783.99, 587.33, 783.99, 587.33 }; noteMs = 250; gapMs = 100; break;
                default: throw new ArgumentException("Not a custom sound profile.", "profile");
            }
            int samples = rate * noteMs / 1000;
            int gap = rate * gapMs / 1000;
            int total = notes.Length * samples + (notes.Length - 1) * gap;
            double amplitude = 12000.0 * NormalizeVolume(volume) / 100.0;
            int attack = rate / 100, release = rate / 20;
            using (MemoryStream output = new MemoryStream(44 + total * 2))
            using (BinaryWriter writer = new BinaryWriter(output))
            {
                writer.Write(new byte[] { 82, 73, 70, 70 }); writer.Write(36 + total * 2);
                writer.Write(new byte[] { 87, 65, 86, 69, 102, 109, 116, 32 });
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
                writer.Write(new byte[] { 100, 97, 116, 97 }); writer.Write(total * 2);
                for (int n = 0; n < notes.Length; n++)
                {
                    for (int i = 0; i < samples; i++)
                    {
                        double envelope = Math.Min(1.0, Math.Min((double)i / attack, (double)(samples - 1 - i) / release));
                        double angle = 2.0 * Math.PI * notes[n] * i / rate;
                        writer.Write((short)(amplitude * envelope * (0.85 * Math.Sin(angle) + 0.15 * Math.Sin(angle * 2))));
                    }
                    if (n < notes.Length - 1)
                        for (int i = 0; i < gap; i++) writer.Write((short)0);
                }
                writer.Flush();
                return output.ToArray();
            }
        }

        internal static void CancelPendingCustomSound()
        {
            lock (CustomSoundGate) { unchecked { customSoundGeneration++; } }
        }

        // Closing settings must cancel only a queued preview, not an
        // unrelated notification that is using the same player.
        internal static void CancelPendingPreview()
        {
            lock (CustomSoundGate) { unchecked { previewGeneration++; } }
        }

        // One short custom cue at a time; no backlog. SoundPlayer.PlaySync
        // runs exclusively on a worker and never blocks the WPF dispatcher.
        // Mute cancels queued work; an already playing cue ends naturally.
        private static void QueueCustomSound(string profile, int? volume, bool preview = false)
        {
            int level = NormalizeVolume(volume);
            if (level == 0) return;
            int generation, previewToken;
            lock (CustomSoundGate)
            {
                if (customSoundBusy) return;
                customSoundBusy = true;
                generation = customSoundGeneration;
                previewToken = previewGeneration;
            }
            try
            {
                if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        using (MemoryStream wave = new MemoryStream(CreateProfileWave(profile, level), false))
                        using (System.Media.SoundPlayer player = new System.Media.SoundPlayer(wave))
                        {
                            lock (CustomSoundGate)
                                if (generation != customSoundGeneration || (preview && previewToken != previewGeneration)) return;
                            player.PlaySync();
                        }
                    }
                    catch (Exception) { } // Audio failure cannot interrupt event processing.
                    finally { lock (CustomSoundGate) { customSoundBusy = false; } }
                }))
                    lock (CustomSoundGate) { customSoundBusy = false; }
            }
            catch (Exception) { lock (CustomSoundGate) { customSoundBusy = false; } }
        }

        private static bool PlayCustomOrSilent(string value, int? volume)
        {
            string profile = NormalizeProfile(value);
            if (profile == "system") return false;
            if (profile != "none") QueueCustomSound(profile, volume);
            return true;
        }

        internal static void PreviewProfile(NotificationKind kind, string profile, int volume)
        {
            // Use the same player and the unsaved selection; never mutate the
            // real configuration or trigger a timer/reminder.
            profile = NormalizeProfile(profile);
            if (kind != NotificationKind.Pomodoro && kind != NotificationKind.Reminder && kind != NotificationKind.Countdown) return;
            if (profile == "none") return;
            if (profile != "system")
            {
                QueueCustomSound(profile, volume, true);
                return;
            }
            AppConfig draft = new AppConfig { SoundsEnabled = true, PomodoroSoundEnabled = true,
                RemindersSoundEnabled = true, CountdownSoundEnabled = true, NotificationSoundVolume = volume,
                PomodoroSoundProfile = profile, ReminderSoundProfile = profile, CountdownSoundProfile = profile };
            switch (kind)
            {
                case NotificationKind.Pomodoro: PlayPomodoro(draft); break;
                case NotificationKind.Reminder: PlayReminder(draft); break;
                case NotificationKind.Countdown: PlayCountdown(draft); break;
            }
        }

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
            if (!ShouldPlayPomodoro(config) || PlayCustomOrSilent(config.PomodoroSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { } // No sound should interrupt a timer.
        }

        public static void PlayReminder(AppConfig config)
        {
            if (!ShouldPlayReminder(config) || PlayCustomOrSilent(config.ReminderSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Exclamation.Play(); }
            catch (Exception) { }
        }

        public static void PlayCountdown(AppConfig config)
        {
            if (!ShouldPlayCountdown(config) || PlayCustomOrSilent(config.CountdownSoundProfile, config.NotificationSoundVolume)) return;
            try { System.Media.SystemSounds.Asterisk.Play(); }
            catch (Exception) { }
        }
    }
}
