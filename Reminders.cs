// Local reminders for AppShelf. Uses the Windows local clock and does not require cloud services.
// Compatible with the .NET Framework C# compiler shipped with Windows.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AppShelf
{
    // Dispatcher-owned policy. Use elapsed time, including when the wall clock is changed.
    internal sealed class ReminderExchangeSchedule
    {
        private readonly Func<long> now;
        private long notBefore, suppressUntil;
        private int failures;
        internal ReminderExchangeSchedule() : this(System.Diagnostics.Stopwatch.StartNew()) { }
        private ReminderExchangeSchedule(System.Diagnostics.Stopwatch clock) : this(delegate { return clock.ElapsedMilliseconds; }) { }
        internal ReminderExchangeSchedule(Func<long> elapsed) { now = elapsed; }

        internal void ResetFailure() { failures = 0; notBefore = 0; }
        internal long Remaining() { return Math.Max(0L, notBefore - now()); }
        internal void Failed()
        {
            failures = Math.Min(failures + 1, 5);
            notBefore = now() + Math.Min(300000, 30000 << (failures - 1));
            suppressUntil = 0;
        }
        internal void Completed(bool complete)
        {
            ResetFailure();
            suppressUntil = complete ? now() + 15000 : 0;
        }
        internal bool Suppress(ReminderSyncTrigger reason)
        {
            if (reason == ReminderSyncTrigger.Manual || reason == ReminderSyncTrigger.Network ||
                reason == ReminderSyncTrigger.Enable) return false;
            if (Remaining() > 0) return true;
            return reason != ReminderSyncTrigger.Local && reason != ReminderSyncTrigger.Continue &&
                now() < suppressUntil;
        }
    }

    internal enum ReminderSyncTrigger { Manual, Periodic, Startup, Activate, Local, Network, Resume, Retry, Continue, First, Resolve, Enable }
    internal enum ReminderSyncPhase { Connect, Read, Merge, Queue, Upload, Verify }
    internal enum ReminderSyncOutcome { Running, Complete, Partial, Pending, Conflict, Failed, Interrupted }

    // Only fixed vocabularies and numbers are exported. A trace belongs to the synchronous
    // worker, not the window. Neither the cloud space nor object identifiers enter it.
    [DataContract]
    internal sealed class ReminderExchange
    {
        [DataMember] internal Guid Id = Guid.NewGuid();
        [DataMember] internal ReminderSyncTrigger Reason;
        [DataMember] internal long Started = DateTime.UtcNow.Ticks;
        [DataMember] internal long Ended;
        [DataMember] internal long Duration;
        [DataMember] internal ReminderSyncPhase Phase;
        [DataMember] internal ReminderSyncOutcome Outcome;
        [DataMember] internal int Found, Downloaded, Cached, Applied, Uploaded, Conflicts, Requests, Skipped;
        [DataMember] internal int Pending = -1;
        [DataMember] internal int Http;
        [DataMember] internal bool Timeout, InvalidData, NetworkError;
        [DataMember(EmitDefaultValue=false)] internal bool HistoryIncomplete;
        private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        internal void Count(string key, int n)
        {
            switch (key)
            {
                case "requests": Requests += n; break;
                case "found": Found += n; break;
                case "cached": Cached += n; break;
                case "downloaded": Downloaded += n; break;
                case "applied": Applied += n; break;
                case "uploaded": Uploaded += n; break;
                case "conflicts": Conflicts += n; break;
                case "read": Phase = ReminderSyncPhase.Read; break;
                case "merge": Phase = ReminderSyncPhase.Merge; break;
                case "queue": Phase = ReminderSyncPhase.Queue; break;
                case "upload": Phase = ReminderSyncPhase.Upload; break;
                case "verify": Phase = ReminderSyncPhase.Verify; break;
            }
        }

        internal void Finish(ReminderSyncPassResult pass, Exception error)
        {
            Duration = clock.ElapsedMilliseconds;
            if (error != null)
            {
                Outcome = ReminderSyncOutcome.Failed;
                var message = MainWindow.SafeReminderSyncError(error);
                Timeout = message == UiLanguage.T("Превышено время ожидания", "Request timed out");
                InvalidData = error is InvalidDataException;
                HistoryIncomplete = ReminderCloudHistoryException.Is(error);
                NetworkError = !HistoryIncomplete && (error is IOException || error is System.Net.WebException);
                var match = System.Text.RegularExpressions.Regex.Match(message, @"HTTP (\d{3})");
                if (match.Success) Http = Int32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return;
            }
            if (pass == null) { Outcome = ReminderSyncOutcome.Partial; return; }
            Applied = pass.Applied;
            Uploaded = pass.Uploaded;
            Skipped = pass.SkippedOccurrences;
            Pending = pass.PendingCount;
            Conflicts = pass.ConflictCount;
            Outcome = Conflicts > 0 ? ReminderSyncOutcome.Conflict :
                Skipped != 0 ? ReminderSyncOutcome.Partial :
                pass.MorePending || Pending > 0 ? ReminderSyncOutcome.Pending : ReminderSyncOutcome.Complete;
        }

        internal string Failure()
        {
            if (HistoryIncomplete) return UiLanguage.T("Неполные данные облака", "Incomplete cloud data") +
                " (" + ReminderCloudHistoryException.Code + ")";
            if (Timeout) return UiLanguage.T("Превышено время ожидания", "Request timed out");
            if (Http > 0) return "HTTP " + Http;
            if (InvalidData) return UiLanguage.T("Ошибка проверки данных", "Validation failed");
            if (NetworkError) return UiLanguage.T("Ошибка ввода-вывода", "I/O failure");
            return UiLanguage.T("Ошибка обмена", "Exchange failed");
        }

        internal string SourceLabel()
        {
            switch (Reason)
            {
                case ReminderSyncTrigger.Manual: return UiLanguage.T("Вручную", "Manual");
                case ReminderSyncTrigger.Startup: return UiLanguage.T("Запуск", "Startup");
                case ReminderSyncTrigger.Activate: return UiLanguage.T("Окно открыто", "Activated");
                case ReminderSyncTrigger.Local: return UiLanguage.T("Изменение на ПК", "Local change");
                case ReminderSyncTrigger.Network: return UiLanguage.T("Сеть восстановлена", "Network restored");
                case ReminderSyncTrigger.Resume: return UiLanguage.T("Выход из сна", "Resume");
                case ReminderSyncTrigger.Retry: return UiLanguage.T("Повтор", "Retry");
                case ReminderSyncTrigger.Continue: return UiLanguage.T("Следующая партия", "Next batch");
                case ReminderSyncTrigger.First: return UiLanguage.T("Первый обмен", "Initial exchange");
                case ReminderSyncTrigger.Resolve: return UiLanguage.T("Решение конфликта", "Conflict resolution");
                case ReminderSyncTrigger.Enable: return UiLanguage.T("Включение", "Enabled");
                default: return UiLanguage.T("Автосинхронизация", "Automatic sync");
            }
        }

        internal string PhaseLabel()
        {
            switch (Phase)
            {
                case ReminderSyncPhase.Read: return UiLanguage.T("Чтение облака", "Reading cloud");
                case ReminderSyncPhase.Merge: return UiLanguage.T("Применение", "Applying");
                case ReminderSyncPhase.Queue: return UiLanguage.T("Очередь", "Queue");
                case ReminderSyncPhase.Upload: return UiLanguage.T("Отправка", "Uploading");
                case ReminderSyncPhase.Verify: return UiLanguage.T("Проверка записи", "Verifying upload");
                default: return UiLanguage.T("Подключение", "Connection");
            }
        }

        internal string CurrentSummary(int livePending)
        {
            return Outcome == ReminderSyncOutcome.Complete && livePending > 0 ?
                UiLanguage.T("Ожидается отправка изменений", "Changes awaiting upload") : Summary();
        }

        internal string Summary()
        {
            switch (Outcome)
            {
                case ReminderSyncOutcome.Running: return UiLanguage.T("Выполняется обмен…", "Synchronizing…");
                case ReminderSyncOutcome.Failed: return UiLanguage.T("Синхронизация не выполнена", "Sync failed");
                case ReminderSyncOutcome.Conflict: return UiLanguage.T("Обнаружены конфликты", "Conflicts detected");
                case ReminderSyncOutcome.Pending: return UiLanguage.T("Ожидается отправка изменений", "Changes awaiting upload");
                case ReminderSyncOutcome.Partial: return UiLanguage.T("Обмен завершён частично", "Partial exchange");
                case ReminderSyncOutcome.Complete: return UiLanguage.T("Обмен с облаком завершён", "Cloud exchange complete");
                default: return UiLanguage.T("Обмен прерван", "Exchange interrupted");
            }
        }

        internal string ReportLine()
        {
            string failure = HistoryIncomplete ? ReminderCloudHistoryException.Code :
                Timeout ? "timeout" : Http > 0 ? "HTTP-" + Http :
                InvalidData ? "invalid-data" : NetworkError ? "io" : "other";
            return String.Format(CultureInfo.InvariantCulture,
                "{0:u} id={1:N} source={2} ms={3} stage={4} result={5} found={6} downloaded={7} cached={8} applied={9} uploaded={10} pending={11} conflicts={12} requests={13} skipped={14}{15}",
                ReminderSyncHealth.Date(Started), Id, Reason, Duration, Phase, Outcome, Found, Downloaded,
                Cached, Applied, Uploaded, Pending < 0 ? "?" : Pending.ToString(), Conflicts, Requests, Skipped,
                (Outcome == ReminderSyncOutcome.Failed ? " error=" + failure : "") +
                (Ended == 0 ? "" : " ended=" + ReminderSyncHealth.Date(Ended).ToString("u", CultureInfo.InvariantCulture)));
        }
    }

    // Per-profile operational status. Never serialize a URL, exception, credential or reminder.
    [DataContract]
    internal sealed class ReminderSyncHealth
    {
        private static readonly object Gate = new object();
        private static long nextWriteDiagnostic;
        [DataMember] internal bool Paused;
        [DataMember] internal long LastSuccessUtc;
        [DataMember] internal string[] Errors;
        [DataMember] internal bool LastFailed;
        [DataMember] internal bool Incomplete;

        private static string StatePath { get { return Path.Combine(ConfigStore.DirectoryPath, "reminders-sync-status.json"); } }

        internal static ReminderSyncHealth Read()
        {
            lock (Gate)
            {
                if (!File.Exists(StatePath)) return new ReminderSyncHealth();
                try
                {
                    if (new FileInfo(StatePath).Length > 65536) throw new InvalidDataException();
                    using (var stream = File.OpenRead(StatePath))
                    {
                        var state = (ReminderSyncHealth)new DataContractJsonSerializer(typeof(ReminderSyncHealth)).ReadObject(stream);
                        if (state == null || state.LastSuccessUtc < 0 || state.LastSuccessUtc > DateTime.MaxValue.Ticks ||
                            (state.Errors != null && state.Errors.Length > 5)) throw new InvalidDataException();
                        return state;
                    }
                }
                catch (Exception) { return new ReminderSyncHealth { Paused = true }; }
            }
        }

        private static void Update(Action<ReminderSyncHealth> change, Action<string> progress = null)
        {
            lock (Gate)
            {
                var state = Read();
                change(state);
                if (progress != null) progress("prepare-directory");
                Directory.CreateDirectory(ConfigStore.DirectoryPath);
                string temp = StatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    if (progress != null) progress("open-temp");
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        if (progress != null) progress("write-temp");
                        new DataContractJsonSerializer(typeof(ReminderSyncHealth)).WriteObject(stream, state);
                        if (progress != null) progress("flush-temp");
                        stream.Flush(true);
                    }
                    if (progress != null) progress("publish-status");
                    if (File.Exists(StatePath)) File.Replace(temp, StatePath, null);
                    else File.Move(temp, StatePath);
                    if (progress != null) progress("cleanup-temp");
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        internal static void ResetConnection()
        {
            lock(Gate) { File.Delete(StatePath); }
        }

        internal static void Pause(bool pause) { Update(delegate(ReminderSyncHealth state) { state.Paused = pause; }); }

        [DataMember] internal long LastAttemptUtc;
        [DataMember] internal bool LastCloudPartial;
        [DataMember] internal long LastCloudUtc;
        [DataMember] internal long LastErrorUtc;
        [DataMember] internal string LastError;
        [DataMember] internal ReminderExchange[] Operations;
        [ThreadStatic] private static ReminderExchange current;
        private static volatile ReminderExchange live;

        internal static DateTime Date(long ticks)
        {
            return new DateTime(ticks > 0 && ticks <= DateTime.MaxValue.Ticks ? ticks : 0, DateTimeKind.Utc);
        }

        internal static string Time(long ticks)
        {
            return Date(ticks).Ticks == 0 ? UiLanguage.T("ещё не было", "not yet") :
                Date(ticks).ToLocalTime().ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture);
        }

        internal static bool IsRunning(Guid id)
        {
            var item = live;
            return item != null && item.Id == id;
        }

        internal string Report()
        {
            var result = new StringBuilder("AppShelf · UTC · ? = unknown\n");
            var running = live;
            if (running != null) result.AppendLine(running.ReportLine());
            if (Operations != null) foreach (var item in Operations)
                if (item != null && (running == null || item.Id != running.Id))
                    result.AppendLine(item.Outcome == ReminderSyncOutcome.Running ?
                        item.ReportLine().Replace("result=Running", "result=Interrupted") : item.ReportLine());
            return result.ToString();
        }

        internal void SaveReport(string file)
        {
            File.WriteAllText(file, Report(), new UTF8Encoding(true));
        }

        private void Add(ReminderExchange item)
        {
            var list = new List<ReminderExchange> { item };
            if (Operations != null) foreach (var old in Operations)
            {
                if (list.Count == 20) break;
                if (old == null || old.Id == item.Id) continue;
                if (old.Outcome == ReminderSyncOutcome.Running) old.Outcome = ReminderSyncOutcome.Interrupted;
                list.Add(old);
            }
            Operations = list.ToArray();
        }

        internal static void Begin(ReminderSyncTrigger reason)
        {
            var item = new ReminderExchange { Reason = reason };
            current = item;
            live = item;
            ReminderTransferMetrics.Report = item.Count;
            try
            {
                Update(delegate(ReminderSyncHealth state) {
                    state.Add(item);
                });
            }
            catch (Exception failure) { LogWriteFailure("start", failure); }
        }

        // End only after all network calls and the final receipt. A failure to save
        // diagnostic data must not cause a second write to the cloud.
        internal static void Record(ReminderSyncPassResult pass, Exception error)
        {
            var item = current ?? new ReminderExchange { Reason = ReminderSyncTrigger.Manual };
            bool tracked = current != null;
            current = null;
            if (tracked) ReminderTransferMetrics.Report = null;
            string stage = "prepare-status";
            try
            {
                item.Finish(pass, error);
                if (error != null && tracked)
                {
                    try { item.Pending = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore s) { return s.PendingChangeCount(); }); }
                    catch (Exception) { /* Unknown if the profile is unavailable. */ }
                }
                Update(delegate(ReminderSyncHealth state)
                {
                    long now = DateTime.UtcNow.Ticks;
                    item.Ended = now;
                    state.Add(item);
                    state.LastAttemptUtc = now;
                    state.LastFailed = error != null;
                    if (error == null)
                    {
                        state.Incomplete = item.Outcome != ReminderSyncOutcome.Complete;
                        if (pass != null) { state.LastCloudUtc = now; state.LastCloudPartial = state.Incomplete; }
                        if (!state.Incomplete) state.LastSuccessUtc = now;
                        return;
                    }
                    state.LastErrorUtc = now;
                    state.LastError = MainWindow.SafeReminderSyncError(error);
                    var errors = new List<string>(state.Errors ?? new string[0]);
                    errors.Insert(0, Time(now) + " · " + state.LastError);
                    if (errors.Count > 5) errors.RemoveRange(5, errors.Count - 5);
                    state.Errors = errors.ToArray();
                }, value => stage = value);
            }
            catch (Exception failure) { LogWriteFailure(stage, failure); }
            finally { if (tracked) live = null; }
        }

        private static void LogWriteFailure(string stage, Exception error)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            lock (Gate)
            {
                if (now < nextWriteDiagnostic) return;
                nextWriteDiagnostic = now + 300 * System.Diagnostics.Stopwatch.Frequency;
            }
            string category = error is UnauthorizedAccessException || error is System.Security.SecurityException ? "access-denied" :
                error is IOException ? "io" : error is SerializationException ? "serialization" : "other";
            ConfigStore.Log(new IOException("Could not save local sync status. Stage=" + stage + "; category=" + category + "."));
        }
    }

    [DataContract]
    public sealed class ReminderItem
    {
        [DataMember(Name = "id")]
        public string Id;

        [DataMember(Name = "title")]
        public string Title;

        // Local wall clock date and time, e.g. 2026-11-12T19:00:00.
        [DataMember(Name = "dueLocal")]
        public string DueLocal;

        // Missing kind is the exact legacy scheduled representation. Inbox
        // has no due date and no local delivery flag.
        [DataMember(Name = "kind", EmitDefaultValue = false)]
        public string Kind;

        [DataMember(Name = "inboxRank", EmitDefaultValue = false)]
        public string InboxRank;

        [DataMember(Name = "scheduleEpoch", EmitDefaultValue = false)]
        public string ScheduleEpoch;

        // once, hourly, daily, weekly, monthly, yearly, weekdays, weekends, custom_weekdays
        [DataMember(Name = "repeat")]
        public string Repeat = "once";

        [DataMember(Name = "active")]
        public bool Active = true;

        // User intent is distinct from the scheduler's effective Active flag.
        // Nullable preserves legacy rows without inventing their intent.
        [DataMember(Name = "explicitlyActive", EmitDefaultValue = false)]
        public bool? ExplicitlyActive;

        [DataMember(Name = "favorite", EmitDefaultValue = false)]
        public bool Favorite;

        [DataMember(Name = "onceDeliveryConsumed", EmitDefaultValue = false)]
        public bool? OnceDeliveryConsumed;

        // Stable lower bound for the common recurrence. DueLocal remains the
        // local delivery cursor; legacy profiles start at their next known slot.
        [DataMember(Name = "syncAnchorLocal", EmitDefaultValue = false)]
        public string SyncAnchorLocal;

        // Calendar anchors survive clamping to a short month. Absent on legacy records.
        [DataMember(Name = "repeatDay", EmitDefaultValue = false)]
        public int? RepeatDay;

        [DataMember(Name = "repeatMonth", EmitDefaultValue = false)]
        public int? RepeatMonth;

        // Bit 0 = Monday, ... bit 6 = Sunday. Only for custom_weekdays.
        // Optional to preserve compatibility with existing reminders.json.
        [DataMember(Name = "repeatWeekdays", EmitDefaultValue = false)]
        public int? RepeatWeekdays;

        // Interval for hourly repeats, from 1 to 24 hours; absent in older records.
        [DataMember(Name = "repeatHours", EmitDefaultValue = false)]
        public int? RepeatHours;

        // Optional quiet hours for hourly recurrences, measured in local clock hours.
        // They are omitted from legacy reminders.json data.
        [DataMember(Name = "quietHoursEnabled", EmitDefaultValue = false)]
        public bool QuietHoursEnabled;

        [DataMember(Name = "quietStartHour", EmitDefaultValue = false)]
        public int? QuietStartHour;

        [DataMember(Name = "quietEndHour", EmitDefaultValue = false)]
        public int? QuietEndHour;

        // Identifies the recurring reminder that produced this completed/snoozed occurrence.
        // Absent on existing reminders.json records.
        [DataMember(Name = "parentId", EmitDefaultValue = false)]
        public string ParentId;

        // Persists until the user dismisses or snoozes the actual notification.
        // Absent/false in legacy history rows; never replays already completed history.
        [DataMember(Name = "pendingAlert", EmitDefaultValue = false)]
        public bool PendingAlert;

        // Distinguishes an intentional snooze from a stale hourly notification.
        [DataMember(Name = "snoozed", EmitDefaultValue = false)]
        public bool Snoozed;

        // Local intent only. Legacy deferred rows remain snoozed. A manual plan
        // move uses the existing v1 "moved" action with the same slot identity.
        [DataMember(Name = "movedByUser", EmitDefaultValue = false)]
        public bool MovedByUser;

        // Delivery and task completion are independent. Missing values are legacy:
        // active or unacknowledged rows are unfinished; acknowledged history stays completed.
        [DataMember(Name = "taskCompleted", EmitDefaultValue = false)]
        public bool? TaskCompleted;

        // Explicitly skipped is terminal, but never completed. Missing on legacy data.
        [DataMember(Name = "taskSkipped", EmitDefaultValue = false)]
        public bool TaskSkipped;

        // OriginalDueLocal is the first known planned slot, not a fabricated
        // pre-upgrade date. Skipped forward-moved tasks use their original day.
        [DataMember(Name = "originalDueLocal", EmitDefaultValue = false)]
        public string OriginalDueLocal;

        // Preserve the actual postponed deadline when a skip is assigned to its original day.
        [DataMember(Name = "skippedScheduledDueLocal", EmitDefaultValue = false)]
        public string SkippedScheduledDueLocal;

        // Legacy backup integrity only. Current actions persist closure without a timestamp.
        [DataMember(Name = "completedLocal", EmitDefaultValue = false)]
        public string CompletedLocal;

        [DataMember(Name = "skipReason", EmitDefaultValue = false)]
        public string SkipReason;

        // Restoring a past task grants the rest of the current local day
        // without rewriting its planned date or replaying an old alert.
        [DataMember(Name = "restoredLocal", EmitDefaultValue = false)]
        public string RestoredLocal;

        // Detached occurrences use Repeat=once; retain the series rule at detachment.
        [DataMember(Name = "occurrenceRepeat", EmitDefaultValue = false)]
        public string OccurrenceRepeat;

        // Slots detached ahead of the parent cursor. Kept on the series, not
        // derived from history (which the user may delete). Never mutate arrays in place.
        [DataMember(Name = "excludedSlots", EmitDefaultValue = false)]
        public string[] ExcludedSlots;

        // Set only after the user rejects a remote deletion. The series stays
        // on this device but is never projected or uploaded again.
        [DataMember(Name = "syncLocalOnly", EmitDefaultValue = false)]
        public bool SyncLocalOnly;

        // Local backup state only. ReminderSyncSeries deliberately omits it.
        [DataMember(Name = "awaitingRestoreCheck", EmitDefaultValue = false)]
        internal bool AwaitingRestoreCheck;

        internal static bool EqualSlots(string[] left, string[] right)
        {
            if (Object.ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }

        internal ReminderItem Copy()
        {
            ReminderItem copy = (ReminderItem)MemberwiseClone();
            if (ExcludedSlots != null) copy.ExcludedSlots = (string[])ExcludedSlots.Clone();
            return copy;
        }

        internal bool SameState(ReminderItem other)
        {
            return other != null && Id == other.Id && Title == other.Title &&
                DueLocal == other.DueLocal && Repeat == other.Repeat && Active == other.Active &&
                Kind == other.Kind && InboxRank == other.InboxRank && ScheduleEpoch == other.ScheduleEpoch &&
                Favorite == other.Favorite && ExplicitlyActive == other.ExplicitlyActive && OnceDeliveryConsumed == other.OnceDeliveryConsumed &&
                SyncAnchorLocal == other.SyncAnchorLocal &&
                RepeatDay == other.RepeatDay && RepeatMonth == other.RepeatMonth &&
                RepeatWeekdays == other.RepeatWeekdays && RepeatHours == other.RepeatHours &&
                QuietHoursEnabled == other.QuietHoursEnabled && QuietStartHour == other.QuietStartHour &&
                QuietEndHour == other.QuietEndHour && ParentId == other.ParentId &&
                PendingAlert == other.PendingAlert && Snoozed == other.Snoozed && MovedByUser == other.MovedByUser &&
                TaskCompleted == other.TaskCompleted && TaskSkipped == other.TaskSkipped &&
                OriginalDueLocal == other.OriginalDueLocal && SkippedScheduledDueLocal == other.SkippedScheduledDueLocal && CompletedLocal == other.CompletedLocal &&
                SkipReason == other.SkipReason && RestoredLocal == other.RestoredLocal && OccurrenceRepeat == other.OccurrenceRepeat &&
                SyncLocalOnly == other.SyncLocalOnly && AwaitingRestoreCheck == other.AwaitingRestoreCheck &&
                EqualSlots(ExcludedSlots, other.ExcludedSlots);
        }

        internal void ApplyFrom(ReminderItem other)
        {
            Title = other.Title; DueLocal = other.DueLocal; Repeat = other.Repeat;
            Kind = other.Kind; InboxRank = other.InboxRank; ScheduleEpoch = other.ScheduleEpoch;
            Favorite = other.Favorite; ExplicitlyActive = other.ExplicitlyActive; OnceDeliveryConsumed = other.OnceDeliveryConsumed;
            SyncAnchorLocal = other.SyncAnchorLocal;
            Active = other.Active; RepeatDay = other.RepeatDay; RepeatMonth = other.RepeatMonth;
            RepeatWeekdays = other.RepeatWeekdays; RepeatHours = other.RepeatHours;
            QuietHoursEnabled = other.QuietHoursEnabled; QuietStartHour = other.QuietStartHour;
            QuietEndHour = other.QuietEndHour; ParentId = other.ParentId;
            PendingAlert = other.PendingAlert; Snoozed = other.Snoozed; MovedByUser = other.MovedByUser;
            TaskCompleted = other.TaskCompleted; TaskSkipped = other.TaskSkipped;
            OriginalDueLocal = other.OriginalDueLocal; SkippedScheduledDueLocal = other.SkippedScheduledDueLocal; CompletedLocal = other.CompletedLocal;
            SkipReason = other.SkipReason; RestoredLocal = other.RestoredLocal; OccurrenceRepeat = other.OccurrenceRepeat;
            SyncLocalOnly = other.SyncLocalOnly;
            AwaitingRestoreCheck = other.AwaitingRestoreCheck;
            ExcludedSlots = other.ExcludedSlots == null ? null : (string[])other.ExcludedSlots.Clone();
        }
    }

    // Wire projection only; not a cloud write. Preserve legacy data locally
    // when a row cannot yet be represented without losing information.
    [DataContract]
    internal sealed class ReminderSyncSeries
    {
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "title")] public string Title;
        [DataMember(Name = "dueLocal")] public string DueLocal;
        [DataMember(Name = "repeat")] public string Repeat;
        [DataMember(Name = "active")] public bool Active;
        [DataMember(Name = "repeatDay")] public int? RepeatDay;
        [DataMember(Name = "repeatMonth")] public int? RepeatMonth;
        [DataMember(Name = "hourInterval")] public int? HourInterval;
        [DataMember(Name = "repeatWeekdays")] public int? RepeatWeekdays;
        [DataMember(Name = "quietStartHour")] public int? QuietStartHour;
        [DataMember(Name = "quietEndHour")] public int? QuietEndHour;
        [DataMember(Name = "favorite", EmitDefaultValue = false)] public bool Favorite;
        [DataMember(Name = "fieldRevisions", EmitDefaultValue = false)] public string FieldRevisions;

        internal string Kind, InboxRank, ScheduleEpoch, RankRevision;
        internal bool IsInbox { get { return Kind=="inbox"; } }
        internal int WireSchema { get { return ScheduleEpoch==null?1:2; } }
        internal static bool CanonicalEpoch(string value)
        {
            Guid id;
            return Guid.TryParseExact(value,"D",out id)&&value==id.ToString("D");
        }
        internal static bool CanonicalRank(string value)
        {
            long rank;
            return Int64.TryParse(value,System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,out rank)&&
                value==rank.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // Local delivery history and unmapped occurrence actions stay on this
        // device. They are never converted into an invented series edit.
        internal static bool IsLocalOnly(ReminderItem row)
        {
            if (row == null) return true;
            if (row.SyncLocalOnly) return true;
            if (!String.IsNullOrEmpty(row.ParentId)) return true;
            if (row.Repeat == "once" && (row.Snoozed ||
                (row.OriginalDueLocal != null && row.OriginalDueLocal != row.DueLocal))) return true;
            if (!row.ExplicitlyActive.HasValue && !row.Active) return true;
            return false;
        }

        internal static ReminderSyncSeries Project(ReminderItem row)
        {
            if (!ReminderStore.IsValid(row) || !String.IsNullOrEmpty(row.ParentId) ||
                ReminderStore.IsTaskClosed(row))
                throw new InvalidDataException("Not an open root reminder.");
            if (!row.ExplicitlyActive.HasValue && !row.Active)
                throw new InvalidDataException("Legacy reminder intent is ambiguous.");
            if (row.Repeat == "once" && (row.Snoozed ||
                (row.OriginalDueLocal != null && row.OriginalDueLocal != row.DueLocal)))
                throw new InvalidDataException("One-off occurrence requires explicit exception mapping.");
            if (ReminderStore.IsInbox(row))
                return new ReminderSyncSeries { Id=row.Id, Title=row.Title, Kind="inbox",
                    InboxRank=row.InboxRank, ScheduleEpoch=row.ScheduleEpoch, Favorite=row.Favorite, Repeat="once", Active=true };
            string anchor = row.SyncAnchorLocal ?? row.DueLocal;
            DateTime date, cursor;
            if (!ReminderStore.TryParse(anchor, out date) || date.Second != 0 ||
                !ReminderStore.TryParse(row.DueLocal, out cursor) || cursor.Second != 0)
                throw new InvalidDataException("Unsupported sub-minute anchor; do not round its identity.");
            int? day = row.Repeat == "monthly" || row.Repeat == "yearly"
                ? (int?)(row.RepeatDay ?? date.Day) : null;
            int? month = row.Repeat == "yearly" ? (int?)(row.RepeatMonth ?? date.Month) : null;
            if ((month.HasValue && month.Value != date.Month) ||
                (day.HasValue && date.Day != Math.Min(day.Value, DateTime.DaysInMonth(date.Year,date.Month))))
                throw new InvalidDataException("Inconsistent calendar anchor.");
            return new ReminderSyncSeries {
                Id=row.Id, Title=row.Title, Kind=row.ScheduleEpoch==null?null:"scheduled", ScheduleEpoch=row.ScheduleEpoch, Favorite=row.Favorite, DueLocal=anchor, Repeat=row.Repeat,
                Active=row.ExplicitlyActive ?? row.Active, RepeatDay=day, RepeatMonth=month,
                HourInterval=row.Repeat=="hourly" ? (int?)ReminderStore.HourlyInterval(row) : null,
                RepeatWeekdays=row.Repeat=="custom_weekdays" ? row.RepeatWeekdays : null,
                QuietStartHour=row.Repeat=="hourly"&&row.QuietHoursEnabled ? row.QuietStartHour : null,
                QuietEndHour=row.Repeat=="hourly"&&row.QuietHoursEnabled ? row.QuietEndHour : null
            };
        }

        // A remote record is only a candidate until the separately confirmed
        // sync transaction. No delivery state or local history comes from the wire.
        internal ReminderItem ToLocalCandidate()
        {
            if(IsInbox)
            {
                if(DueLocal!=null || Repeat!="once" || !Active || RepeatDay.HasValue ||
                    RepeatMonth.HasValue || HourInterval.HasValue || RepeatWeekdays.HasValue ||
                    QuietStartHour.HasValue || QuietEndHour.HasValue || !CanonicalRank(InboxRank) ||
                    !CanonicalEpoch(ScheduleEpoch))
                    throw new InvalidDataException("Invalid Inbox payload.");
                var inbox=new ReminderItem { Id=Id, Title=Title, Kind="inbox", InboxRank=InboxRank,
                    ScheduleEpoch=ScheduleEpoch, Favorite=Favorite, Repeat="once", Active=false, ExplicitlyActive=true, TaskCompleted=false };
                if(!ReminderStore.IsValid(inbox)) throw new InvalidDataException("Invalid Inbox reminder.");
                return inbox;
            }
            if(Kind!=null && (Kind!="scheduled"||!CanonicalEpoch(ScheduleEpoch)||InboxRank!=null||RankRevision!=null))
                throw new InvalidDataException("Invalid scheduled generation.");
            if ((Repeat != "monthly" && Repeat != "yearly" && RepeatDay.HasValue) ||
                (Repeat != "yearly" && RepeatMonth.HasValue) ||
                (Repeat == "hourly" ? !HourInterval.HasValue : HourInterval.HasValue) ||
                (Repeat != "custom_weekdays" && RepeatWeekdays.HasValue) ||
                (QuietStartHour.HasValue != QuietEndHour.HasValue) ||
                (Repeat != "hourly" && QuietStartHour.HasValue))
                throw new InvalidDataException("Unsupported series field combination.");
            var row = new ReminderItem {
                Id = Id, Title = Title, Kind=Kind, ScheduleEpoch=ScheduleEpoch, DueLocal = DueLocal, SyncAnchorLocal = DueLocal,
                Repeat = Repeat, Active = Active, Favorite = Favorite, ExplicitlyActive = Active,
                OnceDeliveryConsumed = Repeat == "once" ? (bool?)false : null,
                TaskCompleted = Repeat == "once" ? (bool?)false : null,
                RepeatDay = RepeatDay, RepeatMonth = RepeatMonth, RepeatHours = HourInterval,
                RepeatWeekdays = RepeatWeekdays, QuietHoursEnabled = QuietStartHour.HasValue,
                QuietStartHour = QuietStartHour, QuietEndHour = QuietEndHour
            };
            // PocketHub permits a lower-bound date outside the weekday mask.
            // Windows requires its live cursor to be an actual scheduled slot;
            // advance that cursor only, keeping the original portable anchor.
            if (ReminderStore.IsWeekdayRepeat(Repeat))
            {
                DateTime lowerBound;
                int mask=ReminderStore.WeekdayMask(Repeat,RepeatWeekdays);
                if (mask<1||mask>127||!ReminderStore.TryParse(DueLocal,out lowerBound))
                    throw new InvalidDataException("Invalid weekday lower bound.");
                try { row.DueLocal=ReminderStore.ToValue(ReminderStore.FirstSelectedWeekday(lowerBound,mask)); }
                catch(ArgumentOutOfRangeException e) { throw new InvalidDataException("Weekday schedule exceeds supported date range.",e); }
            }
            // Also validates date precision, calendar anchors, rule and identity.
            Project(row);
            if (row.QuietHoursEnabled)
            {
                DateTime anchor;
                ReminderStore.TryParse(row.DueLocal, out anchor);
                bool reachable = false;
                for (int n = 0; n < 24; n++)
                {
                    int hour = (anchor.Hour + n * HourInterval.Value) % 24;
                    if (!ReminderStore.IsQuietHour(row, new DateTime(2000,1,1,hour,0,0)))
                        reachable = true;
                }
                if (!reachable) throw new InvalidDataException("Hourly schedule has no allowed slot.");
            }
            return row;
        }

        internal string Encode()
        {
            using (MemoryStream stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ReminderSyncSeries)).WriteObject(stream,this);
                string json=System.Text.Encoding.UTF8.GetString(stream.ToArray());
                if(WireSchema==1) return json;
                if(!CanonicalEpoch(ScheduleEpoch)||Kind!="inbox"&&Kind!="scheduled")
                    throw new InvalidDataException("Invalid generation.");
                // These canonical fields have restricted alphabets; nulls are explicit.
                if(InboxRank!=null&&!CanonicalRank(InboxRank)) throw new InvalidDataException("Invalid rank.");
                if(RankRevision!=null && RankRevision.IndexOfAny(new[]{'\\','"', '\r','\n'})>=0)
                    throw new InvalidDataException("Invalid rank revision.");
                return json.Substring(0,json.Length-1)+",\"kind\":\""+Kind+"\",\"inboxRank\":"+
                    (InboxRank==null?"null":"\""+InboxRank+"\"")+",\"scheduleEpoch\":\""+ScheduleEpoch+
                    "\",\"rankRevision\":"+(RankRevision==null?"null":"\""+RankRevision+"\"")+"}";

            }
        }
    }

    [DataContract]
    public sealed class ReminderDocument
    {
        [DataMember(Name = "version")]
        public int Version = 1;

        [DataMember(Name = "reminders")]
        public List<ReminderItem> Reminders = new List<ReminderItem>();

        // Actual local time at which reliable accounting was activated.
        // Earlier data may be incomplete; the first calendar day may be partial.
        [DataMember(Name = "historyStartedLocal", EmitDefaultValue = false)]
        public string HistoryStartedLocal;

        // In-memory only: a staged UI mutation must not overwrite a newer cloud
        // commit. Old JSON and backup formats are unchanged.
        internal long? StoreRevision;
        private ReminderDocument stageOrigin;

        internal void MarkPersisted(long revision)
        {
            StoreRevision = revision;
            if (stageOrigin != null) stageOrigin.StoreRevision = revision;
        }

        internal ReminderDocument Stage()
        {
            return new ReminderDocument
            {
                Version = Version, HistoryStartedLocal = HistoryStartedLocal,
                Reminders = new List<ReminderItem>(Reminders),
                StoreRevision = StoreRevision, stageOrigin = this
            };
        }

        internal void HoldRestoredReminders(bool holdInbox = true)
        {
            foreach (var row in Reminders)
                if (!ReminderStore.IsTaskClosed(row) && (holdInbox || !ReminderStore.IsInbox(row))) row.AwaitingRestoreCheck = true;
        }
    }

    public static class ReminderStore
    {
        public static readonly string FilePath = Path.Combine(ConfigStore.DirectoryPath, "reminders.json");
        private static readonly string Format = "yyyy-MM-dd'T'HH:mm:ss";

        public static string ToValue(DateTime local)
        {
            return local.ToString(Format, CultureInfo.InvariantCulture);
        }

        public static bool TryParse(string value, out DateTime date)
        {
            return DateTime.TryParseExact(value, Format, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        }

        internal static int WeekdayIndex(DayOfWeek day)
        {
            // DayOfWeek starts at Sunday; stored mask starts at Monday.
            return ((int)day + 6) % 7;
        }

        internal static bool IsWeekdayRepeat(string repeat)
        {
            return repeat == "weekdays" || repeat == "weekends" || repeat == "custom_weekdays";
        }

        internal static int WeekdayMask(string repeat, int? selected)
        {
            if (repeat == "weekdays") return 31; // Monday–Friday
            if (repeat == "weekends") return 96; // Saturday–Sunday
            return repeat == "custom_weekdays" ? selected ?? 0 : 0;
        }

        // The selected date is the lower bound, not necessarily an occurrence day.
        internal static DateTime FirstSelectedWeekday(DateTime start, int mask)
        {
            if (mask <= 0 || mask > 127) throw new ArgumentOutOfRangeException("mask");
            for (int offset = 0; offset < 7; offset++)
            {
                DateTime candidate = start.AddDays(offset);
                if ((mask & (1 << WeekdayIndex(candidate.DayOfWeek))) != 0) return candidate;
            }
            throw new InvalidOperationException(UiLanguage.T("Не удалось найти выбранный день недели.", "Could not find the selected weekday."));
        }

        // The interval [start, end) may cross midnight (e.g. 22:00–09:00).
        internal static bool IsQuietHour(ReminderItem item, DateTime time)
        {
            if (item == null || !item.QuietHoursEnabled ||
                !item.QuietStartHour.HasValue || !item.QuietEndHour.HasValue) return false;
            int from = item.QuietStartHour.Value;
            int until = item.QuietEndHour.Value;
            if (from == until) return false; // Rejected by validation; never silence a full day.
            return from < until
                ? time.Hour >= from && time.Hour < until
                : time.Hour >= from || time.Hour < until;
        }

        internal static int HourlyInterval(ReminderItem item)
        {
            return item == null ? 1 : item.RepeatHours.GetValueOrDefault(1);
        }

        internal static DateTime FirstAllowedHourly(ReminderItem item, DateTime candidate)
        {
            // Do not shift the phase: only whole N-hour slots are valid.
            int interval = HourlyInterval(item);
            for (int slot = 0; slot < 24; slot++)
            {
                if (!IsQuietHour(item, candidate)) return candidate;
                if (slot != 23) candidate = candidate.AddHours(interval);
            }
            // A 24-hour cycle has at most 24 distinct hourly slots.
            throw new InvalidOperationException(
                UiLanguage.T("При выбранном интервале все срабатывания попадают в тихие часы.", "With the selected interval, all occurrences fall within quiet hours."));
        }

        internal static DateTime NextAllowedHourly(ReminderItem item, DateTime candidate)
        {
            // Used for already saved reminders too. An old unsatisfiable
            // schedule must stay readable and silent, not crash the timer.
            DateTime first = candidate;
            int interval = HourlyInterval(item);
            for (int slot = 0; slot < 24; slot++)
            {
                if (!IsQuietHour(item, candidate)) return candidate;
                if (slot != 23) candidate = candidate.AddHours(interval);
            }
            return first;
        }

        internal static DateTime FirstNonQuietHour(ReminderItem item, DateTime candidate)
        {
            // Snoozes are deliberate one-off notifications, not N-hour slots.
            for (int skipped = 0; skipped < 24 && IsQuietHour(item, candidate); skipped++)
                candidate = candidate.AddHours(1);
            return candidate;
        }

        // The most recent permitted slot, not every missed occurrence after sleep.
        internal static DateTime LatestHourlyOccurrence(ReminderItem item, DateTime now)
        {
            DateTime start;
            if (!TryParse(item.DueLocal, out start) || start > now) return DateTime.MinValue;
            int interval = HourlyInterval(item);
            DateTime candidate = start.AddHours(
                Math.Floor((now - start).TotalHours / interval) * interval);
            for (int skipped = 0; skipped < 24 && candidate >= start &&
                IsQuietHour(item, candidate); skipped++)
                candidate = candidate.AddHours(-interval);
            return candidate >= start ? candidate : DateTime.MinValue;
        }

        internal static string RepeatLabel(ReminderItem item)
        {
            if (item.Repeat == "hourly")
            {
                int hours = HourlyInterval(item);
                string period = hours == 1 ? UiLanguage.T("каждый час", "every hour") :
                    String.Format(CultureInfo.CurrentCulture, UiLanguage.T("каждые {0} ч.", "every {0} h"), hours);
                return item.QuietHoursEnabled && item.QuietStartHour.HasValue && item.QuietEndHour.HasValue
                    ? String.Format(CultureInfo.CurrentCulture,
                        UiLanguage.T("{0} · тихие часы {1:D2}:00–{2:D2}:00", "{0} · quiet hours {1:D2}:00–{2:D2}:00"),
                        period, item.QuietStartHour.Value, item.QuietEndHour.Value)
                    : period;
            }
            if (item.Repeat == "daily") return UiLanguage.T("ежедневно", "daily");
            if (item.Repeat == "weekly") return UiLanguage.T("еженедельно", "weekly");
            if (item.Repeat == "monthly") return UiLanguage.T("ежемесячно", "monthly");
            if (item.Repeat == "yearly") return UiLanguage.T("ежегодно", "yearly");
            if (item.Repeat == "weekdays") return UiLanguage.T("по будням", "on weekdays");
            if (item.Repeat == "weekends") return UiLanguage.T("по выходным", "on weekends");
            if (item.Repeat == "custom_weekdays")
            {
                string[] labels = { UiLanguage.T("Пн", "Mon"), UiLanguage.T("Вт", "Tue"), UiLanguage.T("Ср", "Wed"), UiLanguage.T("Чт", "Thu"), UiLanguage.T("Пт", "Fri"), UiLanguage.T("Сб", "Sat"), UiLanguage.T("Вс", "Sun") };
                List<string> selected = new List<string>();
                int mask = WeekdayMask(item.Repeat, item.RepeatWeekdays);
                int singleDay = -1;
                for (int i = 0; i < labels.Length; i++)
                    if ((mask & (1 << i)) != 0)
                    {
                        selected.Add(labels[i]);
                        singleDay = i;
                    }
                if (selected.Count == 1)
                {
                    string[] oneDay = { UiLanguage.T("каждый понедельник", "every Monday"), UiLanguage.T("каждый вторник", "every Tuesday"), UiLanguage.T("каждую среду", "every Wednesday"),
                        UiLanguage.T("каждый четверг", "every Thursday"), UiLanguage.T("каждую пятницу", "every Friday"), UiLanguage.T("каждую субботу", "every Saturday"), UiLanguage.T("каждое воскресенье", "every Sunday") };
                    return oneDay[singleDay];
                }
                return UiLanguage.T("по дням недели: ", "on weekdays: ") + String.Join(", ", selected.ToArray());
            }
            return UiLanguage.T("один раз", "once");
        }

        internal static bool IsExcludedSlot(ReminderItem item, DateTime slot)
        {
            return item.ExcludedSlots != null && Array.IndexOf(item.ExcludedSlots, ToValue(slot)) >= 0;
        }

        // IDs are stable for a series slot before and after delivery/detachment,
        // independent of a later reschedule. Legacy history IDs are unchanged.
        internal static string OccurrenceId(ReminderItem series, DateTime slot)
        {
            using (System.Security.Cryptography.SHA256 hash = System.Security.Cryptography.SHA256.Create())
            {
                string value = series.ScheduleEpoch == null
                    ? series.Id.Length.ToString(CultureInfo.InvariantCulture) + ":" + series.Id + ":" + ToValue(slot)
                    : "inbox-occurrence-v1\n" + series.Id + "\n" + series.ScheduleEpoch + "\n" + ToValue(slot);
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
                return "occ-" + BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static bool IsInbox(ReminderItem item)
        {
            return item != null && item.Kind == "inbox";
        }

        internal static bool IsValidInboxRank(string value, out long rank)
        {
            return Int64.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out rank) &&
                rank.ToString(CultureInfo.InvariantCulture) == value;
        }

        internal static bool IsValidScheduleEpoch(string value)
        {
            Guid parsed;
            return value != null && Guid.TryParseExact(value, "D", out parsed) && parsed.ToString("D") == value;
        }

        internal static bool IsValid(ReminderItem item)
        {
            if (item == null || String.IsNullOrWhiteSpace(item.Id) || String.IsNullOrWhiteSpace(item.Title)) return false;
            if (IsInbox(item))
            {
                long rank;
                return IsValidInboxRank(item.InboxRank, out rank) && IsValidScheduleEpoch(item.ScheduleEpoch) &&
                    item.DueLocal == null && item.Repeat == "once" && !item.Active && item.ExplicitlyActive == true &&
                    item.TaskCompleted == false && !item.TaskSkipped && !item.PendingAlert && !item.OnceDeliveryConsumed.HasValue &&
                    item.SyncAnchorLocal == null && item.OriginalDueLocal == null && item.SkippedScheduledDueLocal == null &&
                    item.ParentId == null && !item.Snoozed && !item.MovedByUser && item.CompletedLocal == null &&
                    item.SkipReason == null && item.RestoredLocal == null && item.OccurrenceRepeat == null &&
                    item.ExcludedSlots == null && !item.RepeatDay.HasValue && !item.RepeatMonth.HasValue &&
                    !item.RepeatWeekdays.HasValue && !item.RepeatHours.HasValue && !item.QuietHoursEnabled &&
                    !item.QuietStartHour.HasValue && !item.QuietEndHour.HasValue;
            }
            if ((item.Kind != null && item.Kind != "scheduled") || item.InboxRank != null ||
                (item.ScheduleEpoch != null && !IsValidScheduleEpoch(item.ScheduleEpoch))) return false;
            DateTime date;
            if (item == null || String.IsNullOrWhiteSpace(item.Id) || String.IsNullOrWhiteSpace(item.Title) ||
                !TryParse(item.DueLocal, out date) ||
                (item.Repeat != "once" && item.Repeat != "hourly" &&
                 item.Repeat != "daily" && item.Repeat != "weekly" &&
                 item.Repeat != "monthly" && item.Repeat != "yearly" &&
                 !IsWeekdayRepeat(item.Repeat))) return false;
            DateTime syncAnchor;
            if (item.SyncAnchorLocal != null &&
                (!String.IsNullOrEmpty(item.ParentId) || !TryParse(item.SyncAnchorLocal, out syncAnchor) ||
                 (item.Repeat != "once" && syncAnchor > date))) return false;
            if (item.ExplicitlyActive == false && (item.Active || item.PendingAlert)) return false;
            if (item.TaskSkipped && (item.Active || item.Repeat != "once" || item.PendingAlert || item.TaskCompleted != false)) return false;
            DateTime metadataDate;
            if (item.OriginalDueLocal != null && (item.Repeat != "once" || !TryParse(item.OriginalDueLocal, out metadataDate))) return false;
            if (item.SkippedScheduledDueLocal != null && (!item.TaskSkipped || item.OriginalDueLocal != item.DueLocal ||
                !TryParse(item.SkippedScheduledDueLocal, out metadataDate) || metadataDate.Date <= date.Date)) return false;
            if (item.CompletedLocal != null && (!IsTaskCompleted(item) || !TryParse(item.CompletedLocal, out metadataDate))) return false;
            if (item.RestoredLocal != null && (item.Repeat != "once" || IsTaskClosed(item) || !TryParse(item.RestoredLocal, out metadataDate))) return false;
            if (item.SkipReason != null && (!item.TaskSkipped ||
                (item.SkipReason != "manual" && item.SkipReason != "dayEnded"))) return false;
            if (item.OccurrenceRepeat != null && (item.Repeat != "once" || String.IsNullOrEmpty(item.ParentId) ||
                (item.OccurrenceRepeat != "hourly" && item.OccurrenceRepeat != "daily" &&
                 item.OccurrenceRepeat != "weekly" && item.OccurrenceRepeat != "monthly" &&
                 item.OccurrenceRepeat != "yearly" && !IsWeekdayRepeat(item.OccurrenceRepeat)))) return false;
            if (item.ExcludedSlots != null)
            {
                // Exclusions span multiple days. Only the hourly projection of
                // one calendar day is limited to 24, never the persisted set.
                if (item.Repeat == "once" || !String.IsNullOrEmpty(item.ParentId))
                    return false;
                HashSet<string> slots = new HashSet<string>(StringComparer.Ordinal);
                foreach (string value in item.ExcludedSlots)
                {
                    DateTime slot;
                    if (!TryParse(value, out slot) || !slots.Add(value)) return false;
                }
            }
            if (item.RepeatHours.HasValue &&
                (item.RepeatHours.Value < 1 || item.RepeatHours.Value > 24)) return false;
            if ((item.QuietStartHour.HasValue &&
                    (item.QuietStartHour.Value < 0 || item.QuietStartHour.Value > 23)) ||
                (item.QuietEndHour.HasValue &&
                    (item.QuietEndHour.Value < 0 || item.QuietEndHour.Value > 23))) return false;
            // Fired hourly alerts become standalone history rows (repeat=once)
            // but must retain their original quiet-hour rules.
            if (item.QuietHoursEnabled &&
                ((item.Repeat != "hourly" &&
                  (item.Repeat != "once" || String.IsNullOrWhiteSpace(item.ParentId))) ||
                 !item.QuietStartHour.HasValue || !item.QuietEndHour.HasValue ||
                 item.QuietStartHour.Value == item.QuietEndHour.Value)) return false;
            if ((item.RepeatDay.HasValue && (item.RepeatDay.Value < 1 || item.RepeatDay.Value > 31)) ||
                (item.RepeatMonth.HasValue && (item.RepeatMonth.Value < 1 || item.RepeatMonth.Value > 12)) ||
                (item.RepeatWeekdays.HasValue && (item.RepeatWeekdays.Value < 1 || item.RepeatWeekdays.Value > 127)))
                return false;
            if (item.Repeat == "custom_weekdays" && !item.RepeatWeekdays.HasValue) return false;
            if (IsWeekdayRepeat(item.Repeat) &&
                (WeekdayMask(item.Repeat, item.RepeatWeekdays) & (1 << WeekdayIndex(date.DayOfWeek))) == 0)
                return false;
            // February 29 is valid as an anchor, even when this occurrence falls in an ordinary year.
            return item.Repeat != "yearly" || (item.RepeatDay ?? date.Day) <=
                DateTime.DaysInMonth(2000, item.RepeatMonth ?? date.Month);
        }

        // The same closed run restarted offline on two clients must yield one new identity.
        internal static string RestartId(string priorId)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes("restart:" + priorId));
                return BitConverter.ToString(bytes, 0, 16).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static bool CanChangeReminderEnabled(ReminderItem item)
        {
            return item != null && !IsInbox(item) && String.IsNullOrEmpty(item.ParentId) &&
                (!IsTaskClosed(item) || item.SkipReason == "dayEnded");
        }

        internal static bool IsReminderEnabled(ReminderItem item)
        {
            return item.ExplicitlyActive ?? item.Active;
        }

        // Work on a staged copy; a failed write must leave live intent unchanged.
        internal static ReminderItem WithReminderEnabled(ReminderItem item, bool enabled)
        {
            if (!CanChangeReminderEnabled(item)) throw new InvalidOperationException("Only open root reminders can be enabled or disabled.");
            ReminderItem next = item.Copy();
            if (next.SyncAnchorLocal == null) next.SyncAnchorLocal = item.DueLocal;
            if (item.Repeat == "once")
            {
                // An inactive legacy one-off may already have fired. Never
                // turn an ambiguous delivered reminder into a fresh alarm.
                bool consumed = item.OnceDeliveryConsumed ?? !item.Active;
                next.OnceDeliveryConsumed = consumed;
                next.Active = enabled && !consumed;
                if (!enabled) next.TaskCompleted = false;
            }
            else next.Active = enabled;
            next.ExplicitlyActive = enabled;
            if (!enabled) next.PendingAlert = false;
            return next;
        }

        // Stage the cursor and every affected alert with the parent. A disabled
        // exception retains the original slot and the last explicit deadline.
        internal static void ApplySeriesIntent(ReminderDocument pending, ReminderItem previous,
            ReminderItem next, DateTime now)
        {
            if (previous == null || previous.Repeat == "once" ||
                (previous.ExplicitlyActive == false) == (next.ExplicitlyActive == false)) return;
            bool enable = next.Active && next.Repeat != "once";
            DateTime cursor;
            if (enable && TryParse(next.DueLocal, out cursor) && (cursor <= now || IsExcludedSlot(next, cursor)))
                next.ApplyFrom(AfterOccurrence(next, cursor > now ? cursor : now));
            for (int i = 0; i < pending.Reminders.Count; ++i)
            {
                var child = pending.Reminders[i];
                DateTime due;
                if (child.ParentId != previous.Id || child.ExplicitlyActive == false ||
                    (IsTaskClosed(child) && child.SkipReason != "dayEnded") || !TryParse(child.DueLocal, out due)) continue;
                if (!enable && IsTaskClosed(child)) continue;
                var copy = child.Copy();
                copy.Active = enable && due > now && !IsTaskClosed(child) && (copy.Snoozed || copy.MovedByUser);
                copy.PendingAlert = false;
                copy.TaskCompleted = false;
                if (enable && !copy.Active)
                {
                    copy.TaskSkipped = true;
                    copy.RestoredLocal = null;
                    copy.SkipReason = "manual";
                    AttributeSkippedTask(copy);
                }
                pending.Reminders[i] = copy;
            }
        }

        // Editing a disabled series must not silently enable it. An explicitly
        // tracked delivered one-off stays consumed on a title-only edit.
        internal static void PreserveReminderIntent(ReminderItem edited, ReminderItem existing)
        {
            edited.AwaitingRestoreCheck = existing != null && existing.AwaitingRestoreCheck;
            if (!String.IsNullOrEmpty(edited.ParentId)) return;
            // A series kept here after rejecting a remote deletion must stay
            // local-only across ordinary title, schedule and plugin edits.
            edited.SyncLocalOnly = existing != null && existing.SyncLocalOnly;
            edited.ExplicitlyActive = existing == null ? true : existing.ExplicitlyActive;
            bool sameSchedule = existing != null && edited.Repeat == existing.Repeat &&
                edited.DueLocal == existing.DueLocal && edited.RepeatDay == existing.RepeatDay &&
                edited.RepeatMonth == existing.RepeatMonth && edited.RepeatWeekdays == existing.RepeatWeekdays &&
                HourlyInterval(edited) == HourlyInterval(existing) &&
                edited.QuietHoursEnabled == existing.QuietHoursEnabled &&
                edited.QuietStartHour == existing.QuietStartHour && edited.QuietEndHour == existing.QuietEndHour;
            edited.SyncAnchorLocal = sameSchedule ? existing.SyncAnchorLocal ?? existing.DueLocal : edited.DueLocal;
            if (edited.Repeat == "once")
            {
                bool same = existing != null && existing.Repeat == "once" && existing.DueLocal == edited.DueLocal;
                edited.OnceDeliveryConsumed = same ? existing.OnceDeliveryConsumed : (bool?)false;
                if (same && existing.OnceDeliveryConsumed == true) edited.Active = false;
            }
            if (edited.ExplicitlyActive == false) edited.Active = false;
        }

        internal static bool IsTaskCompleted(ReminderItem item)
        {
            return item != null && !IsInbox(item) && !item.TaskSkipped && !item.Active && item.Repeat == "once" &&
                (item.TaskCompleted ?? !item.PendingAlert);
        }

        internal static bool IsTaskClosed(ReminderItem item)
        {
            return IsTaskCompleted(item) || (item != null && item.TaskSkipped);
        }

        internal static bool HasRecordedOccurrence(ReminderItem item, DateTime now)
        {
            if (IsTaskClosed(item) || item.PendingAlert || item.OnceDeliveryConsumed == true ||
                item.RestoredLocal != null) return true;
            // This is a sync conflict check, never a block on a confirmed local deletion.
            // A detached occurrence may have been acknowledged without completion.
            DateTime date;
            if ((item.Snoozed || item.MovedByUser) && TryParse(item.OriginalDueLocal, out date) && date <= now)
                return true;
            return !String.IsNullOrEmpty(item.ParentId) &&
                (!item.Active || !TryParse(item.DueLocal, out date) || date <= now);
        }

        // Advance on the original recurrence cadence, then skip detached slots
        // and prune exclusions older than the new cursor. Bounded by IsValid.
        internal static ReminderItem AfterOccurrence(ReminderItem item, DateTime now)
        {
            ReminderItem next = AfterOccurrenceRaw(item, now);
            if (item.ExcludedSlots == null || item.ExcludedSlots.Length == 0) return next;
            DateTime due;
            if (!TryParse(next.DueLocal, out due)) return next;
            for (int i = 0; i < item.ExcludedSlots.Length && IsExcludedSlot(item, due); i++)
            {
                ReminderItem advanced = AfterOccurrenceRaw(next, due);
                DateTime later;
                if (!TryParse(advanced.DueLocal, out later) || later <= due)
                    throw new InvalidOperationException("Recurring cursor did not advance.");
                next = advanced;
                due = later;
            }
            List<string> remaining = new List<string>();
            foreach (string value in item.ExcludedSlots)
            {
                DateTime excluded;
                if (TryParse(value, out excluded) && excluded >= due) remaining.Add(value);
            }
            next.ExcludedSlots = remaining.Count == 0 ? null : remaining.ToArray();
            return next;
        }

        private static ReminderItem AfterOccurrenceRaw(ReminderItem item, DateTime now)
        {
            if (!IsValid(item)) throw new InvalidDataException(UiLanguage.T("Некорректное напоминание.", "Invalid reminder."));
            DateTime date;
            TryParse(item.DueLocal, out date);
            ReminderItem next = item.Copy();
            // Older saved snoozes have no marker, but active child occurrences
            // only arise from user rescheduling/snoozing.
            next.Snoozed = item.Snoozed || (item.Repeat == "once" && item.Active &&
                !String.IsNullOrWhiteSpace(item.ParentId));
            if (date > now || !item.Active) return next;
            if (String.IsNullOrEmpty(item.ParentId) && next.SyncAnchorLocal == null)
                next.SyncAnchorLocal = item.DueLocal;
            if (item.Repeat == "once")
            {
                next.Active = false;
                if (String.IsNullOrEmpty(item.ParentId))
                {
                    next.ExplicitlyActive = item.ExplicitlyActive ?? true;
                    next.OnceDeliveryConsumed = true;
                }
                next.TaskCompleted = false;
                next.CompletedLocal = null;
                next.SkipReason = null;
            }
            else if (item.Repeat == "hourly")
            {
                int interval = HourlyInterval(item);
                double completedPeriods = Math.Floor((now - date).TotalHours / interval) + 1;
                next.DueLocal = ToValue(NextAllowedHourly(item,
                    date.AddHours(completedPeriods * interval)));
            }
            else if (item.Repeat == "daily" || item.Repeat == "weekly")
            {
                int period = item.Repeat == "daily" ? 1 : 7;
                int count = (int)Math.Floor((now - date).TotalDays / period) + 1;
                next.DueLocal = ToValue(date.AddDays((double)count * period));
            }
            else if (IsWeekdayRepeat(item.Repeat))
            {
                int mask = WeekdayMask(item.Repeat, item.RepeatWeekdays);
                DateTime start = now.Date.Add(date.TimeOfDay);
                if (start <= now) start = start.AddDays(1);
                next.DueLocal = ToValue(FirstSelectedWeekday(start, mask));
            }
            else
            {
                int day = item.RepeatDay ?? date.Day;
                next.RepeatDay = day;
                DateTime month;
                if (item.Repeat == "monthly")
                {
                    month = new DateTime(now.Year, now.Month, 1);
                    DateTime candidate = CalendarDate(month, day, date.TimeOfDay);
                    if (candidate <= now) month = month.AddMonths(1);
                }
                else
                {
                    int anchorMonth = item.RepeatMonth ?? date.Month;
                    next.RepeatMonth = anchorMonth;
                    month = new DateTime(now.Year, anchorMonth, 1);
                    DateTime candidate = CalendarDate(month, day, date.TimeOfDay);
                    if (candidate <= now) month = month.AddYears(1);
                }
                next.DueLocal = ToValue(CalendarDate(month, day, date.TimeOfDay));
            }
            return next;
        }

        private static DateTime CalendarDate(DateTime month, int day, TimeSpan time)
        {
            return new DateTime(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month))).Add(time);
        }

        internal static bool ValidHistoryBoundary(ReminderDocument document)
        {
            DateTime start;
            return document != null && (document.HistoryStartedLocal == null ||
                TryParse(document.HistoryStartedLocal, out start));
        }

        // Forward moves affect delivery and active views; only a terminal skip
        // belongs to the original planned day. Never invent dates for legacy rows.
        internal static bool AttributeSkippedTask(ReminderItem row)
        {
            DateTime original, current;
            if (row == null || !row.TaskSkipped || row.SkippedScheduledDueLocal != null ||
                !TryParse(row.OriginalDueLocal, out original) || !TryParse(row.DueLocal, out current) ||
                original.Date >= current.Date) return false;
            row.SkippedScheduledDueLocal = row.DueLocal;
            row.DueLocal = row.OriginalDueLocal;
            return true;
        }

        private static void CloseMissedTask(ReminderItem row)
        {
            row.Active = false; row.PendingAlert = false;
            row.TaskCompleted = false; row.TaskSkipped = true;
            row.CompletedLocal = null; row.SkipReason = "dayEnded"; row.RestoredLocal = null;
            AttributeSkippedTask(row);
        }

        // A past detached result is redundant only after the parent has passed
        // its original slot. A moved deadline may still lie ahead of the cursor.
        // The durable sync records and outbox are independent of these rows.
        private static bool RemoveExpiredSlots(ReminderDocument pending, DateTime cutoff)
        {
            var cursors = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (var row in pending.Reminders)
            {
                DateTime cursor;
                if (row.Repeat != "once" && !row.AwaitingRestoreCheck && TryParse(row.DueLocal, out cursor))
                    cursors[row.Id] = cursor;
            }
            return pending.Reminders.RemoveAll(delegate(ReminderItem row)
            {
                DateTime original, effective, cursor;
                if (String.IsNullOrEmpty(row.ParentId) || row.PendingAlert || row.AwaitingRestoreCheck ||
                    !IsTaskClosed(row) || !cursors.TryGetValue(row.ParentId, out cursor) ||
                    !TryParse(row.OriginalDueLocal, out original) || original >= cutoff || original >= cursor ||
                    !TryParse(row.SkippedScheduledDueLocal ?? row.DueLocal, out effective) || effective >= cutoff)
                    return false;
                // Keep the last delivery state of an automatically elapsed
                // exception until sync can distinguish it from a pending move.
                return row.SkipReason != "dayEnded" || (effective == original && !row.Snoozed &&
                    !row.MovedByUser);
            }) != 0;
        }

        // Stage reconciliation before applying changes or dismissing alerts.
        internal static bool PrepareHistoryRollover(ReminderDocument live, DateTime now, int slotBudget,
            out ReminderDocument pending, out bool caughtUp)
        {
            if (live == null || live.Reminders == null || !ValidHistoryBoundary(live))
                throw new InvalidDataException("Invalid reminder history boundary.");
            if (slotBudget < 1) throw new ArgumentOutOfRangeException("slotBudget");
            pending = live.Stage();
            caughtUp = true;
            bool changed = RemoveExpiredSlots(pending, now.Date);
            DateTime start;
            if (!TryParse(live.HistoryStartedLocal, out start))
            {
                pending.HistoryStartedLocal = ToValue(now);
                changed = true;
            }
            DateTime cutoff = now.Date;
            // New closures reach the journal before any subsequent pruning.
            for (int i = 0; i < pending.Reminders.Count; i++)
            {
                ReminderItem item = pending.Reminders[i];
                if (IsInbox(item) || item.AwaitingRestoreCheck) continue;
                // Disabled reminders are neither delivered nor implicitly skipped.
                if (item.ExplicitlyActive == false && !IsTaskClosed(item)) continue;
                // Correct previously stored skips even when the postponed due date is today.
                if (item.TaskSkipped)
                {
                    ReminderItem corrected = item.Copy();
                    if (AttributeSkippedTask(corrected))
                    {
                        pending.Reminders[i] = corrected;
                        changed = true;
                    }
                    continue;
                }
                DateTime due;
                if (!TryParse(item.DueLocal, out due) || due >= cutoff) continue;
                if (item.Repeat == "once")
                {
                    DateTime restored;
                    if (IsTaskClosed(item) || (TryParse(item.RestoredLocal, out restored) && restored.Date >= cutoff)) continue;
                    ReminderItem missed = item.Copy();
                    CloseMissedTask(missed);
                    pending.Reminders[i] = missed;
                    changed = true;
                    continue;
                }
                if (!item.Active) continue;
                // Advance directly across missed days, preserving the recurrence anchor,
                // the first slot today and any open detached exceptions.
                ReminderItem cursor = AfterOccurrence(item, cutoff.AddSeconds(-1));
                DateTime advanced;
                if (!TryParse(cursor.DueLocal, out advanced) || advanced < cutoff)
                    throw new InvalidDataException("Invalid recurrence cursor.");
                pending.Reminders[i] = cursor;
                changed = true;
            }
            return changed;
        }

        // Existing callers keep a stable facade. The persistence contract is
        // independent of recurrence, history calculations and WPF.
        // Change the backend only before opening the main window, or in an
        // isolated integration test. Production selection follows recovery tests.
        private static IReminderStore Storage = new JsonReminderStore(FilePath);
        internal static IReminderStore SelectBackend(IReminderStore storage)
        {
            if(storage==null) throw new ArgumentNullException("storage");
            IReminderStore previous=Storage; Storage=storage; return previous;
        }

        internal static T WithLocalMutation<T>(Func<T> action)
        {
            var profile=Storage as SqliteProfileReminderStore;
            return profile==null ? action() : profile.WithLocalMutation(action);
        }

        internal static T WithSyncWriter<T>(Func<SqliteReminderStore,T> action)
        {
            var profile=Storage as SqliteProfileReminderStore;
            if(profile==null) throw new InvalidOperationException("Cloud synchronization requires the SQLite reminder store.");
            return profile.WithSyncWriter(action);
        }
        internal static bool UsesProfileDatabase { get { return Storage is IProfileReminderStore; } }
        internal static ReminderDocument ReadPersisted(out string warning,out bool safeToSave)
        {
            var profile=Storage as IProfileReminderStore;
            return profile==null?Storage.Load(out warning,out safeToSave):profile.ReadPersisted(out warning,out safeToSave);
        }
        internal static bool SupportsFirstMerge { get { return Storage is SqliteProfileReminderStore; } }

        internal static string ProfileSignature()
        {
            var profile=Storage as IProfileReminderStore;
            return profile==null?null:profile.Signature();
        }
        internal static void CreateProfileSnapshot(string destination)
        {
            var profile=Storage as IProfileReminderStore;
            if(profile==null) throw new InvalidOperationException("No active database backend.");
            profile.CreateSnapshot(destination);
        }
        internal static void RestoreProfileSnapshot(string filename)
        {
            var profile=Storage as IProfileReminderStore;
            if(profile==null) throw new InvalidOperationException("No active database backend.");
            profile.RestoreSnapshot(filename);
        }

        internal static bool CanRecoverProfile()
        {
            var profile=Storage as IProfileReminderStore;
            return profile!=null&&profile.CanRecover();
        }
        internal static void RecoverProfile(ReminderDocument document,string safetyDirectory)
        {
            var profile=Storage as IProfileReminderStore;
            if(profile==null) throw new InvalidOperationException("No active database backend.");
            profile.Recover(document,safetyDirectory);
        }
        public static ReminderDocument Load(out string warning, out bool safeToSave)
        {
            return Storage.Load(out warning, out safeToSave);
        }

        public static void Save(ReminderDocument document)
        {
            Storage.Save(document);
        }
    }

    // Whole-document transaction boundary for the current JSON backend.
    // A future indexed implementation can provide the same durable contract;
    // query capabilities will be designed separately from the UI.
    internal interface IReminderStore
    {
        ReminderDocument Load(out string warning, out bool safeToSave);
        void Save(ReminderDocument document);
    }

    internal interface IProfileReminderStore : IReminderStore
    {
        ReminderDocument ReadPersisted(out string warning,out bool safeToSave);
        string Signature();
        void CreateSnapshot(string destination);
        void RestoreSnapshot(string filename);
        bool CanRecover();
        void Recover(ReminderDocument document,string safetyDirectory);
    }

    internal sealed class JsonReminderStore : IReminderStore
    {
        private readonly string FilePath;

        internal JsonReminderStore(string path)
        {
            FilePath = Path.GetFullPath(path);
        }

        private static ReminderDocument Read(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            {
                ReminderDocument data = (ReminderDocument)new DataContractJsonSerializer(
                    typeof(ReminderDocument)).ReadObject(stream);
                if (data == null || data.Reminders == null || (data.Version != 1 && data.Version != 2) || !ReminderStore.ValidHistoryBoundary(data))
                    throw new InvalidDataException(UiLanguage.T("Повреждён список напоминаний.", "Reminder list is corrupt."));
                foreach (ReminderItem item in data.Reminders)
                {
                    if (!ReminderStore.IsValid(item) || (data.Version == 1 && (ReminderStore.IsInbox(item) || item.ScheduleEpoch != null)))
                        throw new InvalidDataException(UiLanguage.T("В файле напоминаний есть некорректная запись.", "The reminder file contains an invalid entry."));
                }
                return data;
            }
        }

        public ReminderDocument Load(out string warning, out bool safeToSave)
        {
            warning = null;
            safeToSave = true;
            if (!File.Exists(FilePath)) return new ReminderDocument();
            try { return Read(FilePath); }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                safeToSave = false;
                warning = UiLanguage.T("Не удалось прочитать reminders.json. Существующий файл не будет перезаписан.", "Could not read reminders.json. The existing file will not be overwritten.") +
                          UiLanguage.T("\nПроверь файл ", "\nCheck the file ") + FilePath + "\n\n" + error.Message;
                try
                {
                    if (File.Exists(FilePath + ".bak")) return Read(FilePath + ".bak");
                }
                catch (Exception backupError) { ConfigStore.Log(backupError); }
                return new ReminderDocument();
            }
        }

        public void Save(ReminderDocument document)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string temp = FilePath + ".tmp";
            try
            {
                using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(ReminderDocument)).WriteObject(stream, document);
                    stream.Flush(true);
                }
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak", true);
                else File.Move(temp, FilePath);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch { }
            }
        }
    }

    // Two independent bounded numeric fields; all edits stay in the editor until Save succeeds.
    [DataContract]
    public sealed class ReminderQuickTime
    {
        [DataMember(Name = "kind")] public string Kind;
        [DataMember(Name = "minutes")] public int Minutes;

        internal bool Valid
        {
            get { return Kind == "after" ? Minutes > 0 :
                (Kind == "at" || Kind == "tomorrow") && Minutes >= 0 && Minutes < 1440; }
        }

        internal string Label
        {
            get
            {
                if (Kind == "after")
                {
                    if (Minutes == 60) return UiLanguage.T("+1 час", "+1 hour");
                    return Minutes % 60 == 0 ? "+" + (Minutes / 60) + UiLanguage.T(" ч", " h") :
                        "+" + Minutes + UiLanguage.T(" мин", " min");
                }
                return (Kind == "tomorrow" ? UiLanguage.T("Завтра ", "Tomorrow ") : "") +
                    TimeSpan.FromMinutes(Minutes).ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            }
        }

        internal static List<ReminderQuickTime> Read(ReminderQuickTime[] stored)
        {
            var list = new List<ReminderQuickTime>();
            if (stored == null)
            {
                foreach (int hour in new[] { 8, 9, 12, 18, 20, 22 })
                    list.Add(new ReminderQuickTime { Kind = "at", Minutes = 60 * hour });
                foreach (int minutes in new[] { 15, 30, 60 })
                    list.Add(new ReminderQuickTime { Kind = "after", Minutes = minutes });
                list.Add(new ReminderQuickTime { Kind = "tomorrow", Minutes = 540 });
                return list;
            }
            var seen = new HashSet<string>();
            foreach (var item in stored)
                if (item != null && item.Valid && seen.Add(item.Kind + ":" + item.Minutes))
                    list.Add(item);
            return list;
        }
    }

    internal sealed class ReminderTimePicker : Grid
    {
        private readonly TextBox _hours;
        private readonly TextBox _minutes;

        private readonly MainWindow.CloudPalette _theme;

        public ReminderTimePicker(DateTime value) : this(value, new MainWindow.CloudPalette(true)) { }

        internal ReminderTimePicker(DateTime value, MainWindow.CloudPalette theme)
        {
            _theme = theme;
            Name = "ReminderTime";
            MinWidth = 138;
            MinHeight = 38;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            _hours = AddPart("ReminderHours", UiLanguage.T("Часы (00–23)", "Hours (00–23)"), value.Hour, 23, 0);
            TextBlock separator = new TextBlock { Text = ":", Foreground = theme.Text,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(separator, 1); Children.Add(separator);
            _minutes = AddPart("ReminderMinutes", UiLanguage.T("Минуты (00–59), шаг 1 минута", "Minutes (00–59), 1-minute step"), value.Minute, 59, 2);
            string pick = UiLanguage.T("Выбрать время", "Choose time");
            Button clock = theme.Button("PickClock", pick, false, true);
            clock.Name = "ReminderClock";
            clock.MinWidth = 0;
            clock.Margin = new Thickness(2, 0, 0, 0);
            clock.Padding = new Thickness(1);
            clock.ToolTip = pick;
            clock.Content = LucideIcons.Icon("clock", 16, theme.Secondary);
            clock.Click += delegate { ShowClock(clock); };
            SetColumn(clock, 3);
            Children.Add(clock);
        }

        private ListBox ClockColumn(StackPanel container, string label, int count, int selected)
        {
            var column = new StackPanel { Margin = new Thickness(3) };
            column.Children.Add(_theme.Label(label, 12, _theme.Secondary));
            var list = new ListBox { Width = 88, MaxHeight = 172, Background = _theme.Input,
                Foreground = _theme.Text, BorderBrush = _theme.Line, Margin = new Thickness(0, 4, 0, 6) };
            list.Resources[SystemColors.HighlightBrushKey] = _theme.Accent;
            list.Resources[SystemColors.HighlightTextBrushKey] = _theme.AccentText;
            System.Windows.Automation.AutomationProperties.SetName(list, label);
            for (int i = 0; i < count; i++) list.Items.Add(i.ToString("D2", CultureInfo.InvariantCulture));
            list.SelectedIndex = selected;
            list.Loaded += delegate { list.ScrollIntoView(list.SelectedItem); };
            column.Children.Add(list);
            container.Children.Add(column);
            return list;
        }

        private void ShowClock(Button anchor)
        {
            TimeSpan current;
            TryReadTime(out current);
            var body = new StackPanel();
            var columns = new StackPanel { Orientation = Orientation.Horizontal };
            body.Children.Add(columns);
            ListBox hours = ClockColumn(columns, UiLanguage.T("Часы", "Hours"), 24, current.Hours);
            ListBox minutes = ClockColumn(columns, UiLanguage.T("Минуты", "Minutes"), 60, current.Minutes);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            Button ok = _theme.Button("ClockDone", UiLanguage.T("Готово", "Done"), true);
            Button cancel = _theme.Button("ClockCancel", UiLanguage.T("Отмена", "Cancel"), false);
            actions.Children.Add(ok);
            actions.Children.Add(cancel);
            body.Children.Add(actions);
            var popup = new System.Windows.Controls.Primitives.Popup {
                PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                StaysOpen = false, AllowsTransparency = true,
                Child = new Border { Child = body, Padding = new Thickness(10), CornerRadius = new CornerRadius(8),
                    Background = _theme.Back, BorderBrush = _theme.Line, BorderThickness = new Thickness(1) } };
            KeyboardNavigation.SetTabNavigation(body, KeyboardNavigationMode.Cycle);
            Action accept = delegate
            {
                if (hours.SelectedIndex < 0 || minutes.SelectedIndex < 0) return;
                SetTime(new TimeSpan(hours.SelectedIndex, minutes.SelectedIndex, 0));
                popup.IsOpen = false;
            };
            ok.Click += delegate { accept(); };
            cancel.Click += delegate { popup.IsOpen = false; };
            body.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { e.Handled = true; popup.IsOpen = false; }
                if (e.Key == Key.Enter && !(e.OriginalSource is Button)) { e.Handled = true; accept(); }
            };
            popup.Opened += delegate { hours.Focus(); };
            popup.Closed += delegate { if (body.IsKeyboardFocusWithin) anchor.Focus(); };
            popup.IsOpen = true;
        }

        public void SetTime(TimeSpan value)
        {
            _hours.Text = value.Hours.ToString("D2", CultureInfo.InvariantCulture);
            _minutes.Text = value.Minutes.ToString("D2", CultureInfo.InvariantCulture);
        }

        private bool TryPasteClock(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            string[] parts = text.Trim().Split(':');
            int h, m;
            if (parts.Length != 2 || !TryPart(parts[0], 23, out h) || !TryPart(parts[1], 59, out m)) return false;
            SetTime(new TimeSpan(h, m, 0));
            return true;
        }

        // Fixed clock choices keep the selected date. Relative choices explicitly
        // set both date and clock, including a rollover at midnight.
        internal FrameworkElement QuickChoices(DatePicker date, Func<DateTime> now, Action dateReplaced,
            ReminderQuickTime[] stored = null)
        {
            var choices = ReminderQuickTime.Read(stored);
            StackPanel panel = new StackPanel { Name = "ReminderQuickChoices", Margin = new Thickness(0, 0, 0, 6) };
            if (choices.Count == 0) { panel.Visibility = Visibility.Collapsed; return panel; }
            panel.Children.Add(new TextBlock { Text = UiLanguage.T("Быстрый выбор времени", "Quick time"),
                Foreground = _theme.Secondary, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
            WrapPanel row = new WrapPanel();
            panel.Children.Add(row);
            int index = 0;
            foreach (ReminderQuickTime choice in choices)
            {
                // Keep the six standard clocks together even if more controls would fit.
                if (index++ == 6 && choice.Kind != "at" && choices.GetRange(0, 6).TrueForAll(x => x.Kind == "at"))
                {
                    row = new WrapPanel();
                    panel.Children.Add(row);
                }
                var selected = choice;
                string name = choice.Kind == "at" ? "QuickTime" + (choice.Minutes / 60) +
                    (choice.Minutes % 60 == 0 ? "" : "m" + (choice.Minutes % 60)) :
                    choice.Kind == "after" ? "QuickAfter" + choice.Minutes :
                    choice.Minutes == 540 ? "QuickTomorrow" : "QuickTomorrow" + choice.Minutes;
                Button button = _theme.Button(name, choice.Label, false);
                button.Name = name;
                button.MinWidth = choice.Kind == "at" ? 66 : choice.Kind == "after" ? 81 : 128;
                button.MinHeight = 28;
                button.Margin = new Thickness(0, 0, 5, 5);
                button.Padding = new Thickness(7, 3, 7, 3);
                button.BorderBrush = Brushes.Transparent;
                button.Click += delegate
                {
                    if (selected.Kind == "at") SetTime(TimeSpan.FromMinutes(selected.Minutes));
                    else
                    {
                        DateTime current = now();
                        DateTime target = selected.Kind == "after" ? current.AddMinutes(selected.Minutes) :
                            current.Date.AddDays(1).AddMinutes(selected.Minutes);
                        SetRelativeDate(date, target, dateReplaced);
                    }
                };
                row.Children.Add(button);
            }
            return panel;
        }

        private void SetRelativeDate(DatePicker date, DateTime value, Action dateReplaced)
        {
            date.SelectedDate = value.Date;
            date.Text = value.ToString("d", CultureInfo.CurrentCulture);
            SetTime(value.TimeOfDay);
            if (dateReplaced != null) dateReplaced();
        }

        private static bool TryPart(string text, int maximum, out int value)
        {
            value = 0;
            return text != null && text.Length >= 1 && text.Length <= 2 &&
                Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= maximum;
        }

        internal bool TryReadTime(out TimeSpan value)
        {
            value = TimeSpan.Zero;
            int hour, minute;
            if (!TryPart(_hours.Text, 23, out hour) || !TryPart(_minutes.Text, 59, out minute)) return false;
            value = new TimeSpan(hour, minute, 0);
            return true;
        }

        internal void SetInputError(string message)
        {
            foreach (TextBox part in new[] { _hours, _minutes })
            {
                System.Windows.Automation.AutomationProperties.SetHelpText(part, message ?? "");
                part.BorderBrush = String.IsNullOrEmpty(message) ? _theme.Line : _theme.Wrong;
            }
        }

        internal void FocusInvalidPart()
        {
            int ignored;
            TextBox target = TryPart(_hours.Text, 23, out ignored) && !TryPart(_minutes.Text, 59, out ignored)
                ? _minutes : _hours;
            target.Focus();
            target.SelectAll();
        }

        public bool TryGetTime(out TimeSpan value)
        {
            if (!TryReadTime(out value)) return false;
            SetTime(value);
            return true;
        }

        private static bool Accepts(TextBox input, string text, int maximum)
        {
            if (text == null) return false;
            string candidate = input.Text.Remove(input.SelectionStart, input.SelectionLength).Insert(input.SelectionStart, text);
            int number;
            return candidate.Length == 0 || TryPart(candidate, maximum, out number);
        }

        private static void Step(TextBox input, int maximum, int delta)
        {
            int number;
            if (!TryPart(input.Text, maximum, out number)) return;
            input.Focus();
            input.Text = Math.Max(0, Math.Min(maximum, number + delta)).ToString("D2", CultureInfo.InvariantCulture);
            input.SelectAll();
        }

        private TextBox AddPart(string name, string label, int initial, int maximum, int column)
        {
            Grid part = new Grid();
            part.ColumnDefinitions.Add(new ColumnDefinition());
            part.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            SetColumn(part, column); Children.Add(part);
            TextBox input = new TextBox { Name = name, Text = initial.ToString("D2", CultureInfo.InvariantCulture),
                MinWidth = 0, MaxLength = 2, Padding = new Thickness(3, 4, 3, 4),
                VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
                ToolTip = label + UiLanguage.T(". Стрелки и колесо изменяют поле; можно вставить ЧЧ:ММ целиком. Границы не меняют дату.", ". Use arrows or wheel; paste HH:mm to set both fields. Limits do not change the date.") };
            _theme.StyleInput(input, label);
            input.Padding = new Thickness(1, 5, 1, 5);
            part.Children.Add(input);
            Button up = Arrow("▴", UiLanguage.T("Увеличить: ", "Increase: ") + label, delegate { Step(input, maximum, 1); });
            Button down = Arrow("▾", UiLanguage.T("Уменьшить: ", "Decrease: ") + label, delegate { Step(input, maximum, -1); });
            up.Name = name + "Up"; down.Name = name + "Down";
            // Measure both buttons as one fixed pair inside the auto-sized row.
            var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            arrows.Children.Add(up);
            arrows.Children.Add(down);
            SetColumn(arrows, 1);
            part.Children.Add(arrows);
            Action update = delegate
            {
                int number; bool valid = TryPart(input.Text, maximum, out number);
                up.IsEnabled = valid && number < maximum; down.IsEnabled = valid && number > 0;
            };
            input.TextChanged += delegate { update(); };
            input.PreviewTextInput += delegate(object sender, TextCompositionEventArgs e)
            {
                if (name == "ReminderHours" && e.Text == ":")
                {
                    int hour;
                    if (TryPart(input.Text, maximum, out hour)) { _minutes.Focus(); _minutes.SelectAll(); }
                    e.Handled = true; return;
                }
                if (e.Text != null && e.Text.IndexOf(':') >= 0 && TryPasteClock(e.Text))
                { e.Handled = true; return; }
                e.Handled = !Accepts(input, e.Text, maximum);
            };
            DataObject.AddPastingHandler(input, delegate(object sender, DataObjectPastingEventArgs e)
            {
                string pasted = e.DataObject.GetDataPresent(DataFormats.UnicodeText)
                    ? e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
                if (pasted != null && pasted.IndexOf(':') >= 0)
                {
                    TryPasteClock(pasted); e.CancelCommand(); return;
                }
                if (!Accepts(input, pasted, maximum)) e.CancelCommand();
            });
            input.GotKeyboardFocus += delegate { input.SelectAll(); };
            input.LostKeyboardFocus += delegate
            {
                int number;
                if (TryPart(input.Text, maximum, out number)) input.Text = number.ToString("D2", CultureInfo.InvariantCulture);
            };
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Up && e.Key != Key.Down) return;
                Step(input, maximum, e.Key == Key.Up ? 1 : -1); e.Handled = true;
            };
            input.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                int number;
                if (!input.IsKeyboardFocused || e.Delta == 0 || !TryPart(input.Text, maximum, out number)) return;
                Step(input, maximum, e.Delta > 0 ? 1 : -1);
                e.Handled = true;
            };
            update();
            return input;
        }

        private Button Arrow(string text, string label, Action action)
        {
            Button button = new Button { Content = text, Height = 18, MinHeight = 18, MinWidth = 0, Padding = new Thickness(0),
                FontSize = 10, Focusable = false, Background = _theme.Surface, Foreground = _theme.Text,
                BorderBrush = _theme.Line, ToolTip = label, Template = FluentUi.ButtonTemplate(false, 3) };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += delegate { action(); };
            return button;
        }
    }

    // Localized presentation of a stored occurrence conflict.
    internal static class ReminderConflictText
    {
        internal static string Title(string value)
        {
            return String.IsNullOrEmpty(value)?UiLanguage.T("Напоминание","Reminder"):value;
        }

        internal static string Slot(string value)
        {
            DateTime parsed;
            return ReminderStore.TryParse(value,out parsed)
                ?parsed.ToString("dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture)
                :UiLanguage.T("срабатывание","occurrence");
        }

        internal static string Action(string state,string effective)
        {
            if(String.IsNullOrEmpty(state)) return UiLanguage.T("нет действия","no action");
            DateTime parsed;
            string at=ReminderStore.TryParse(effective,out parsed)
                ?parsed.ToString("dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture):null;
            if(state=="completed") return UiLanguage.T("выполнено","completed");
            if(state=="skipped") return UiLanguage.T("пропущено","skipped");
            if(state=="moved") return at==null?UiLanguage.T("перенесено","moved"):
                String.Format(UiLanguage.T("перенесено на {0}","moved to {0}"),at);
            return at==null?UiLanguage.T("отложено","snoozed"):
                String.Format(UiLanguage.T("отложено до {0}","snoozed until {0}"),at);
        }

        internal static string Device(string device)
        {
            if(String.IsNullOrEmpty(device)) return UiLanguage.T("неизвестно","unknown");
            return device.Length<=8?device:device.Substring(0,8)+"…";
        }

        internal static string Detected(long ticks)
        {
            if(ticks<=0) return UiLanguage.T("неизвестно","unknown");
            try
            {
                return new DateTime(ticks,DateTimeKind.Utc).ToLocalTime()
                    .ToString("dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture);
            }
            catch(ArgumentOutOfRangeException) { return UiLanguage.T("неизвестно","unknown"); }
        }

        internal static string Changed(string value)
        {
            DateTime parsed;
            return ReminderStore.TryParse(value,out parsed)
                ?parsed.ToString("dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture)
                :UiLanguage.T("время не указано","time not recorded");
        }

        internal static string OccurrenceDetail(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            return Title(row.Title) + "\n" + Slot(row.Original) + "\n" +
                UiLanguage.T("На этом ПК: ", "On this PC: ") +
                Action(row.LocalState,row.LocalEffective) + "\n" +
                UiLanguage.T("Изменено на этом ПК: ", "Changed on this PC: ") + Changed(row.LocalChanged) + "\n" +
                UiLanguage.T("В облаке: ", "In the cloud: ") +
                Action(row.RemoteState,row.RemoteEffective) + "\n" +
                UiLanguage.T("Изменено в облаке: ", "Changed in the cloud: ") + Changed(row.RemoteChanged) + "\n" +
                Common(row);
        }

        internal static string SeriesDetail(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            if (row.SeriesKind == "queued-delete" || row.SeriesKind == "queued-occurrence")
                return Title(row.Title ?? row.RecordId) + "\n" +
                    UiLanguage.T("Удаление с этого ПК приостановлено. В облаке могут быть срабатывания, которых нет на этом устройстве. ",
                        "Deletion from this PC is on hold. Other devices may have occurrence history missing here. ") +
                    (row.SeriesKind == "queued-delete" && row.SeriesRemotePayload != null
                        ? UiLanguage.T("«Принять облачный вариант» отменит местное удаление. Более ранние правки останутся в очереди синхронизации.\n",
                            "Accept cloud to cancel the local deletion. Earlier edits will stay queued for sync.\n") +
                          SeriesSchedule(row, row.SeriesRemotePayload)
                        : UiLanguage.T("Без подтверждённой версии из облака операция останется в очереди.",
                            "The operation will stay in the queue until a cloud version can be verified."));
            string local=SeriesSchedule(row,row.SeriesLocalPayload);
            string remote=SeriesSchedule(row,row.SeriesRemotePayload);
            if((row.SeriesKind??"").StartsWith("fields-",StringComparison.Ordinal))
                return UiLanguage.T("Одно и то же свойство изменено на двух устройствах. Выберите вариант. Остальные изменения сохранятся.",
                    "Both devices changed the same field. Choose a version. Other changes will be kept.")+
                    "\n"+UiLanguage.T("На этом ПК: ","On this PC: ")+local+"\n"+UiLanguage.T("В облаке: ","In the cloud: ")+remote;
            string counts=row.OpenOccurrences==0 ? "" :
                UiLanguage.T("Открытых срабатываний: ", "Open occurrences: ") + row.OpenOccurrences + ".\n";
            return Title(row.Title) + "\n" +
                (row.SeriesKind=="delete"
                    ? UiLanguage.T("Напоминание удалено на другом устройстве","The reminder was deleted on the other device")
                    : UiLanguage.T("Расписание изменено на другом устройстве","The schedule was changed on the other device")) + "\n" +
                UiLanguage.T("На этом ПК: ","On this PC: ")+local+"\n"+
                UiLanguage.T("В облаке: ","In the cloud: ")+remote+"\n"+
                counts+Common(row)+"\n"+
                (row.SeriesKind=="delete"
                    ? UiLanguage.T("При принятии удаления срабатывания будут отменены. «Оставить мой вариант» восстановит дело на всех устройствах как новое напоминание.",
                        "Accepting deletion cancels its occurrences. Keeping local restores it on all devices as a new reminder.")
                    : UiLanguage.T("При выборе облачного расписания незавершённые срабатывания вне него будут отменены. Местный вариант будет отправлен на другие устройства.",
                        "Accepting the cloud schedule cancels unfinished occurrences outside it. Keeping local sends that schedule to other devices."));
        }

        internal static string KeepLabel(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            if(row.Kind=="series"&&row.SeriesKind=="delete")
                return UiLanguage.T("Восстановить мой вариант","Restore my version");
            return UiLanguage.T("Оставить мой вариант","Keep mine");
        }

        internal static string Unavailable(string code)
        {
            if(code=="queued-delete") return UiLanguage.T("Местное удаление пока нельзя подтвердить: другие устройства могут содержать открытые срабатывания.","Local deletion cannot yet be confirmed: other devices may have open occurrences.");
            if(code=="cloud-unverified") return UiLanguage.T("Нет подтверждённого облачного варианта. Повторите обмен.","No verified cloud version. Synchronize and retry.");
            if(code=="cloud-invalid") return UiLanguage.T("Облачный вариант не удалось прочитать. Повторите обмен.","The cloud version could not be read. Synchronize and retry.");
            if(code=="series-unavailable"||code=="local-only") return UiLanguage.T("Связанное напоминание отсутствует или доступно только локально.","The related reminder is missing or local only.");
            if(code=="schedule-outdated") return UiLanguage.T("Это срабатывание не относится к текущему расписанию.","This occurrence is outside the current schedule.");
            if(code=="inbox-delete-local") return UiLanguage.T("Дело Inbox нельзя оставить только на одном устройстве при облачном удалении.","An Inbox task cannot remain local only after cloud deletion.");
            return UiLanguage.T("Местный вариант больше недоступен. Повторите обмен.","The local version is no longer available. Synchronize and retry.");
        }

        private static ReminderSyncSeries DisplaySeries(SqliteReminderStore.ReminderSyncConflictDisplay row,bool local)
        {
            string payload=local?row.SeriesLocalPayload:row.SeriesRemotePayload;
            if(payload==null) return null;
            try
            {
                // Display may contain a previously validated derived merge of
                // fields from both authors. The synthetic high envelope clock
                // is for rendering ONLY; never used by the resolver or journal.
                return ReminderSyncPayload.DecodeSeries(new ReminderSyncEnvelope {
                    Collection="reminders",RecordId=row.RecordId,DeviceId="display-only",Counter=Int64.MaxValue,
                    SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(payload),Payload=payload },true);
            }
            catch(InvalidDataException) { return null; }
            catch(System.Xml.XmlException) { return null; }
            catch(SerializationException) { return null; }
        }

        internal sealed class ChoiceField
        {
            internal string Label,Local,Cloud;
            internal ChoiceField(string label,string local,string cloud) { Label=label; Local=local; Cloud=cloud; }
        }
        private static string SeriesRepeat(ReminderSyncSeries value)
        {
            if(value.IsInbox) return UiLanguage.T("Без срока","No due date");
            string repeat=RepeatText(value.Repeat);
            if(value.Repeat=="hourly") repeat=String.Format(UiLanguage.T("Каждые {0} ч","Every {0} h"),value.HourInterval??1);
            if(value.Repeat=="monthly"&&value.RepeatDay.HasValue)
                repeat=String.Format(UiLanguage.T("Ежемесячно, {0} числа","Monthly, day {0}"),value.RepeatDay.Value);
            if(value.Repeat=="yearly"&&value.RepeatDay.HasValue&&value.RepeatMonth.HasValue)
                repeat=String.Format(UiLanguage.T("Ежегодно, {0:00}.{1:00}","Yearly, {0:00}.{1:00}"),value.RepeatDay.Value,value.RepeatMonth.Value);
            if(value.Repeat=="weekdays") repeat=UiLanguage.T("По будням","Weekdays");
            if(value.Repeat=="weekends") repeat=UiLanguage.T("По выходным","Weekends");
            if(value.Repeat=="custom_weekdays"&&value.RepeatWeekdays.HasValue)
            {
                string[] names=UiLanguage.T("Пн,Вт,Ср,Чт,Пт,Сб,Вс","Mon,Tue,Wed,Thu,Fri,Sat,Sun").Split(',');
                var days=new List<string>();
                for(int i=0;i<7;i++) if((value.RepeatWeekdays.Value&(1<<i))!=0) days.Add(names[i]);
                repeat=String.Join(", ",days);
            }
            return repeat;
        }
        private static string Quiet(ReminderSyncSeries value)
        {
            return value.QuietStartHour.HasValue&&value.QuietEndHour.HasValue
                ? value.QuietStartHour.Value.ToString("00")+":00–"+value.QuietEndHour.Value.ToString("00")+":00"
                : UiLanguage.T("Выключены","Off");
        }
        internal static IList<ChoiceField> ChoiceFields(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            var fields=new List<ChoiceField>();
            Action<string,string,string> add=delegate(string label,string local,string cloud)
            { if(!String.Equals(local,cloud,StringComparison.Ordinal)) fields.Add(new ChoiceField(label,local,cloud)); };
            if(row.Kind!="series"||row.SeriesKind=="queued-occurrence")
            {
                string localAction=row.SeriesKind=="queued-occurrence"?UiLanguage.T("Удалено","Deleted"):Action(row.LocalState,row.LocalEffective);
                string cloudAction=row.RemoteState==null&&!String.IsNullOrEmpty(row.RemoteObject)&&row.RemoteChoiceUnavailable==null
                    ?UiLanguage.T("Удалено","Deleted"):Action(row.RemoteState,row.RemoteEffective);
                add(UiLanguage.T("Действие","Action"),localAction,cloudAction);
                if(fields.Count==0&&row.LocalEffective!=row.RemoteEffective)
                    add(UiLanguage.T("Срок срабатывания","Occurrence due"),row.LocalEffective==null?"—":Slot(row.LocalEffective),
                        row.RemoteEffective==null?"—":Slot(row.RemoteEffective));
                if(fields.Count==0) fields.Add(new ChoiceField(UiLanguage.T("Состояние","State"),
                    localAction,cloudAction));
                return fields;
            }
            var a=DisplaySeries(row,true); var b=DisplaySeries(row,false);
            if(a==null||b==null)
            {
                string missing=UiLanguage.T("Недоступно","Unavailable");
                string deleted=UiLanguage.T("Удалено","Deleted");
                string current=UiLanguage.T("Сохранить напоминание","Keep reminder");
                fields.Add(new ChoiceField(UiLanguage.T("Состояние","State"),
                    a!=null?current:row.SeriesLocalPayload==null?deleted:missing,
                    b!=null?current:row.SeriesRemotePayload==null?deleted:missing));
                if(a!=null||b!=null) fields.Add(new ChoiceField(UiLanguage.T("Срок","Due"),
                    a==null?"—":a.IsInbox?UiLanguage.T("Без срока","No due date"):Slot(a.DueLocal),
                    b==null?"—":b.IsInbox?UiLanguage.T("Без срока","No due date"):Slot(b.DueLocal)));
                return fields;
            }
            int mask=15;
            if((row.SeriesKind??"").StartsWith("fields-",StringComparison.Ordinal))
                if(!Int32.TryParse(row.SeriesKind.Substring(7),out mask)) mask=15;
            if((mask&1)!=0) add(UiLanguage.T("Название","Title"),Title(a.Title),Title(b.Title));
            if((mask&2)!=0)
            {
                add(UiLanguage.T("Тип","Type"),a.IsInbox?"Inbox":UiLanguage.T("Напоминание","Reminder"),b.IsInbox?"Inbox":UiLanguage.T("Напоминание","Reminder"));
                add(UiLanguage.T("Срок","Due"),a.IsInbox?UiLanguage.T("Без срока","No due date"):Slot(a.DueLocal),
                    b.IsInbox?UiLanguage.T("Без срока","No due date"):Slot(b.DueLocal));
                add(UiLanguage.T("Повторение","Repeat"),SeriesRepeat(a),SeriesRepeat(b));
                add(UiLanguage.T("Тихие часы","Quiet hours"),Quiet(a),Quiet(b));
            }
            if((mask&4)!=0) add(UiLanguage.T("Активность","Activity"),a.Active?UiLanguage.T("Включено","Enabled"):UiLanguage.T("Выключено","Disabled"),
                b.Active?UiLanguage.T("Включено","Enabled"):UiLanguage.T("Выключено","Disabled"));
            if(fields.Count==0) fields.Add(new ChoiceField(UiLanguage.T("Видимые параметры","Visible settings"),
                UiLanguage.T("Совпадают","Match"),UiLanguage.T("Совпадают","Match")));
            return fields;
        }
        internal static string Explanation(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            if(row.Kind=="diagnostic")
            {
                string reason;
                switch(row.DiagnosticReason)
                {
                    case "unreadable": reason=UiLanguage.T("Не удалось прочитать действие из облака.","The cloud action could not be decoded."); break;
                    case "missing-schedule": reason=UiLanguage.T("Нет подтверждённого актуального расписания для этого срабатывания.","No verified current schedule is available for this occurrence."); break;
                    case "pending": reason=UiLanguage.T("Есть локальное изменение, которое ещё не подтверждено облаком.","A local edit has not yet been confirmed by the cloud."); break;
                    case "restore-review": reason=UiLanguage.T("Восстановленное напоминание ожидает проверки.","The restored reminder is awaiting verification."); break;
                    case "cannot-apply": reason=UiLanguage.T("Действие нельзя безопасно применить к текущему расписанию.","The action cannot safely be applied to the current schedule."); break;
                    default: reason=UiLanguage.T("Не хватает подтверждения происхождения старого действия, чтобы безопасно выбрать вариант.","There is not enough proof of the old action to safely choose a version."); break;
                }
                return reason+" "+UiLanguage.T("Данные сохранены, остальные записи продолжают обмен. Сначала выполните обмен на устройстве, где это действие или расписание уже было принято, затем повторите проверку здесь. Если появятся подтверждённые варианты, их можно будет выбрать.",
                    "Data is retained; other records keep syncing. First sync the device that already accepted this action or schedule, then retry here. If verified versions become available, you can choose between them.");
            }
            if(row.HistoricalVariants!=null&&row.HistoricalVariants.Count==1&&row.LocalCounter==0)
                return UiLanguage.T("Старое срабатывание больше не входит в расписание. Известно одно закрытое состояние. Подтвердите его; текущее расписание не изменится.","This old occurrence no longer belongs to the schedule. One closed state is known. Confirm it; the current schedule will not change.");
            if(row.HistoricalVariants!=null)
                return UiLanguage.T("Старое срабатывание больше не входит в расписание, но в облаке остались разные варианты. Выберите, какой сохранить. Текущее расписание не изменится. Выбранный открытый вариант станет отдельным делом; остальные старые варианты будут закрыты.",
                    "This old occurrence no longer belongs to the schedule, but different versions remain in the cloud. Choose which one to keep. The current schedule will not change. An open version becomes a separate reminder; the other old versions will be closed.");
            if(row.Kind!="series"||row.SeriesKind=="queued-occurrence") return row.OutdatedSlot
                ? UiLanguage.T("Срабатывание больше не входит в расписание. Выбранный открытый вариант будет сохранён отдельным делом; старое срабатывание закроется. Завершённый вариант останется закрытым.","This occurrence no longer belongs to the schedule. Choosing an open version saves it as a separate reminder and closes the old slot. A closed version stays closed.")
                : UiLanguage.T("Одно срабатывание изменено на двух устройствах. Выбранный вариант поступит на все устройства.","The same occurrence changed on two devices. The chosen version will sync to all devices.");
            if(row.SeriesKind=="queued-delete"||row.SeriesKind=="queued-occurrence")
                return UiLanguage.T("Удаление приостановлено. Местный вариант подтвердит удаление; облачный сохранит выбранное напоминание, если его версия подтверждена.","Deletion is on hold. The local version confirms deletion; the cloud version retains the verified reminder.");
            if(row.SeriesKind=="delete") return UiLanguage.T("Напоминание удалено в облаке. Местный вариант будет восстановлен как новое напоминание на всех устройствах; старые уведомления не повторятся. Облачный вариант подтвердит удаление.","The reminder was deleted in the cloud. The local version will be restored as a new reminder on all devices, without replaying old notifications. Choosing cloud confirms deletion.");
            if((row.SeriesKind??"").StartsWith("fields-",StringComparison.Ordinal)) return UiLanguage.T("Одно и то же свойство изменено на двух устройствах. Остальные изменения сохранятся. При выборе расписания несовместимые открытые срабатывания будут отменены.","Both devices changed the same property. Other changes are retained. Choosing a schedule cancels incompatible open occurrences.");
            return UiLanguage.T("Расписание изменено на другом устройстве. Выбранный вариант отменит открытые срабатывания вне выбранного расписания; остальные сохранятся.","The schedule was changed on another device. The chosen version cancels open occurrences outside the chosen schedule; others are retained.");
        }
        internal static string TechnicalDetails(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            return UiLanguage.T("На этом устройстве: ","On this device: ")+(row.LocalDevice??Device(null))+" · "+row.LocalCounter+"\n"+
                UiLanguage.T("Другое устройство: ","Other device: ")+(row.Device??Device(null))+" · "+row.RemoteCounter+"\n"+
                UiLanguage.T("Обнаружено: ","Detected: ")+Detected(row.Detected)+"\n"+
                (row.Kind=="series"?"":UiLanguage.T("Изменено здесь: ","Changed here: ")+Changed(row.LocalChanged)+"\n"+
                    UiLanguage.T("Изменено в облаке: ","Changed in cloud: ")+Changed(row.RemoteChanged));
        }

        private static string Common(SqliteReminderStore.ReminderSyncConflictDisplay row)
        {
            return UiLanguage.T("Другое устройство: ","Other device: ")+Device(row.Device)+"\n"+
                UiLanguage.T("Обнаружено: ","Detected: ")+Detected(row.Detected);
        }

        private static string SeriesSchedule(SqliteReminderStore.ReminderSyncConflictDisplay row,string payload)
        {
            if(payload==null) return UiLanguage.T("удалено","deleted");
            try
            {
                var series=ReminderSyncPayload.DecodeSeries(new ReminderSyncEnvelope {
                    Collection="reminders",RecordId=row.RecordId,DeviceId="display",Counter=1,
                    SchemaVersion=1,Payload=payload });
                DateTime due;
                string when=ReminderStore.TryParse(series.DueLocal,out due)
                    ?due.ToString("dd.MM.yyyy HH:mm",CultureInfo.InvariantCulture)
                    :series.DueLocal;
                if((row.SeriesKind??"").StartsWith("fields-",StringComparison.Ordinal))
                    return Title(series.Title)+" · "+when+" · "+RepeatText(series.Repeat)+" · "+
                        (series.Active?UiLanguage.T("включено","enabled"):UiLanguage.T("выключено","disabled"));
                return UiLanguage.T("расписание ","schedule ")+when+", "+RepeatText(series.Repeat);
            }
            catch(InvalidDataException) { return UiLanguage.T("расписание недоступно","schedule unavailable"); }
            catch(System.Xml.XmlException) { return UiLanguage.T("расписание недоступно","schedule unavailable"); }
        }

        private static string RepeatText(string repeat)
        {
            if(repeat=="daily") return UiLanguage.T("ежедневно","daily");
            if(repeat=="weekly") return UiLanguage.T("еженедельно","weekly");
            if(repeat=="monthly") return UiLanguage.T("ежемесячно","monthly");
            if(repeat=="yearly") return UiLanguage.T("ежегодно","yearly");
            if(repeat=="hourly") return UiLanguage.T("каждый час","hourly");
            if(repeat=="custom_weekdays") return UiLanguage.T("по дням недели","selected weekdays");
            return UiLanguage.T("один раз","once");
        }
    }

    public sealed partial class MainWindow
    {
        private ReminderDocument _reminderDocument;
        private bool _remindersCanSave;
        private DispatcherTimer _remindersTimer;
        private Window _remindersWindow;
        private StackPanel _remindersList;
        private Border _remindersChip;
        private TextBlock _remindersChipText;
        private Window _reminderAlertWindow;
        private readonly List<string> _pendingReminderNames = new List<string>();
        // Names are presentation only; IDs prevent collisions between identically named reminders.
        private readonly List<string> _pendingReminderIds = new List<string>();
        private readonly HashSet<string> _openReminderAlertIds = new HashSet<string>(StringComparer.Ordinal);
        // Closing the shared window defers unfinished notifications until the next
        // AppShelf launch, without writing acknowledgements to reminders.json.
        private readonly HashSet<string> _dismissedReminderAlertIds =
            new HashSet<string>(StringComparer.Ordinal);
        private Action _refreshOpenReminderAlert;
        private bool _retryReminderAlertRefresh;
        private bool _checkingDueReminders;
        private bool _dueReminderSaveFailed;
        private bool _remindersShuttingDown;
        private enum ReminderView { Active, Today, Week, Inbox }
        private ReminderView _reminderView;
        // "Active" is the existing list of open records, including disabled ones.
        // Its filters are local to this window and never change the reminder document.
        private enum ReminderListFilter { All, Disabled }
        private ReminderListFilter _reminderListFilter;
        private TextBox _reminderSearch;
        private TextBox _inboxInput;
        private Button _inboxTab, _inboxAdd, _inboxReadiness;
        private FrameworkElement _inboxQuick;
        private TextBlock _inboxPlaceholder, _inboxError;
        private Action _arrangeReminderToolbar;
        private bool _reminderListDark = true;
        private bool _reminderDisabledExpanded = true;
        private double _reminderListOffset;
        private Action<int, int> _updateReminderCounts;
        private DateTime _reminderListDay, _reminderListNext;
        private Button _reminderDisabledGroup;
        private readonly Dictionary<string, ReminderListRow> _reminderRows =
            new Dictionary<string, ReminderListRow>(StringComparer.Ordinal);
        private DateTime _planToday;
        private DateTime? _planWeek;
        private bool _planGrid;
        // Presentation-only state: one calendar date, not a reminder/series ID.
        // Keep the choice through re-renders, including temporarily empty days.
        private readonly HashSet<DateTime> _collapsedWeekDays = new HashSet<DateTime>();
        private DateTime? _gridDetail;
        private DateTime? _scrollToWeekDay;
        private DateTime _widgetPlanDate;
        private Action _openReminderToday;
        private readonly Dictionary<string, bool> _planExpansion = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _planLimits = new Dictionary<string, int>(StringComparer.Ordinal);
        private ScrollViewer _reminderScroll;
        private DockPanel _weekNavigation;
        private Grid _reminderContent;
        private ScrollViewer _weekRailHost;
        private StackPanel _weekRail, _weekDayHeader;
        private Window _reminderSyncWindow;
        private TextBlock _reminderSyncStatus;
        private TextBlock _reminderSyncHealthText;
        private TextBlock _reminderSyncErrors;
        private TextBlock _reminderSyncConflicts;
        private Button _reminderSyncResolve;
        private IList<SqliteReminderStore.ReminderSyncConflictDisplay> _reminderSyncConflictRows =
            new List<SqliteReminderStore.ReminderSyncConflictDisplay>();
        private StackPanel _exchangeHistory;

        private void RefreshSyncHealth() { RenderSyncHealth(-1); }

        private void RenderSyncHealth(int livePending)
        {
            if (_reminderSyncHealthText == null) return;
            var state = ReminderSyncHealth.Read();
            long cloud = Math.Max(state.LastCloudUtc, state.LastSuccessUtc);
            var latest = state.Operations != null && state.Operations.Length > 0 ? state.Operations[0] : null;
            string kind = cloud == 0 ? "" : state.LastCloudPartial ?
                UiLanguage.T(" (частичный)", " (partial)") : UiLanguage.T(" (полный)", " (complete)");
            _reminderSyncHealthText.Text = UiLanguage.T("Последний успешный обмен с облаком", "Last successful cloud exchange") +
                kind + " · " + ReminderSyncHealth.Time(cloud);
            bool running = latest != null && ReminderSyncHealth.IsRunning(latest.Id);
            if (latest != null)
            {
                bool stale = latest.Outcome == ReminderSyncOutcome.Running && !running;
                _reminderSyncStatus.Text = stale ? UiLanguage.T("Обмен прерван", "Exchange interrupted") : latest.CurrentSummary(livePending);
                if (state.LastFailed && latest.Outcome == ReminderSyncOutcome.Failed)
                    _reminderSyncStatus.Text += " · " + latest.PhaseLabel() + " · " + state.LastError;
                int pending = livePending < 0 ? latest.Pending : livePending;
                if (pending > 0) _reminderSyncStatus.Text += UiLanguage.T(" · В очереди ", " · Pending ") + pending;
                _reminderSyncStatus.Foreground = state.LastFailed || stale ? new SolidColorBrush(Color.FromRgb(255, 174, 166)) :
                    state.Incomplete ? new SolidColorBrush(Color.FromRgb(255, 204, 131)) : WhiteBrush;
            }
            else if (state.LastFailed) _reminderSyncStatus.Text = UiLanguage.T("Синхронизация не выполнена", "Sync failed");
            else if (livePending > 0) _reminderSyncStatus.Text = UiLanguage.T("Ожидается отправка изменений · ", "Changes awaiting upload · ") + livePending;
            else if (state.Incomplete) _reminderSyncStatus.Text = UiLanguage.T("Обмен завершён частично", "Partial exchange");
            else _reminderSyncStatus.Text = "";
            string attempt = running ? UiLanguage.T("Начало текущей попытки", "Current attempt started") :
                UiLanguage.T("Последняя завершённая попытка", "Last finished attempt");
            _reminderSyncErrors.Text = attempt + " · " + ReminderSyncHealth.Time(running ? latest.Started : state.LastAttemptUtc) +
                "\n" + UiLanguage.T("Последний полный обмен · ", "Last complete exchange · ") + ReminderSyncHealth.Time(state.LastSuccessUtc) +
                "\n" + UiLanguage.T("Последняя ошибка · ", "Last failure · ") + ReminderSyncHealth.Time(state.LastErrorUtc) +
                (state.LastErrorUtc == 0 ? "" : " · " + state.LastError);
            if (_exchangeHistory == null) return;
            var expanded = new HashSet<Guid>();
            foreach (UIElement element in _exchangeHistory.Children)
            {
                var row = element as Expander;
                if (row != null && row.IsExpanded && row.Tag is Guid) expanded.Add((Guid)row.Tag);
            }
            _exchangeHistory.Children.Clear();
            if (state.Operations == null || state.Operations.Length == 0)
                _exchangeHistory.Children.Add(SyncCaption(UiLanguage.T("Операций пока нет", "No exchanges yet")));
            else foreach (var item in state.Operations)
            {
                if (item == null) continue;
                _exchangeHistory.Children.Add(ExchangeRow(item, expanded.Contains(item.Id)));
            }
            if (state.Errors != null && state.Errors.Length > 0)
                _exchangeHistory.Children.Add(SettingsDisclosure(UiLanguage.T("История ошибок", "Error history"),
                    SyncCaption(String.Join("\n", state.Errors)), false));
        }

        private static Expander ExchangeRow(ReminderExchange item, bool expanded)
        {
            var body = new StackPanel { Margin = new Thickness(10, 4, 10, 7) };
            string span = ReminderSyncHealth.Time(item.Started) + (item.Ended == 0 ? "" :
                " → " + ReminderSyncHealth.Time(item.Ended) + " · " + item.Duration + UiLanguage.T(" мс", " ms"));
            body.Children.Add(SyncCaption(span));
            body.Children.Add(SyncCaption(item.SourceLabel() + " · " + item.PhaseLabel() + " · ID " +
                item.Id.ToString("N").Substring(0, 8)));
            if (item.Outcome == ReminderSyncOutcome.Failed) body.Children.Add(SyncCaption(item.Failure()));
            var counts = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Rows = 2 };
            string[] labels = { UiLanguage.T("Объектов", "Found"), UiLanguage.T("Скачано", "Downloaded"),
                UiLanguage.T("Из кеша", "Cached"), UiLanguage.T("Запросов", "Requests"),
                UiLanguage.T("Применено", "Applied"), UiLanguage.T("Отправлено", "Uploaded"),
                UiLanguage.T("В очереди", "Pending"), UiLanguage.T("Конфликты", "Conflicts") };
            int[] values = { item.Found, item.Downloaded, item.Cached, item.Requests,
                item.Applied, item.Uploaded, item.Pending, item.Conflicts };
            for (int i = 0; i < labels.Length; i++)
            {
                var col = new StackPanel { Margin = new Thickness(0, 3, 5, 0) };
                col.Children.Add(Text(values[i] < 0 ? "—" : values[i].ToString(), 15, WhiteBrush));
                col.Children.Add(SyncCaption(labels[i]));
                counts.Children.Add(col);
            }
            body.Children.Add(counts);
            if (item.Skipped > 0) body.Children.Add(SyncCaption(UiLanguage.T("Не сопоставлено · ", "Unmatched · ") + item.Skipped));
            string outcome = item.Outcome == ReminderSyncOutcome.Running && !ReminderSyncHealth.IsRunning(item.Id)
                ? UiLanguage.T("Обмен прерван", "Exchange interrupted") : item.Summary();
            var row = SettingsDisclosure(ReminderSyncHealth.Time(item.Ended == 0 ? item.Started : item.Ended) +
                " · " + outcome, body, expanded);
            row.Tag = item.Id;
            row.Foreground = item.Outcome == ReminderSyncOutcome.Failed ? new SolidColorBrush(Color.FromRgb(255, 174, 166)) :
                item.Outcome == ReminderSyncOutcome.Complete ? WhiteBrush : new SolidColorBrush(Color.FromRgb(255, 204, 131));
            return row;
        }
        private DispatcherTimer _reminderSyncTimer;
        private DispatcherTimer _reminderSyncInitialTimer;
        private DispatcherTimer _reminderSyncDebounce;
        private readonly ReminderExchangeSchedule _exchangeSchedule = new ReminderExchangeSchedule();
        private ReminderSyncTrigger _queuedExchange;

        private void QueueReminderSync() { ScheduleReminderExchange(ReminderSyncTrigger.Local); }

        private void ScheduleReminderExchange(ReminderSyncTrigger reason)
        {
            if (_remindersShuttingDown || _reminderSyncDebounce == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { ScheduleReminderExchange(reason); }));
                return;
            }
            if (reason == ReminderSyncTrigger.Local && _reminderSyncStatus != null && _reminderSyncStatus.IsVisible)
                Dispatcher.BeginInvoke(new Action(RefreshReminderConflicts));
            if (reason == ReminderSyncTrigger.Network || reason == ReminderSyncTrigger.Enable)
                _exchangeSchedule.ResetFailure();
            // Do not displace an edit by a less specific signal. Never postpone a
            // scheduled transfer indefinitely during continuous local editing.
            if (_reminderSyncDebounce.IsEnabled &&
                _queuedExchange == ReminderSyncTrigger.Local && reason == ReminderSyncTrigger.Activate) return;
            if (_reminderSyncDebounce.IsEnabled && reason == ReminderSyncTrigger.Local &&
                _queuedExchange == reason) return;
            if (_queuedExchange != ReminderSyncTrigger.Local || !_reminderSyncDebounce.IsEnabled)
                _queuedExchange = reason;
            _reminderSyncDebounce.Stop();
            _reminderSyncDebounce.Interval = TimeSpan.FromMilliseconds(Math.Max(5000, _exchangeSchedule.Remaining()));
            _reminderSyncDebounce.Start();
        }

        private void ReminderSyncNetworkChanged(object sender, System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
        {
            if (e.IsAvailable) ScheduleReminderExchange(ReminderSyncTrigger.Network);
        }

        private void ReminderSyncPowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) ScheduleReminderExchange(ReminderSyncTrigger.Resume);
        }
        // 1 = exclusive profile/transition/explicit conflict operation; 2 = ordinary
        // exchange. Network I/O must not prevent unrelated local occurrence actions.
        private const int ReminderExchangeLocalWritesAllowed = 2;
        private int _reminderSyncBusy;

        private void InitializeReminders()
        {
            string warning;
            _reminderDocument = ReminderStore.Load(out warning, out _remindersCanSave);
            if (!String.IsNullOrEmpty(warning))
            {
                string display = warning;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    MessageBox.Show(this, display, UiLanguage.T("AppShelf — напоминания", "AppShelf — Reminders"), MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }));
            }
        }

        private void CreateRemindersChip()
        {
            _remindersChipText = Text("", 12, WhiteBrush);
            _remindersChip = FluentUi.Chip(_remindersChipText, AccentBrush, true);
            UpdateReminderChip();
        }

        private void StartReminderTimer()
        {
            _remindersTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _remindersTimer.Tick += delegate { ProcessReminderTick(); };
            _remindersTimer.Start();
            StartReminderSyncTimer();
            ProcessReminderTick();
        }

        private long _lastPlanMinute = -1;
        private void ProcessReminderTick()
        {
            if (_reminderDocument == null || _checkingDueReminders) return;
            DateTime now = DateTime.Now;
            long minute = now.Ticks / TimeSpan.TicksPerMinute;
            if (_lastPlanMinute != minute)
            {
                _lastPlanMinute = minute;
                UpdateReminderChipAt(now);
                RefreshReminderWidget();
                if (_remindersList != null && (_reminderView == ReminderView.Today || _reminderView == ReminderView.Week)) RenderReminderList();
                RefreshOpenAlerts(false);
            }
            else if (_retryReminderAlertRefresh) RefreshOpenAlerts(false);
            if (!_remindersCanSave) return;
            // Reconcile before either delivering or replaying notifications.
            // A failed/partial transaction must not advance the live schedule.
            if (!ReconcileReminderHistory(now)) return;
            CheckDueReminders();
            RecoverUnacknowledgedReminders();
            // Even a day without a delivery or a history write changes the visible plan.
            if (_remindersList != null && _planToday != now.Date &&
                (_reminderView == ReminderView.Today || _reminderView == ReminderView.Week))
                UpdateReminderList();
            if (_remindersList != null && _reminderView == ReminderView.Active &&
                (_reminderListDay != now.Date || now >= _reminderListNext))
                RenderReminderList();
            if (_widgetPlanDate != now.Date) RefreshReminderWidget();
            // A date boundary or the passage of the next slot can change the
            // footer even if today's persistent snapshot did not need a write.
            UpdateReminderChipIfNeeded(now);
        }

        private ReminderDocument _historyReconciledDocument;
        private DateTime _historyReconciledDate = DateTime.MinValue;

        private bool ReconcileReminderHistory(DateTime now)
        {
            if (!_remindersCanSave || _reminderDocument == null || _checkingDueReminders) return false;
            if (Object.ReferenceEquals(_historyReconciledDocument, _reminderDocument) &&
                _historyReconciledDate == now.Date) return true;
            _checkingDueReminders = true;
            try
            {
                ReminderDocument pending;
                bool caughtUp;
                bool changed = ReminderStore.PrepareHistoryRollover(_reminderDocument, now, 4096, out pending, out caughtUp);
                if (changed)
                {
                    if (!TrySaveDueReminderDocument(pending)) return false;
                    if (pending.Reminders.Count != _reminderDocument.Reminders.Count)
                    {
                        var retained = new HashSet<string>(pending.Reminders.ConvertAll(row => row.Id), StringComparer.Ordinal);
                        _reminderDocument.Reminders.RemoveAll(delegate(ReminderItem row)
                        {
                            if (retained.Contains(row.Id)) return false;
                            _dismissedReminderAlertIds.Remove(row.Id);
                            return true;
                        });
                    }
                    for (int i = 0; i < pending.Reminders.Count; i++)
                    {
                        ReminderItem current = _reminderDocument.Reminders[i];
                        if (Object.ReferenceEquals(current, pending.Reminders[i])) continue;
                        current.ApplyFrom(pending.Reminders[i]);
                        if (ReminderStore.IsTaskClosed(current)) _dismissedReminderAlertIds.Remove(current.Id);
                    }
                    _reminderDocument.HistoryStartedLocal = pending.HistoryStartedLocal;
                    RefreshReminderViewsAfterMutation();
                }
                if (caughtUp)
                {
                    _historyReconciledDocument = _reminderDocument;
                    _historyReconciledDate = now.Date;
                }
                return caughtUp;
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                return false;
            }
            finally { _checkingDueReminders = false; }
        }

        private void StopReminders()
        {
            _remindersShuttingDown = true;
            if (_remindersTimer != null) _remindersTimer.Stop();
            if (_reminderSyncTimer != null) _reminderSyncTimer.Stop();
            if (_reminderSyncInitialTimer != null) _reminderSyncInitialTimer.Stop();
            if (_reminderSyncDebounce != null) _reminderSyncDebounce.Stop();
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= ReminderSyncNetworkChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= ReminderSyncPowerChanged;
            if (_remindersWindow != null) _remindersWindow.Close();
            if (_reminderAlertWindow != null) _reminderAlertWindow.Close();
        }

        private bool CanEditScheduledReminder()
        {
            if (!_remindersCanSave) return false;
            if (!ReminderStore.SupportsFirstMerge) return true;
            try { return ReminderStore.WithSyncWriter(store => store.CanEditReminder()); }
            catch (Exception error) { ConfigStore.Log(new IOException(SafeReminderSyncError(error))); return false; }
        }

        private bool SaveReminders(ReminderDocument pending)
        {
            if (!_remindersCanSave)
            {
                MessageBox.Show(this, UiLanguage.T("Сохранение напоминаний заблокировано из-за ошибки хранилища.", "Saving reminders is disabled due to a storage error."),
                    "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!CanEditScheduledReminder())
            {
                MessageBox.Show(this, UiLanguage.T("Изменения временно приостановлены. Завершите подготовку Inbox или отмените готовность.",
                    "Changes are temporarily paused. Finish Inbox preparation or withdraw readiness."),
                    "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            try
            {
                // Callers apply pending changes to live objects only after this succeeds.
                ReminderStore.Save(pending);
                QueueReminderSync();
                return true;
            }
            catch (Exception error)
            {
                ReportReminderSaveError(error);
                return false;
            }
        }

        private void ReportReminderSaveError(Exception error)
        {
            ConfigStore.Log(error);
            MessageBox.Show(this, UiLanguage.T("Не удалось сохранить напоминания:\n", "Could not save reminders:\n") + error.Message,
                "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private sealed class ReminderChipSummary
        {
            internal DateTime Day;
            internal int Remaining, Overdue;
            internal DateTime? NextAt;
            internal string NextTitle;
            internal string Tally
            {
                get { return Remaining == 0 ? UiLanguage.T("Нет дел на сегодня", "No tasks today") :
                    UiLanguage.T("Осталось: ", "Remaining: ") + Remaining; }
            }
            internal string Upcoming
            {
                get
                {
                    return NextAt.Value.ToString("HH:mm", CultureInfo.InvariantCulture) + " · " + NextTitle;
                }
            }
            internal string OverdueCaption
            {
                get { return UiLanguage.T("Просрочено: ", "Overdue: ") + Overdue; }
            }
            internal string Description
            {
                get
                {
                    return UiLanguage.T("Сегодня. ", "Today. ") + Tally +
                        (NextAt.HasValue ? ". " + UiLanguage.T("Ближайшее: ", "Next: ") + Upcoming : "") +
                        (Overdue > 0 ? ". " + OverdueCaption : "");
                }
            }
        }

        // Shared projection for the Today chip and taskbar badge, independent of
        // whether the footer chip is currently present in the display mode.
        private ReminderChipSummary _reminderChipSummary;

        private void UpdateReminderChip() { UpdateReminderChipAt(DateTime.Now); }

        private void UpdateReminderChipIfNeeded(DateTime now)
        {
            ReminderChipSummary previous = _reminderChipSummary;
            if (previous == null || previous.Day != now.Date ||
                (previous.NextAt.HasValue && previous.NextAt.Value <= now))
                UpdateReminderChipAt(now);
        }

        private void UpdateReminderChipAt(DateTime now)
        {
            if (_reminderDocument == null) return;
            ReminderPlan plan = BuildReminderPlan(_reminderDocument, now.Date, null);
            var summary = new ReminderChipSummary { Day = now.Date, Overdue = plan.Overdue.Count, Remaining = plan.Overdue.Count };
            foreach (PlanSlot slot in plan.Days[0].Slots)
            {
                if (slot.Skipped || slot.Overdue) continue;
                summary.Remaining++;
                if (slot.Due <= now) summary.Overdue++;
                // Today's plan is already ordered by due time and stable ID.
                if (!summary.NextAt.HasValue && slot.Due > now)
                {
                    summary.NextAt = slot.Due;
                    summary.NextTitle = slot.Expected.Title;
                }
            }
            _reminderChipSummary = summary;
            RefreshReminderOverdueBadge(summary.Overdue);
            if (_remindersChipText == null) return;
            _remindersChipText.Text = UiLanguage.T("Дел: ", "Tasks: ") + summary.Remaining;
            _remindersChipText.ToolTip = summary.Description;
            _remindersChipText.Tag = summary;
        }

        private void AttachReminderChipDetails(Button button)
        {
            var surface = Background as SolidColorBrush;
            bool light = surface != null &&
                (surface.Color.R * 2126 + surface.Color.G * 7152 + surface.Color.B * 722) > 1270000;
            bool contrast = SystemParameters.HighContrast;
            Brush foreground = contrast ? SystemColors.WindowTextBrush : light ? FluentUi.Brush("#192B43") : WhiteBrush;
            Brush muted = contrast ? foreground : light ? FluentUi.Brush("#4E6079") : MutedBrush;
            Brush overdue = contrast ? foreground : light ? FluentUi.Brush("#8D343B") : FluentUi.Brush("#EBA5A7");

            var contents = new StackPanel { Width = 280 };
            contents.DataContextChanged += delegate(object sender, DependencyPropertyChangedEventArgs e)
            {
                contents.Children.Clear();
                ReminderChipSummary summary = e.NewValue as ReminderChipSummary;
                if (summary == null) return;
                var today = Text(UiLanguage.T("Сегодня", "Today"), 13, foreground);
                today.FontWeight = FontWeights.SemiBold;
                contents.Children.Add(today);
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                row.Children.Add(Text(summary.Tally, 12, muted));
                contents.Children.Add(row);
                if (summary.NextAt.HasValue)
                {
                    var upcoming = Text(summary.Upcoming, 12, foreground);
                    upcoming.TextWrapping = TextWrapping.Wrap;
                    upcoming.Margin = new Thickness(0, 9, 0, 0);
                    contents.Children.Add(upcoming);
                }
                if (summary.Overdue > 0)
                {
                    var past = Text(summary.OverdueCaption, 12, overdue);
                    past.Margin = new Thickness(0, 7, 0, 0);
                    contents.Children.Add(past);
                }
            };
            contents.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding("Tag") {
                Source = _remindersChipText, Mode = System.Windows.Data.BindingMode.OneWay
            });

            button.ToolTip = new ToolTip {
                Content = contents, Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
                Padding = new Thickness(10, 8, 10, 8),
                Background = contrast ? SystemColors.WindowBrush : light ? FluentUi.Brush("#F5F8FC") : FluentUi.SurfaceRaised,
                Foreground = foreground, BorderBrush = contrast ? SystemColors.GrayTextBrush : light ? FluentUi.Brush("#CDD9E8") : StrokeBrush,
                BorderThickness = new Thickness(1)
            };
            // A native Button owns a normal tooltip, so tab focus and pointer
            // hover work without a separate focus trap or timer.
            ToolTipService.SetShowsToolTipOnKeyboardFocus(button, true);
            ToolTipService.SetShowDuration(button, 15000);
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, "reminder-chip");
            button.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
                new System.Windows.Data.Binding("Text") { Source = _remindersChipText });
            button.SetBinding(System.Windows.Automation.AutomationProperties.HelpTextProperty,
                new System.Windows.Data.Binding("ToolTip") { Source = _remindersChipText });
        }

        // Hourly occurrences become one-off rows. New rows carry a snapshot;
        // older rows can inherit the current rule from their recurring parent.
        private ReminderItem QuietRuleForOccurrence(ReminderItem item)
        {
            if (item == null || _reminderDocument == null) return null;
            if (item.QuietHoursEnabled) return item;
            if (item.Repeat != "once" || String.IsNullOrWhiteSpace(item.ParentId)) return null;
            ReminderItem parent = _reminderDocument.Reminders.Find(delegate(ReminderItem candidate)
            {
                return candidate != null && candidate.Id == item.ParentId &&
                    candidate.Repeat == "hourly";
            });
            return parent != null && parent.QuietHoursEnabled ? parent : null;
        }

        private bool SnoozedAlertInQuietHours(ReminderItem item, DateTime now)
        {
            if (item == null || item.MovedByUser || !item.Snoozed || !item.PendingAlert) return false;
            return ReminderStore.IsQuietHour(QuietRuleForOccurrence(item), now);
        }

        // Stale automatic hourly alerts must not reappear after a quiet period.
        // Explicit snoozes are deferred during quiet hours, never acknowledged silently.
        private bool SuppressHourlyAlert(ReminderItem item, DateTime now)
        {
            ReminderItem rule = QuietRuleForOccurrence(item);
            if (rule == null || item == null || !item.PendingAlert) return false;
            if (item.Snoozed || item.MovedByUser) return false;
            if (ReminderStore.IsQuietHour(rule, now)) return true;
            DateTime firedAt;
            if (!ReminderStore.TryParse(item.DueLocal, out firedAt) || firedAt >= now)
                return false;
            if (now - firedAt >= TimeSpan.FromDays(1)) return true;
            for (DateTime moment = firedAt; moment < now; moment = moment.AddHours(1))
                if (ReminderStore.IsQuietHour(rule, moment)) return true;
            return false;
        }

        private bool TrySaveDueReminderDocument(ReminderDocument pending)
        {
            try { ReminderStore.Save(pending); }
            catch (Exception error)
            {
                if (!_dueReminderSaveFailed)
                {
                    _dueReminderSaveFailed = true;
                    ConfigStore.Log(error);
                    MessageBox.Show(this, UiLanguage.T("Не удалось сохранить напоминания:\n", "Could not save reminders:\n") + error.Message,
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return false;
            }
            _dueReminderSaveFailed = false;
            return true;
        }

        // Materialize today's earlier hourly slots without replaying a burst
        // of alerts. They are still actionable today, not automatically skipped
        // until midnight. The latest eligible alert follows the existing policy.
        private static void CollectEarlierTodaySlots(ReminderItem series, DateTime now, DateTime alertSlot,
            HashSet<string> ids, List<ReminderItem> missed)
        {
            DateTime due;
            if (!ReminderStore.TryParse(series.DueLocal, out due) || due.Date != now.Date) return;
            ReminderItem cursor = series;
            for (int i = 0; i < 24 && due.Date == now.Date && due <= now; i++)
            {
                if (due != alertSlot && !ReminderStore.IsQuietHour(cursor,due) &&
                    !ReminderStore.IsExcludedSlot(cursor,due))
                {
                    string id = ReminderStore.OccurrenceId(cursor,due);
                    if (ids.Add(id))
                        missed.Add(new ReminderItem { Id=id, ParentId=cursor.Id, Title=cursor.Title, ScheduleEpoch=cursor.ScheduleEpoch,
                            DueLocal=ReminderStore.ToValue(due), OriginalDueLocal=ReminderStore.ToValue(due),
                            Repeat="once", OccurrenceRepeat="hourly", Active=false, TaskCompleted=false,
                            QuietHoursEnabled=cursor.QuietHoursEnabled, QuietStartHour=cursor.QuietStartHour,
                            QuietEndHour=cursor.QuietEndHour });
                }
                ReminderItem next=ReminderStore.AfterOccurrence(cursor,due);
                DateTime later;
                if (!ReminderStore.TryParse(next.DueLocal,out later) || later<=due) break;
                cursor=next; due=later;
            }
        }

        private void CheckDueReminders()
        {
            if (!_remindersCanSave || _reminderDocument == null || _checkingDueReminders) return;
            _checkingDueReminders = true;
            try
            {
                DateTime now = DateTime.Now;
                ReminderDocument pending = _reminderDocument.Stage();
                List<KeyValuePair<ReminderItem, ReminderItem>> due = new List<KeyValuePair<ReminderItem, ReminderItem>>();
                List<KeyValuePair<ReminderItem, ReminderItem>> skipped = new List<KeyValuePair<ReminderItem, ReminderItem>>();
                List<ReminderItem> newOccurrences = new List<ReminderItem>();
                List<ReminderItem> earlierToday = new List<ReminderItem>();
                HashSet<string> historyIds = new HashSet<string>(StringComparer.Ordinal);
                if (_reminderDocument.HistoryStartedLocal != null)
                    foreach (ReminderItem row in _reminderDocument.Reminders) historyIds.Add(row.Id);
                int originalCount = _reminderDocument.Reminders.Count;
                for (int i = 0; i < originalCount; i++)
                {
                    ReminderItem item = _reminderDocument.Reminders[i];
                    DateTime date;
                    if (ReminderStore.IsInbox(item) || item.AwaitingRestoreCheck || !item.Active || !ReminderStore.TryParse(item.DueLocal, out date) || date > now) continue;
                    // A manually snoozed hourly occurrence is now repeat=once,
                    // but it must still respect its parent's quiet period.
                    if (!ParentAllowsDelivery(item)) continue;
                    if (item.Repeat == "once" && !item.MovedByUser && !String.IsNullOrWhiteSpace(item.ParentId))
                    {
                        ReminderItem quietRule = QuietRuleForOccurrence(item);
                        if (quietRule != null &&
                            (ReminderStore.IsQuietHour(quietRule, now) ||
                             ReminderStore.IsQuietHour(quietRule, date)))
                        {
                            DateTime from = ReminderStore.IsQuietHour(quietRule, now) ? now : date;
                            DateTime postponedTo = ReminderStore.FirstNonQuietHour(quietRule, from);
                            if (postponedTo > now)
                            {
                                ReminderItem postponed = item.Copy();
                                postponed.OriginalDueLocal = item.OriginalDueLocal ?? item.DueLocal;
                                postponed.DueLocal = ReminderStore.ToValue(postponedTo);
                                postponed.QuietHoursEnabled = quietRule.QuietHoursEnabled;
                                postponed.QuietStartHour = quietRule.QuietStartHour;
                                postponed.QuietEndHour = quietRule.QuietEndHour;
                                postponed.PendingAlert = false;
                                postponed.TaskCompleted = false;
                                postponed.CompletedLocal = null;
                                postponed.SkipReason = null;
                                pending.Reminders[i] = postponed;
                                skipped.Add(new KeyValuePair<ReminderItem, ReminderItem>(item, postponed));
                                continue;
                            }
                        }
                    }
                    // Calculate on a copy; skip missed periods and notify only once.
                    ReminderItem next = ReminderStore.AfterOccurrence(item, now);
                    DateTime firedAt = date;
                    if (item.Repeat == "hourly")
                    {
                        firedAt = ReminderStore.LatestHourlyOccurrence(item, now);
                        // No alerts during quiet hours and no backlog from a quiet
                        // period. A recent hourly slot is allowed after sleep/restart.
                        bool suppress = ReminderStore.IsQuietHour(item, now) || firedAt == DateTime.MinValue ||
                            now - firedAt >= TimeSpan.FromHours(1);
                        if (_reminderDocument.HistoryStartedLocal != null)
                            CollectEarlierTodaySlots(item, now, suppress ? DateTime.MinValue : firedAt, historyIds, earlierToday);
                        if (suppress)
                        {
                            pending.Reminders[i] = next;
                            skipped.Add(new KeyValuePair<ReminderItem, ReminderItem>(item, next));
                            continue;
                        }
                    }
                    // A detached occurrence owns delivery at its original or moved
                    // time. Never resurrect it, even if its history row was removed.
                    string occurrenceId = item.Repeat == "once" ? null : ReminderStore.OccurrenceId(item, firedAt);
                    if (occurrenceId != null && (ReminderStore.IsExcludedSlot(item, firedAt) ||
                        _reminderDocument.Reminders.Exists(delegate(ReminderItem row) { return row.Id == occurrenceId; })))
                    {
                        pending.Reminders[i] = next;
                        skipped.Add(new KeyValuePair<ReminderItem, ReminderItem>(item, next));
                        continue;
                    }
                    if (item.Repeat == "once") next.PendingAlert = true;
                    pending.Reminders[i] = next;
                    due.Add(new KeyValuePair<ReminderItem, ReminderItem>(item, next));
                    if (item.Repeat != "once")
                    {
                        // One durable history row per fired occurrence. Future repeats keep
                        // their own schedule and subsequent snoozes reuse this row by ID.
                        ReminderItem occurrence = new ReminderItem
                        {
                            Id = occurrenceId, ParentId = item.Id,
                            ScheduleEpoch = item.ScheduleEpoch,
                            Title = item.Title, DueLocal = ReminderStore.ToValue(firedAt),
                            Repeat = "once", Active = false, PendingAlert = true, TaskCompleted = false,
                            OriginalDueLocal = ReminderStore.ToValue(firedAt), OccurrenceRepeat = item.Repeat,
                            QuietHoursEnabled = item.Repeat == "hourly" && item.QuietHoursEnabled,
                            QuietStartHour = item.Repeat == "hourly" ? item.QuietStartHour : null,
                            QuietEndHour = item.Repeat == "hourly" ? item.QuietEndHour : null
                        };
                        pending.Reminders.Add(occurrence);
                        newOccurrences.Add(occurrence);
                    }
                }
                if (due.Count == 0 && skipped.Count == 0) return;
                pending.Reminders.AddRange(earlierToday);

                if (!TrySaveDueReminderDocument(pending)) return;
                foreach (KeyValuePair<ReminderItem, ReminderItem> change in skipped)
                {
                    change.Key.ApplyFrom(change.Value);
                }
                int occurrenceIndex = 0;
                foreach (KeyValuePair<ReminderItem, ReminderItem> change in due)
                {
                    // Preserve references held by an open reminder editor.
                    change.Key.ApplyFrom(change.Value);
                    ReminderItem alertItem = change.Key.Repeat == "once"
                        ? change.Key : newOccurrences[occurrenceIndex++];
                    _pendingReminderNames.Add(alertItem.Title);
                    _pendingReminderIds.Add(alertItem.Id);
                }
                _reminderDocument.Reminders.AddRange(newOccurrences);
                _reminderDocument.Reminders.AddRange(earlierToday);
                ShowDueReminderAlert();
                UpdateReminderChip();
                UpdateReminderList();
            }
            finally { _checkingDueReminders = false; }
        }

        // Rehydrate previously committed but not acknowledged notifications.
        // Rescheduled parents are never replayed; only their history occurrences are.
        private void RecoverUnacknowledgedReminders()
        {
            if (!_remindersCanSave || _reminderDocument == null) return;
            DateTime now = DateTime.Now;
            foreach (ReminderItem item in _reminderDocument.Reminders)
            {
                if (ReminderStore.IsInbox(item) || item.AwaitingRestoreCheck || !item.PendingAlert || !ParentAllowsDelivery(item) || SnoozedAlertInQuietHours(item, now)) continue;
                DateTime due;
                if (_reminderDocument.HistoryStartedLocal != null && ReminderStore.TryParse(item.DueLocal,out due) && due.Date < now.Date) continue;
                if (_openReminderAlertIds.Contains(item.Id) || _pendingReminderIds.Contains(item.Id) ||
                    _dismissedReminderAlertIds.Contains(item.Id))
                    continue;
                _pendingReminderNames.Add(item.Title);
                _pendingReminderIds.Add(item.Id);
            }
            ShowDueReminderAlert();
        }

        // Only an explicit "Done" action acknowledges its selected occurrence.
        // Failed writes leave pendingAlert=true and the row actionable.
        private bool AcknowledgeReminderAlert(IList<string> ids)
        {
            if (!_remindersCanSave || _reminderDocument == null || ids == null) return false;
            HashSet<string> selected = new HashSet<string>(ids, StringComparer.Ordinal);
            ReminderDocument pending = _reminderDocument.Stage();
            List<ReminderItem> changed = new List<ReminderItem>();
            for (int i = 0; i < pending.Reminders.Count; i++)
            {
                ReminderItem item = pending.Reminders[i];
                if (!selected.Contains(item.Id) || !item.PendingAlert) continue;
                ReminderItem copy = item.Copy();
                copy.PendingAlert = false;
                // Acknowledgement alone cannot promote a legacy pending row to done.
                copy.TaskCompleted = item.TaskCompleted ?? false;
                pending.Reminders[i] = copy;
                changed.Add(item);
            }
            if (changed.Count == 0) return false;
            try { ReminderStore.Save(pending); }
            catch (Exception error) { ConfigStore.Log(error); return false; }
            foreach (ReminderItem item in changed)
            {
                item.PendingAlert = false;
                item.TaskCompleted = item.TaskCompleted ?? false;
            }
            UpdateReminderList();
            return true;
        }

        // Shared host-side mutation boundary. Call on the dispatcher with snapshots,
        // not mutable references. Validate all targets before one durable write.
        // The next recurring slot is calculated from the selected slot, not the
        // new date or current time: rescheduling one occurrence cannot shift the series.
        private enum ReminderSeriesWriteBlock { None, Storage, Exchange, Transition, Conflict }

        private bool ReminderExchangeBlocksLocalAction(bool ordinaryAllowed)
        {
            int state = Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0);
            return state != 0 && !(ordinaryAllowed && state == ReminderExchangeLocalWritesAllowed);
        }

        private ReminderSeriesWriteBlock SeriesWriteBlock(string id, bool ordinaryAllowed)
        {
            if (!_remindersCanSave) return ReminderSeriesWriteBlock.Storage;
            // An exclusive connection/transition operation can hold the profile
            // gate over I/O. Never wait for it on the dispatcher.
            if (ReminderExchangeBlocksLocalAction(ordinaryAllowed)) return ReminderSeriesWriteBlock.Exchange;
            if (!ReminderStore.SupportsFirstMerge) return ReminderSeriesWriteBlock.None;
            try
            {
                return ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
                {
                    if (!store.CanEditReminder()) return ReminderSeriesWriteBlock.Transition;
                    foreach (var conflict in store.ReadSyncConflicts())
                        if (conflict.SeriesId == id) return ReminderSeriesWriteBlock.Conflict;
                    return ReminderSeriesWriteBlock.None;
                });
            }
            catch (Exception error)
            {
                ConfigStore.Log(new IOException(SafeReminderSyncError(error)));
                return ReminderSeriesWriteBlock.Storage;
            }
        }

        private bool CanWriteSeries(string id)
        {
            return SeriesWriteBlock(id, false) == ReminderSeriesWriteBlock.None;
        }

        // Like PocketHub, serialize the short local read/validate/write against
        // the merge, not the entire exchange. Never trust an old WPF document
        // when the background merge has committed before its dispatcher reload.
        private T WithFreshReminderAction<T>(Func<T> action, T rejected)
        {
            if (!Dispatcher.CheckAccess() || !_remindersCanSave || _reminderDocument == null ||
                ReminderExchangeBlocksLocalAction(true)) return rejected;
            return ReminderStore.WithLocalMutation(delegate {
                if (ReminderExchangeBlocksLocalAction(true)) return rejected;
                if (ReminderStore.SupportsFirstMerge)
                {
                    long revision = ReminderStore.WithSyncWriter(store => store.ReadRevision());
                    if (_reminderDocument.StoreRevision != revision)
                    {
                        string warning; bool safe;
                        var latest = ReminderStore.ReadPersisted(out warning, out safe);
                        if (!safe || latest == null) return rejected;
                        _reminderDocument = latest;
                    }
                }
                return action();
            });
        }

        private bool ApplyReminderTaskActions(IList<ReminderItem> expected, string action, DateTime when)
        {
            return ApplyReminderTaskActionsCore(expected, action, when, true);
        }

        private bool ApplyReminderTaskActionsCore(IList<ReminderItem> expected, string action, DateTime when,
            bool interactive, PlanSlot selected = null, bool planSnooze = false)
        {
            if (!Dispatcher.CheckAccess()) return false;
            var previous = _reminderDocument;
            bool applied = false;
            try
            {
                applied = WithFreshReminderAction(delegate {
                    return ApplyReminderTaskActionsLocked(expected, action, when, selected, planSnooze);
                }, false);
            }
            catch (Exception error)
            {
                // Do not show a modal window while the local database gate is held.
                if (interactive) ReportReminderSaveError(error);
                else ConfigStore.Log(error);
            }
            if (applied || !Object.ReferenceEquals(previous, _reminderDocument))
                RefreshReminderViewsAfterMutation();
            return applied;
        }

        private bool ApplyReminderTaskActionsLocked(IList<ReminderItem> expected, string action, DateTime when,
            PlanSlot selected, bool planSnooze)
        {
            if (!Dispatcher.CheckAccess() || !_remindersCanSave || _reminderDocument == null ||
                expected == null || expected.Count == 0 ||
                (action != "complete" && action != "skip" && action != "restore" && action != "reschedule")) return false;
            DateTime now = DateTime.Now;
            if (selected != null && (expected.Count != 1 || !Object.ReferenceEquals(expected[0], selected.Expected) ||
                !CanMovePlanSlot(selected, now))) return false;
            if (action == "reschedule" && when <= now) return false;
            ReminderDocument pending = _reminderDocument.Stage();
            List<KeyValuePair<ReminderItem, ReminderItem>> updates =
                new List<KeyValuePair<ReminderItem, ReminderItem>>();
            List<ReminderItem> additions = new List<ReminderItem>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (ReminderItem target in expected)
                {
                    if (target == null || !seen.Add(target.Id)) return false;
                    int index = _reminderDocument.Reminders.FindIndex(delegate(ReminderItem candidate) { return candidate.Id == target.Id; });
                    if (index < 0) return false;
                    ReminderItem original = _reminderDocument.Reminders[index];
                    if (ReminderStore.IsInbox(original) || !original.SameState(target) || !ReminderStore.IsValid(original) || original.AwaitingRestoreCheck ||
                        SeriesWriteBlock(String.IsNullOrEmpty(target.ParentId) ? target.Id : target.ParentId, true) != ReminderSeriesWriteBlock.None) return false;
                    bool done = ReminderStore.IsTaskClosed(original);
                    DateTime due;
                    if (!ReminderStore.TryParse(PlanDueLocal(original), out due)) return false;
                    // Explicit plan actions may replace automatic dayEnded only.
                    // Moving a child reuses its stable ID; no restore/replay in between.
                    bool elapsed = selected != null && original.TaskSkipped && original.SkipReason == "dayEnded" &&
                        selected.Overdue && IsOutstandingOneOff(original, due, now);
                    if (action == "restore" ? !done : (done && !elapsed)) return false;
                    ReminderItem row = original.Copy();
                    if (elapsed && (action == "complete" || action == "reschedule"))
                    {
                        row.DueLocal = PlanDueLocal(original);
                        row.SkippedScheduledDueLocal = null;
                    }
                    bool recurring = original.Repeat != "once";
                    if (selected != null && selected.Due != due)
                    {
                        // Only this later occurrence, not the next one or the whole series.
                        // DetachFutureSlot validates membership, quiet hours and exclusions.
                        if (!recurring) return false;
                        ReminderItem updated;
                        ReminderItem detached = DetachFutureSlot(original, selected.Due, action, when, out updated);
                        if (detached == null || pending.Reminders.Exists(delegate(ReminderItem candidate) {
                            return candidate.Id == detached.Id; })) return false;
                        if (action == "reschedule" && detached.DueLocal == ReminderStore.ToValue(selected.Due)) return true;
                        ApplyHistoryMetadata(detached, action, ReminderStore.ToValue(selected.Due), now);
                        detached.MovedByUser = action == "reschedule" && !planSnooze;
                        if (!ReminderStore.IsValid(detached)) return false;
                        pending.Reminders[index] = updated;
                        updates.Add(new KeyValuePair<ReminderItem, ReminderItem>(original, updated));
                        pending.Reminders.Add(detached);
                        additions.Add(detached);
                        continue;
                    }
                    if (recurring)
                    {
                        if (!original.Active || action == "restore") return false;
                        ReminderItem next = ReminderStore.AfterOccurrence(original, due);
                        DateTime nextDue;
                        if (!ReminderStore.IsValid(next) || !ReminderStore.TryParse(next.DueLocal, out nextDue) || nextDue <= due)
                            return false;
                        string occurrenceId = ReminderStore.OccurrenceId(original, due);
                        if (pending.Reminders.Exists(delegate(ReminderItem candidate) { return candidate.Id == occurrenceId; })) return false;
                        pending.Reminders[index] = next;
                        updates.Add(new KeyValuePair<ReminderItem, ReminderItem>(original, next));
                        row = new ReminderItem
                        {
                            Id = occurrenceId, ParentId = original.Id,
                            ScheduleEpoch = original.ScheduleEpoch,
                            Title = original.Title, DueLocal = original.DueLocal, Repeat = "once",
                            OriginalDueLocal = original.DueLocal, OccurrenceRepeat = original.Repeat,
                            QuietHoursEnabled = original.Repeat == "hourly" && original.QuietHoursEnabled,
                            QuietStartHour = original.Repeat == "hourly" ? original.QuietStartHour : null,
                            QuietEndHour = original.Repeat == "hourly" ? original.QuietEndHour : null
                        };
                    }
                    row.PendingAlert = false;
                    if (action == "complete" || action == "skip")
                    {
                        row.Active = false;
                        row.TaskCompleted = action == "complete";
                        row.TaskSkipped = action == "skip";
                    }
                    else if (action == "restore")
                    {
                        // Future reminders are rearmed; past tasks remain unfinished
                        // without replaying a notification already consumed/cancelled.
                        row.Active = due > now;
                        row.TaskCompleted = false; row.TaskSkipped = false;
                    }
                    else
                    {
                        ReminderItem rule = recurring ? original : QuietRuleForOccurrence(original);
                        DateTime scheduled = when;
                        if (selected != null && scheduled == selected.Due) return true;
                        row.Active = true;
                        row.DueLocal = ReminderStore.ToValue(scheduled);
                        row.TaskCompleted = false;
                        row.TaskSkipped = false;
                        row.Snoozed = true;
                        row.QuietHoursEnabled = rule != null && rule.QuietHoursEnabled;
                        row.QuietStartHour = row.QuietHoursEnabled ? rule.QuietStartHour : null;
                        row.QuietEndHour = row.QuietHoursEnabled ? rule.QuietEndHour : null;
                    }
                    ApplyHistoryMetadata(row, action, original.DueLocal, now);
                    row.MovedByUser = action == "reschedule" && !planSnooze;
                    if (!ReminderStore.IsValid(row)) return false;
                    if (recurring)
                    {
                        pending.Reminders.Add(row);
                        additions.Add(row);
                    }
                    else
                    {
                        pending.Reminders[index] = row;
                        updates.Add(new KeyValuePair<ReminderItem, ReminderItem>(original, row));
                    }
                }
            }
            catch (ArgumentOutOfRangeException) { return false; }
            catch (InvalidOperationException) { return false; }
            // The gate, selected series state and conflicts were checked in
            // this same local critical section. SQLite saves data and journal together.
            ReminderStore.Save(pending);
            QueueReminderSync();
            foreach (KeyValuePair<ReminderItem, ReminderItem> change in updates)
            {
                change.Key.ApplyFrom(change.Value);
                _dismissedReminderAlertIds.Remove(change.Key.Id);
            }
            _reminderDocument.Reminders.AddRange(additions);
            return true;
        }

        // Record facts at the same atomic write as the status change. Restore
        // removes the current result, not the stable identity or original slot.
        private static void ApplyHistoryMetadata(ReminderItem row, string action, string previousDue, DateTime now)
        {
            if (String.IsNullOrEmpty(row.ParentId) && action == "reschedule")
            {
                row.OnceDeliveryConsumed = false;
                if (row.SyncAnchorLocal == null) row.SyncAnchorLocal = previousDue;
            }
            if (action == "reschedule" && row.OriginalDueLocal == null)
                row.OriginalDueLocal = previousDue;
            row.MovedByUser = false;
            row.CompletedLocal = null;
            row.SkipReason = action == "skip" ? "manual" : null;
            row.RestoredLocal = action == "restore" ? ReminderStore.ToValue(now) : null;
            if (action == "skip") ReminderStore.AttributeSkippedTask(row);
            else if (action == "restore" && row.SkippedScheduledDueLocal != null)
            {
                row.DueLocal = row.SkippedScheduledDueLocal;
                row.SkippedScheduledDueLocal = null;
                DateTime due;
                row.Active = ReminderStore.TryParse(row.DueLocal, out due) && due > now;
            }
            if (row.ExplicitlyActive == false) row.Active = false;
            if (String.IsNullOrEmpty(row.ParentId) && action == "restore" && row.Active)
                row.OnceDeliveryConsumed = false;
        }

        // Preserve the delivered-alert entry point; UI/API task operations use snapshots.
        private bool CompleteReminderTask(string id)
        {
            if (_reminderDocument == null || String.IsNullOrEmpty(id)) return false;
            ReminderItem item = _reminderDocument.Reminders.Find(delegate(ReminderItem row) { return row.Id == id; });
            if (item == null || item.Active || item.Repeat != "once") return false;
            if (ReminderStore.IsTaskCompleted(item) && !item.PendingAlert) return true;
            return ApplyReminderTaskActions(new ReminderItem[] { item.Copy() }, "complete", DateTime.MinValue);
        }

        private PlanSlot AlertSlot(string id, DateTime now)
        {
            if (_reminderDocument == null) return null;
            var row = _reminderDocument.Reminders.Find(x => x.Id == id);
            DateTime due;
            if (row == null || row.Active || row.Repeat != "once" || ReminderStore.IsTaskClosed(row) ||
                !ReminderStore.TryParse(row.DueLocal, out due) || !ParentAllowsDelivery(row)) return null;
            var parent = _reminderDocument.Reminders.Find(x => x.Id == row.ParentId);
            return new PlanSlot { Expected = row.Copy(), Parent = parent == null ? null : parent.Copy(),
                ShownOn = now.Date, Due = due, Overdue = due.Date < now.Date };
        }

        private bool SnoozeReminderOccurrences(IList<string> ids, int minutes)
        {
            if (ids == null || ids.Count != 1) return false;
            DateTime now = DateTime.Now, target;
            var slot = AlertSlot(ids[0], now);
            if (!TryPlanSnoozeTarget(slot, minutes, now, out target)) return false;
            return CommitAlertSnooze(slot, minutes, target);
        }

        private bool CommitAlertSnooze(PlanSlot slot, int minutes, DateTime shown)
        {
            DateTime current;
            if (!TryPlanSnoozeTarget(slot, minutes, DateTime.Now, out current) || current != shown ||
                !ApplyReminderTaskActionsCore(new[] { slot.Expected }, "reschedule", shown, true, slot, true)) return false;
            if (_config.SnoozeLastMinutes != minutes)
            {
                AppConfig settings = _config.Copy();
                settings.SnoozeLastMinutes = minutes;
                SaveConfigChanges(settings);
            }
            return true;
        }

        internal static ReminderItem DetachFutureSlot(ReminderItem series, DateTime slot, string action, DateTime when,
            out ReminderItem updatedSeries)
        {
            updatedSeries = null;
            DateTime cursor;
            if (!ReminderStore.IsValid(series) || !series.Active || series.Repeat == "once" ||
                !ReminderStore.TryParse(series.DueLocal, out cursor) || slot < cursor ||
                ReminderStore.IsExcludedSlot(series, slot) ||
                (action != "complete" && action != "skip" && action != "reschedule")) return null;
            // Use the same projection as the snapshot, including a cursor
            // left overdue on a previous day. Do not advance that live cursor.
            try
            {
                if (!ProjectReminderSlots(series, slot.Date).Contains(slot)) return null;
                ReminderItem detached = new ReminderItem
                {
                    Id = ReminderStore.OccurrenceId(series, slot), ParentId = series.Id, Title = series.Title,
                    ScheduleEpoch = series.ScheduleEpoch,
                    Repeat = "once", DueLocal = ReminderStore.ToValue(slot), Active = false,
                    OriginalDueLocal = ReminderStore.ToValue(slot), OccurrenceRepeat = series.Repeat,
                    TaskCompleted = action == "complete", TaskSkipped = action == "skip",
                    QuietHoursEnabled = series.Repeat == "hourly" && series.QuietHoursEnabled,
                    QuietStartHour = series.Repeat == "hourly" ? series.QuietStartHour : null,
                    QuietEndHour = series.Repeat == "hourly" ? series.QuietEndHour : null
                };
                if (action == "reschedule")
                {
                    detached.DueLocal = ReminderStore.ToValue(when);
                    detached.Active = true; detached.TaskCompleted = false; detached.Snoozed = true;
                }
                ReminderItem updated = series.Copy();
                List<string> excluded = new List<string>(series.ExcludedSlots ?? new string[0]);
                excluded.Add(ReminderStore.ToValue(slot));
                excluded.Sort(StringComparer.Ordinal);
                updated.ExcludedSlots = excluded.ToArray();
                if (slot == cursor)
                    updated = ReminderStore.AfterOccurrence(updated, cursor);
                if (!ReminderStore.IsValid(updated) || !ReminderStore.IsValid(detached)) return null;
                updatedSeries = updated;
                return detached;
            }
            catch (ArgumentOutOfRangeException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        // At most 24 hourly slots (other repeat modes at most one per day).
        // Jump over earlier days on a copy; never write or deliver here.
        private static List<DateTime> ProjectReminderSlots(ReminderItem series, DateTime day)
        {
            List<DateTime> slots = new List<DateTime>();
            DateTime due;
            if (!ReminderStore.IsValid(series) || !series.Active || series.Repeat == "once" ||
                !ReminderStore.TryParse(series.DueLocal, out due)) return slots;
            day = day.Date;
            ReminderItem cursor = series.Copy();
            try
            {
                if (due.Date < day)
                {
                    cursor = ReminderStore.AfterOccurrence(cursor, day.AddSeconds(-1));
                    if (!ReminderStore.TryParse(cursor.DueLocal, out due)) return slots;
                }
                for (int count = 0; count < 24 && due.Date == day; count++)
                {
                    if (!ReminderStore.IsExcludedSlot(series, due) && !ReminderStore.IsQuietHour(series, due))
                        slots.Add(due);
                    ReminderItem next = ReminderStore.AfterOccurrence(cursor, due);
                    DateTime later;
                    if (!ReminderStore.TryParse(next.DueLocal, out later) || later <= due) break;
                    cursor = next;
                    due = later;
                }
            }
            catch (ArgumentOutOfRangeException) { }
            catch (InvalidOperationException) { }
            return slots;
        }

        // Project a view, never generate reminders while browsing. A projected slot
        // is identified by its series and original local time, not by its label.
        internal sealed class PlanSlot
        {
            internal ReminderItem Expected;
            internal ReminderItem Parent;
            internal string SeriesId { get { return String.IsNullOrEmpty(Expected.ParentId) ? Expected.Id : Expected.ParentId; } }
            internal DateTime Due;
            internal DateTime ShownOn;
            internal bool Overdue;
            // Overdue identifies a carried deadline. Colour also follows today's
            // clock and the effective deadline of a moved occurrence.
            internal bool IsLateAt(DateTime now)
            {
                return ReminderAttentionRank(Due, now, Completed, Skipped, Expected.ExplicitlyActive == false) == 0;
            }
            internal bool Completed { get { return ReminderStore.IsTaskCompleted(Expected); } }
            internal bool Skipped { get { return Expected.TaskSkipped && !Overdue; } }
        }

        internal sealed class PlanDay
        {
            internal DateTime Date;
            internal readonly List<PlanSlot> Slots = new List<PlanSlot>();
        }

        internal sealed class ReminderPlan
        {
            internal readonly List<PlanDay> Days = new List<PlanDay>();
            internal readonly List<PlanSlot> Overdue = new List<PlanSlot>();

            internal List<PlanSlot> TodaySlots()
            {
                var all = new List<PlanSlot>(Overdue);
                all.AddRange(Days[0].Slots);
                return all;
            }
        }

        private static string PlanDueLocal(ReminderItem item)
        {
            // A legacy day-end rollover can keep the effective deadline in a
            // separate field while DueLocal has been reset to the scheduled slot.
            return item.SkipReason == "dayEnded" ? item.SkippedScheduledDueLocal ?? item.DueLocal : item.DueLocal;
        }

        private static bool IsOutstandingOneOff(ReminderItem item, DateTime due, DateTime today)
        {
            // An ordinary elapsed cycle is never carried. dayEnded disarms
            // delivery, but is not a user decision on a moved deadline.
            DateTime original;
            bool eligible = String.IsNullOrEmpty(item.ParentId) ||
                ((item.MovedByUser || item.Snoozed) && ReminderStore.TryParse(item.OriginalDueLocal, out original));
            return due.Date < today.Date && item.Repeat == "once" && eligible &&
                item.ExplicitlyActive != false && (!ReminderStore.IsTaskClosed(item) ||
                    (item.TaskSkipped && item.SkipReason == "dayEnded"));
        }

        internal static DateTime PlanMonday(DateTime day)
        {
            return day.Date.AddDays(-ReminderStore.WeekdayIndex(day.DayOfWeek));
        }

        // Presentation only: Active means a notification is armed, not that the
        // task is unfinished. In particular, delivered one-offs and detached
        // occurrences keep their own due time after their notification fires.
        internal static int ReminderAttentionRank(DateTime due, DateTime now,
            bool completed, bool skipped, bool disabled)
        {
            if (skipped) return 4;
            if (completed) return 3;
            if (disabled || due == DateTime.MinValue) return 2;
            return due <= now ? 0 : 1;
        }

        private static int CompareReminderAttention(DateTime left, string leftId, int leftRank,
            DateTime right, string rightId, int rightRank)
        {
            int order = leftRank.CompareTo(rightRank);
            if (order == 0) order = left.CompareTo(right);
            return order != 0 ? order : String.CompareOrdinal(leftId, rightId);
        }

        private static int ComparePlanSlots(PlanSlot x, PlanSlot y, DateTime now)
        {
            int order = CompareReminderAttention(x.Due, x.SeriesId,
                ReminderAttentionRank(x.Due, now, x.Completed, x.Skipped, x.Expected.ExplicitlyActive == false),
                y.Due, y.SeriesId,
                ReminderAttentionRank(y.Due, now, y.Completed, y.Skipped, y.Expected.ExplicitlyActive == false));
            if (order == 0) order = Nullable.Compare(PlanOriginalSlot(x), PlanOriginalSlot(y));
            return order != 0 ? order : String.CompareOrdinal(x.Expected.Id, y.Expected.Id);
        }

        private static int CompareActiveReminders(ReminderItem x, ReminderItem y, DateTime now)
        {
            DateTime a, b;
            ReminderStore.TryParse(PlanDueLocal(x), out a);
            ReminderStore.TryParse(PlanDueLocal(y), out b);
            return CompareReminderAttention(a, x.Id, ReminderAttentionRank(a, now,
                ReminderStore.IsTaskCompleted(x), x.TaskSkipped, x.ExplicitlyActive == false),
                b, y.Id, ReminderAttentionRank(b, now,
                ReminderStore.IsTaskCompleted(y), y.TaskSkipped, y.ExplicitlyActive == false));
        }

        internal static ReminderPlan BuildReminderPlan(ReminderDocument document, DateTime today, DateTime? week, DateTime? attentionNow = null)
        {
            today = today.Date;
            DateTime first = week.HasValue ? PlanMonday(week.Value) : today;
            ReminderPlan plan = new ReminderPlan();
            for (int i = 0; i < (week.HasValue ? 7 : 1); i++)
                plan.Days.Add(new PlanDay { Date = first.AddDays(i) });
            HashSet<string> owned = new HashSet<string>(StringComparer.Ordinal);
            var roots = new Dictionary<string, ReminderItem>(StringComparer.Ordinal);
            foreach (ReminderItem item in document.Reminders)
            {
                owned.Add(item.Id);
                if (String.IsNullOrEmpty(item.ParentId)) roots[item.Id] = item;
            }
            foreach (ReminderItem item in document.Reminders)
            {
                DateTime due;
                if (ReminderStore.IsInbox(item) || !ReminderStore.TryParse(PlanDueLocal(item), out due) ||
                    item.ExplicitlyActive == false) continue;
                if (item.Repeat == "once")
                {
                    ReminderItem parent = null;
                    if (!String.IsNullOrEmpty(item.ParentId) &&
                        (!roots.TryGetValue(item.ParentId, out parent) || parent.ExplicitlyActive == false ||
                         !parent.Active || parent.Repeat == "once")) continue;
                    int index = (due.Date - first).Days;
                    bool carry = IsOutstandingOneOff(item, due, today);
                    if (carry && parent != null)
                    {
                        DateTime original;
                        if (!ReminderStore.TryParse(item.OriginalDueLocal, out original) ||
                            ReminderStore.OccurrenceId(parent, original) != item.Id) continue;
                    }
                    if (ReminderStore.IsTaskClosed(item) && !carry) continue;
                    if (index < 0 || index >= plan.Days.Count)
                    {
                        if (!week.HasValue && carry) plan.Overdue.Add(new PlanSlot {
                            Expected = item.Copy(), Parent = parent == null ? null : parent.Copy(),
                            Due = due, Overdue = true, ShownOn = today });
                        continue;
                    }
                    PlanDay day = plan.Days[index];
                    PlanSlot slot = new PlanSlot { Expected = item.Copy(), Parent = parent == null ? null : parent.Copy(),
                        Due = due, ShownOn = today, Overdue = carry };
                    day.Slots.Add(slot);
                    continue;
                }
                if (!item.Active || due.Date > plan.Days[plan.Days.Count - 1].Date) continue;
                ReminderItem expected = item.Copy();
                foreach (PlanDay day in plan.Days)
                {
                    if (day.Date < today || day.Date < due.Date) continue;
                    foreach (DateTime slot in ProjectReminderSlots(item, day.Date))
                    {
                        if (!owned.Add(ReminderStore.OccurrenceId(item, slot))) continue;
                        day.Slots.Add(new PlanSlot { Expected = expected, Due = slot, ShownOn = today });
                    }
                }
            }
            DateTime now = attentionNow ?? today;
            Comparison<PlanSlot> compare = (x, y) => ComparePlanSlots(x, y, now);
            foreach (PlanDay day in plan.Days) day.Slots.Sort(compare);
            plan.Overdue.Sort(compare);
            return plan;
        }

        // A weekly presentation is read-only, built from the same occurrence engine
        // and current-day carry projection. Past weekly dates are never reopened.
        internal static ReminderPlan BuildWeekPlan(ReminderDocument document, DateTime today, DateTime monday, DateTime now)
        {
            today = today.Date;
            DateTime current = PlanMonday(today);
            monday = PlanMonday(monday);
            if (monday < current) monday = current;
            ReminderPlan week = BuildReminderPlan(document, today, monday, now);
            foreach (PlanDay day in week.Days)
                day.Slots.RemoveAll(x => !ReminderStore.IsValid(x.Expected) ||
                    (x.Parent != null && !ReminderStore.IsValid(x.Parent)));
            if (monday == current)
            {
                var overdue = BuildReminderPlan(document, today, null, now).TodaySlots();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (PlanSlot slot in overdue)
                {
                    if (!slot.IsLateAt(now) || !ReminderStore.IsValid(slot.Expected) ||
                        (slot.Parent != null && !ReminderStore.IsValid(slot.Parent))) continue;
                    if (!ids.Add(ReminderWidgetEntryId(slot))) continue;
                    slot.Overdue = true;
                    week.Overdue.Add(slot);
                }
                foreach (PlanDay day in week.Days)
                    day.Slots.RemoveAll(x => ids.Contains(ReminderWidgetEntryId(x)) || x.Due <= now);
                week.Overdue.Sort((x,y) => ComparePlanSlots(x,y,now));
            }
            return week;
        }

        // One transaction for stored rows and arbitrary projected slots, including
        // multiple slots of the same series. Work exclusively on staged copies.
        private bool ApplyPluginOccurrenceActions(List<PluginReminderRow> targets, string action, DateTime when, DateTime now)
        {
            var checkedSeries = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in targets)
            {
                string id = target.SeriesId ?? target.Id;
                if (checkedSeries.Add(id) && SeriesWriteBlock(id, true) != ReminderSeriesWriteBlock.None) return false;
            }
            ReminderDocument pending = _reminderDocument.Stage();
            foreach (PluginReminderRow target in targets)
            {
                if (target.Projected)
                {
                    if (action == "restore") return false;
                    int index = pending.Reminders.FindIndex(delegate(ReminderItem candidate) { return candidate.Id == target.SeriesId; });
                    DateTime slot;
                    if (index < 0 || !ReminderStore.TryParse(target.DueLocal, out slot) ||
                        pending.Reminders.Exists(delegate(ReminderItem candidate) { return candidate.Id == target.Id; }))
                        return false;
                    ReminderItem updated;
                    ReminderItem detached = DetachFutureSlot(pending.Reminders[index], slot, action, when, out updated);
                    if (detached == null || detached.Id != target.Id) return false;
                    ApplyHistoryMetadata(detached, action, target.DueLocal, now);
                    detached.MovedByUser = action == "reschedule";
                    if (!ReminderStore.IsValid(detached)) return false;
                    pending.Reminders[index] = updated;
                    pending.Reminders.Add(detached);
                }
                else
                {
                    int index = pending.Reminders.FindIndex(delegate(ReminderItem candidate) { return candidate.Id == target.Id; });
                    if (index < 0) return false;
                    ReminderItem original = pending.Reminders[index];
                    DateTime effective;
                    if (original.Repeat != "once" || !ReminderStore.IsValid(original) || original.AwaitingRestoreCheck ||
                        !ParentAllowsDelivery(original) || !ReminderStore.TryParse(PlanDueLocal(original), out effective) ||
                        target.DueLocal != PlanDueLocal(original) ||
                        (action == "restore" ? !ReminderStore.IsTaskClosed(original) :
                         ReminderStore.IsTaskClosed(original) && !IsOutstandingOneOff(original, effective, now)))
                        return false;
                    ReminderItem row = original.Copy();
                    DateTime due;
                    if (!ReminderStore.TryParse(row.DueLocal, out due)) return false;
                    row.PendingAlert = false;
                    if (action == "complete" || action == "skip") { row.Active = false; row.TaskCompleted = action == "complete"; row.TaskSkipped = action == "skip"; }
                    else if (action == "restore") { row.Active = due > now; row.TaskCompleted = false; row.TaskSkipped = false; }
                    else
                    {
                        ReminderItem rule = QuietRuleForOccurrence(original);
                        DateTime scheduled = when;
                        row.DueLocal = ReminderStore.ToValue(scheduled);
                        row.Active = true; row.TaskCompleted = false; row.Snoozed = true;
                        row.QuietHoursEnabled = rule != null && rule.QuietHoursEnabled;
                        row.QuietStartHour = row.QuietHoursEnabled ? rule.QuietStartHour : null;
                        row.QuietEndHour = row.QuietHoursEnabled ? rule.QuietEndHour : null;
                    }
                    ApplyHistoryMetadata(row, action, original.DueLocal, now);
                    row.MovedByUser = action == "reschedule";
                    if (!ReminderStore.IsValid(row)) return false;
                    pending.Reminders[index] = row;
                }
            }
            if (!SavePluginReminders(pending)) return false;
            // Retain identities held by an open editor/notification. No live write
            // before the file transaction succeeded.
            int originalCount = _reminderDocument.Reminders.Count;
            for (int i = 0; i < originalCount; i++)
            {
                ReminderItem original = _reminderDocument.Reminders[i];
                if (Object.ReferenceEquals(original, pending.Reminders[i])) continue;
                original.ApplyFrom(pending.Reminders[i]);
                _dismissedReminderAlertIds.Remove(original.Id);
            }
            for (int i = originalCount; i < pending.Reminders.Count; i++)
                _reminderDocument.Reminders.Add(pending.Reminders[i]);
            return true;
        }

        private bool SavePluginReminders(ReminderDocument pending)
        {
            if (!CanEditScheduledReminder()) return false;
            try { ReminderStore.Save(pending); QueueReminderSync(); return true; }
            catch (Exception error) { ConfigStore.Log(error); return false; }
        }

        // Build an editable root schedule using the same calendar/quiet-hour rules
        // as the existing reminder editor. Detached history is never a series.
        private static ReminderItem BuildPluginReminderSchedule(PluginReminderAction request, ReminderItem existing, DateTime chosen)
        {
            PluginReminderSchedule rule = request.Schedule ?? new PluginReminderSchedule { Repeat = "once" };
            if (!PluginProtocolSession.IsValidReminderSchedule(rule)) return null;
            try
            {
                if (ReminderStore.IsWeekdayRepeat(rule.Repeat))
                    chosen = ReminderStore.FirstSelectedWeekday(chosen, ReminderStore.WeekdayMask(rule.Repeat, rule.RepeatWeekdays));
                ReminderItem edited = new ReminderItem
                {
                    Id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id,
                    Title = request.Title.Trim(), Repeat = rule.Repeat, Active = true, TaskCompleted = false,
                    Kind = existing == null ? null : existing.Kind, ScheduleEpoch = existing == null ? null : existing.ScheduleEpoch,
                    DueLocal = ReminderStore.ToValue(chosen), RepeatHours = rule.RepeatHours,
                    RepeatWeekdays = rule.RepeatWeekdays, QuietHoursEnabled = rule.QuietStartHour.HasValue,
                    QuietStartHour = rule.QuietStartHour, QuietEndHour = rule.QuietEndHour,
                    ExcludedSlots = existing == null || rule.Repeat == "once" ? null : existing.ExcludedSlots
                };
                if (rule.Repeat == "hourly" && edited.QuietHoursEnabled)
                {
                    chosen = ReminderStore.FirstAllowedHourly(edited, chosen);
                    edited.DueLocal = ReminderStore.ToValue(chosen);
                }
                if (rule.Repeat == "monthly" || rule.Repeat == "yearly")
                {
                    DateTime prior;
                    bool keepAnchor = existing != null && existing.Repeat == rule.Repeat &&
                        ReminderStore.TryParse(existing.DueLocal, out prior) && prior.Date == chosen.Date;
                    edited.RepeatDay = keepAnchor ? existing.RepeatDay ?? chosen.Day : chosen.Day;
                    if (rule.Repeat == "yearly")
                        edited.RepeatMonth = keepAnchor ? existing.RepeatMonth ?? chosen.Month : chosen.Month;
                }
                if (edited.Repeat == "once")
                    edited.OriginalDueLocal = existing != null && existing.Repeat == "once"
                        ? existing.OriginalDueLocal ?? existing.DueLocal : edited.DueLocal;
                ReminderStore.PreserveReminderIntent(edited, existing);
                return ReminderStore.IsValid(edited) ? edited : null;
            }
            catch (ArgumentOutOfRangeException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        // All plugin requests are executed on the UI dispatcher. The host rechecks
        // the live revision after IPC roundtrip, and never accepts arbitrary IDs
        // outside the current day's snapshot. No modal error dialog from a plugin.
        // The IPC request supplies a revision but cannot assert user consent
        // for a quiet-time override, crossing or multiple skips. Ask in the
        // host, then revalidate the same revision after the modal dispatcher.
        private PluginReminderResult ConfirmPluginReminderAction(PluginReminderAction request, CancellationToken cancel)
        {
            if (PluginProtocolSession.IsValidReminderAction(request) &&
                (request.Action == "skipDay" || request.Action == "reschedule"))
            {
                var rejected = new PluginReminderResult { Sequence = request.Sequence, Status = "rejected" };
                var now = DateTime.Now;
                var snapshot = CreatePluginReminderSnapshot(now);
                if (!snapshot.Available || snapshot.Revision != request.Revision)
                    return new PluginReminderResult { Sequence = request.Sequence, Status = "stale" };
                var today = BuildReminderPlan(_reminderDocument, now.Date, null, now).Days[0].Slots;
                foreach (var id in request.Ids)
                {
                    var slot = today.Find(x => ReminderWidgetEntryId(x) == id);
                    if (!CanMovePlanSlot(slot, now)) return rejected;
                    if (request.Action == "skipDay")
                    {
                        var selection = PrepareSelectedDaySkip(slot, now);
                        if (selection == null || !ConfirmDaySkip(ReminderDialogOwner(), selection)) return rejected;
                    }
                    else
                    {
                        DateTime when;
                        if (!ReminderStore.TryParse(request.DueLocal, out when) || when <= now ||
                            TimeZoneInfo.Local.IsInvalidTime(when)) return rejected;
                        string warning = MoveWarning(slot, when);
                        if (warning.Length > 0 && !ConfirmReminderAction(_remindersWindow,
                            slot.Expected.Title + Environment.NewLine + warning, UiLanguage.T("Перенести", "Reschedule")))
                            return rejected;
                    }
                    cancel.ThrowIfCancellationRequested();
                }
            }
            return ApplyPluginReminderAction(request);
        }

        private PluginReminderResult ApplyPluginReminderAction(PluginReminderAction request)
        {
            Dispatcher.VerifyAccess();
            var previous = _reminderDocument;
            var unavailable = new PluginReminderResult {
                Sequence = request == null ? 0 : request.Sequence, Status = "unavailable"
            };
            PluginReminderResult result;
            try
            {
                result = WithFreshReminderAction(delegate { return ApplyPluginReminderActionLocked(request); }, unavailable);
            }
            catch (Exception error) { ConfigStore.Log(error); result = unavailable; }
            if (result.Status == "ok" || !Object.ReferenceEquals(previous, _reminderDocument))
                RefreshReminderViewsAfterMutation();
            return result;
        }

        private PluginReminderResult ApplyPluginReminderActionLocked(PluginReminderAction request)
        {
            PluginReminderResult result = new PluginReminderResult
            {
                Sequence = request == null ? 0 : request.Sequence, Status = "invalid"
            };
            if (!PluginProtocolSession.IsValidReminderAction(request)) return result;
            DateTime now = DateTime.Now;
            PluginReminderSnapshot snapshot = CreatePluginReminderSnapshot(now);
            if (!snapshot.Available) { result.Status = "unavailable"; return result; }
            if (snapshot.Revision != request.Revision) { result.Status = "stale"; return result; }
            DateTime when = DateTime.MinValue;
            if (request.DueLocal != null && (!ReminderStore.TryParse(request.DueLocal, out when) || when <= now))
                return result;
            List<PluginReminderRow> targets = new List<PluginReminderRow>();
            if (request.Ids != null)
            {
                Dictionary<string, PluginReminderRow> allowed = new Dictionary<string, PluginReminderRow>(StringComparer.Ordinal);
                foreach (PluginReminderRow item in snapshot.Rows) allowed.Add(item.Id, item);
                foreach (string id in request.Ids)
                {
                    PluginReminderRow target;
                    if (!allowed.TryGetValue(id, out target)) return result;
                    targets.Add(target);
                }
            }
            if (request.Action == "create" || request.Action == "rename" || request.Action == "editSchedule")
            {
                ReminderDocument pending = _reminderDocument.Stage();
                ReminderItem edited;
                int index = -1;
                if (request.Action == "create")
                {
                    edited = BuildPluginReminderSchedule(request, null, when);
                    if (edited == null) return result;
                    pending.Reminders.Add(edited);
                }
                else
                {
                    PluginReminderRow selected = targets[0];
                    if (request.Action == "editSchedule" && selected.Schedule == null) return result;
                    if (request.Action == "rename" && selected.Projected) return result;
                    string targetId = selected.Projected ? selected.SeriesId : selected.Id;
                    index = pending.Reminders.FindIndex(delegate(ReminderItem candidate) { return candidate.Id == targetId; });
                    if (index < 0) return result;
                    ReminderItem target = pending.Reminders[index];
                    if (ReminderStore.IsInbox(target)) return result;
                    if (request.Action == "editSchedule")
                    {
                        if (!target.Active || !String.IsNullOrEmpty(target.ParentId) || target.PendingAlert) return result;
                        edited = BuildPluginReminderSchedule(request, target, when);
                        if (edited == null) return result;
                    }
                    else
                    {
                        // Rename a one-time occurrence, never implicitly rename a series.
                        if (target.Repeat != "once") return result;
                        edited = target.Copy();
                        edited.Title = request.Title.Trim();
                    }
                    pending.Reminders[index] = edited;
                }
                if (!ReminderStore.IsValid(edited)) return result;
                if (!SavePluginReminders(pending)) { result.Status = "rejected"; return result; }
                if (index < 0)
                {
                    _reminderDocument.Reminders.Add(edited);
                    result.CreatedId = edited.Id;
                }
                else _reminderDocument.Reminders[index].ApplyFrom(edited);
                result.Status = "ok";
                return result;
            }
            if (request.Action == "skipDay")
            {
                PluginReminderRow selected = targets[0];
                targets = RemainingSeriesToday(snapshot, selected);
                if (targets.Count == 0) return result;
            }
            result.Status = ApplyPluginOccurrenceActions(targets, request.Action == "skipDay" ? "skip" : request.Action, when, now) ? "ok" : "rejected";
            return result;
        }

        // Expand inside the host's revision-bound snapshot: even a 24-slot hourly
        // series is one atomic write; the IPC limit of 16 explicit IDs is unchanged.
        private static List<PluginReminderRow> RemainingSeriesToday(PluginReminderSnapshot snapshot, PluginReminderRow selected)
        {
            List<PluginReminderRow> result = new List<PluginReminderRow>();
            if (selected == null || selected.Completed || selected.Skipped || String.IsNullOrEmpty(selected.SeriesId))
                return result;
            foreach (PluginReminderRow row in snapshot.Rows)
                if (row.SeriesId == selected.SeriesId && !row.Completed && !row.Skipped &&
                    row.DueLocal != null && selected.DueLocal != null && row.DueLocal.Length >= 10 &&
                    selected.DueLocal.Length >= 10 && row.DueLocal.Substring(0, 10) == selected.DueLocal.Substring(0, 10) &&
                    String.CompareOrdinal(row.DueLocal, selected.DueLocal) >= 0)
                    result.Add(row);
            return result;
        }

        internal static bool HasOtherSeriesTasksToday(PluginReminderSnapshot snapshot, string id)
        {
            if (snapshot == null || !snapshot.Available || snapshot.Rows == null) return false;
            PluginReminderRow selected = Array.Find(snapshot.Rows, delegate(PluginReminderRow row) { return row.Id == id; });
            return RemainingSeriesToday(snapshot, selected).Count > 1;
        }

        private bool SkipReminderFromAlert(string id, bool wholeDay)
        {
            DateTime now = DateTime.Now;
            var slot = AlertSlot(id, now);
            if (slot == null || !slot.Expected.PendingAlert) return false;
            if (!wholeDay) return ApplyReminderTaskActionsCore(new[] { slot.Expected }, "skip", DateTime.MinValue, true, slot);
            var current = PrepareSelectedDaySkip(slot, now);
            if (current == null) return false;
            if (!ConfirmDaySkip(_reminderAlertWindow, current)) return true;
            return ApplySelectedDaySkip(current, DateTime.Now);
        }

        // Capture on the dispatcher; the plugin worker receives only immutable DTOs.
        // Retain IPC compatibility with existing plugins without exposing closed slots.
        private PluginHistoryResult CreatePluginHistoryResult(PluginHistoryQuery query, DateTime now)
        {
            return new PluginHistoryResult { Sequence = query.Sequence, Status = "unavailable" };
        }

        private PluginReminderSnapshot CreatePluginReminderSnapshot(DateTime now)
        {
            Dispatcher.VerifyAccess();
            string date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            PluginReminderSnapshot snapshot = new PluginReminderSnapshot
            {
                Date = date, Available = _remindersCanSave && _reminderDocument != null,
                Revision = date + ":unavailable", Rows = new PluginReminderRow[0]
            };
            if (!snapshot.Available) return snapshot;
            HashSet<string> storedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (ReminderItem item in _reminderDocument.Reminders)
            {
                if (item == null || String.IsNullOrWhiteSpace(item.Id) || !storedIds.Add(item.Id))
                {
                    snapshot.Available = false;
                    return snapshot;
                }
            }
            List<PluginReminderRow> rows = new List<PluginReminderRow>();
            HashSet<string> visibleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (ReminderItem item in _reminderDocument.Reminders)
            {
                DateTime due;
                if (!ReminderStore.TryParse(item.DueLocal, out due)) continue;
                if (!ParentAllowsDelivery(item) || item.AwaitingRestoreCheck || ReminderStore.IsTaskClosed(item)) continue;
                bool recurring = item.Repeat != "once";
                if (!recurring && due.Date != now.Date) continue;
                if (recurring && (!item.Active || due.Date > now.Date)) continue;
                if (item.Id.Length > 128 || item.Id.IndexOf('\0') >= 0 ||
                    String.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 200 || item.Title.IndexOf('\0') >= 0 ||
                    (item.ParentId != null && (String.IsNullOrWhiteSpace(item.ParentId) || item.ParentId.Length > 128 || item.ParentId.IndexOf('\0') >= 0)))
                {
                    snapshot.Available = false;
                    return snapshot;
                }
                PluginReminderSchedule schedule = null;
                if (item.Active && String.IsNullOrEmpty(item.ParentId) && !item.PendingAlert)
                {
                    PluginReminderSchedule candidate = new PluginReminderSchedule
                    {
                        Repeat = item.Repeat,
                        RepeatHours = item.Repeat == "hourly" ? (int?)ReminderStore.HourlyInterval(item) : null,
                        RepeatWeekdays = item.Repeat == "custom_weekdays" ? item.RepeatWeekdays : null,
                        QuietStartHour = item.QuietHoursEnabled ? item.QuietStartHour : null,
                        QuietEndHour = item.QuietHoursEnabled ? item.QuietEndHour : null
                    };
                    if (PluginProtocolSession.IsValidReminderSchedule(candidate)) schedule = candidate;
                }
                if (!recurring)
                {
                    if (!visibleIds.Add(item.Id)) { snapshot.Available = false; return snapshot; }
                    rows.Add(new PluginReminderRow { Id = item.Id, Title = item.Title, DueLocal = item.DueLocal,
                        Repeat = item.Repeat, Scheduled = item.Active, Completed = ReminderStore.IsTaskCompleted(item), Skipped = item.TaskSkipped,
                        SeriesId = item.ParentId, Schedule = schedule });
                    continue;
                }
                foreach (DateTime slot in ProjectReminderSlots(item, now.Date))
                {
                    string id = ReminderStore.OccurrenceId(item, slot);
                    // A detached/fired row owns this identity regardless of its moved date.
                    if (storedIds.Contains(id)) continue;
                    if (!visibleIds.Add(id)) { snapshot.Available = false; return snapshot; }
                    rows.Add(new PluginReminderRow { Id = id, Title = item.Title, DueLocal = ReminderStore.ToValue(slot),
                        Repeat = item.Repeat, Scheduled = true, Projected = true, SeriesId = item.Id,
                        Schedule = schedule });
                    // Only the first visible projected slot offers explicit series editing.
                    schedule = null;
                }
            }
            rows.Sort(delegate(PluginReminderRow left, PluginReminderRow right)
            {
                int order = String.CompareOrdinal(left.DueLocal, right.DueLocal);
                return order != 0 ? order : String.CompareOrdinal(left.Id, right.Id);
            });
            // Include all stored states in the revision, even a newly created future
            // reminder or a changed parent outside today's view. No raw rows outside
            // the requested date are sent, and no hash/text is persisted or logged.
            using (MemoryStream stream = new MemoryStream())
            using (System.Security.Cryptography.SHA256 hash = System.Security.Cryptography.SHA256.Create())
            {
                new DataContractJsonSerializer(typeof(ReminderItem[])).WriteObject(stream, _reminderDocument.Reminders.ToArray());
                snapshot.Revision = date + ":" + Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
            }
            snapshot.Rows = rows.ToArray();
            return snapshot;
        }

        private void RefreshOpenAlerts(bool saved)
        {
            try
            {
                if (_refreshOpenReminderAlert != null) _refreshOpenReminderAlert();
                _retryReminderAlertRefresh = false;
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                bool warn = saved && !_retryReminderAlertRefresh;
                _retryReminderAlertRefresh = true;
                if (warn) MessageBox.Show(_remindersWindow ?? this,
                    UiLanguage.T("Изменение сохранено. Повторно синхронизируем уведомления.",
                        "Change saved. Retrying notification updates."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RefreshReminderViewsAfterMutation()
        {
            // Keep the parallel pending queues aligned; never display an obsolete
            // notification after another window completed, moved or removed it.
            for (int i = _pendingReminderIds.Count - 1; i >= 0; i--)
            {
                string id = _pendingReminderIds[i];
                ReminderItem item = _reminderDocument.Reminders.Find(delegate(ReminderItem row) { return row.Id == id; });
                if (item != null && !item.AwaitingRestoreCheck && item.PendingAlert &&
                    ParentAllowsDelivery(item) && !ReminderStore.IsTaskCompleted(item))
                {
                    _pendingReminderNames[i] = item.Title;
                    continue;
                }
                _pendingReminderIds.RemoveAt(i);
                _pendingReminderNames.RemoveAt(i);
            }
            RefreshOpenAlerts(true);
            UpdateReminderChip();
            UpdateReminderList();
        }

        private static int[] ReminderQuickIntervals(AppConfig settings)
        {
            int[] configured = settings == null ? null : settings.SnoozeQuickMinutes;
            if (configured == null || configured.Length != 3) return new int[] { 10, 30, 60 };
            for (int i = 0; i < configured.Length; i++)
                if (configured[i] < 1 || configured[i] > 10080) return new int[] { 10, 30, 60 };
            return (int[])configured.Clone();
        }

        private static string SnoozeDurationText(int minutes)
        {
            if (minutes % 1440 == 0) return (minutes / 1440) + UiLanguage.T(" дн.", " d");
            if (minutes % 60 == 0) return (minutes / 60) + UiLanguage.T(" ч.", " h");
            return minutes + UiLanguage.T(" мин.", " min");
        }

        private int? ShowCustomSnoozeInterval(Window owner)
        {
            Window dialog = NewReminderWindow(UiLanguage.T("Свой интервал", "Custom interval"), 410, 255);
            dialog.Owner = owner;
            StackPanel root = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = root;
            root.Children.Add(Text(UiLanguage.T("Отложить на", "Snooze for"), 16, WhiteBrush));
            TextBox amount = new TextBox { Text = "10", MinHeight = 35,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 0, 8) };
            root.Children.Add(amount);
            ComboBox unit = new ComboBox { MinHeight = 35 };
            unit.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Минут", "Minutes"), Tag = 1 });
            unit.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Часов", "Hours"), Tag = 60 });
            unit.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Дней", "Days"), Tag = 1440 });
            unit.SelectedIndex = 0;
            root.Children.Add(unit);
            TextBlock validation = Text(UiLanguage.T("Максимум 7 дней.", "Maximum 7 days."), 11, MutedBrush);
            validation.Margin = new Thickness(0, 8, 0, 7);
            root.Children.Add(validation);
            WrapPanel controls = new WrapPanel();
            root.Children.Add(controls);
            int? chosen = null;
            Button ok = ActionButton(UiLanguage.T("Отложить", "Snooze"), true);
            ok.IsDefault = true;
            ok.Click += delegate
            {
                int value;
                int multiplier = (int)((ComboBoxItem)unit.SelectedItem).Tag;
                if (!Int32.TryParse(amount.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) ||
                    value < 1 || value > 10080 / multiplier)
                {
                    validation.Text = UiLanguage.T("Укажи положительное число: максимум 7 дней.", "Enter a positive number: maximum 7 days.");
                    validation.Foreground = FluentUi.Amber;
                    return;
                }
                chosen = value * multiplier;
                dialog.DialogResult = true;
            };
            controls.Children.Add(ok);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            controls.Children.Add(cancel);
            return dialog.ShowDialog() == true ? chosen : null;
        }

        private void ConfigureQuickSnoozeIntervals(Window owner)
        {
            Window dialog = NewReminderWindow(UiLanguage.T("Быстрые интервалы", "Quick intervals"), 420, 325);
            dialog.Owner = owner;
            DockPanel layout = new DockPanel { Margin = new Thickness(20) };
            dialog.Content = layout;
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            layout.Children.Add(actions);
            StackPanel panel = new StackPanel();
            ScrollViewer intervalScroll = new ScrollViewer { Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(intervalScroll);
            layout.Children.Add(intervalScroll);
            panel.Children.Add(Text(UiLanguage.T("Три кнопки в окне напоминания (в минутах)", "Three buttons in the reminder window (minutes)"), 13, WhiteBrush));
            int[] current = ReminderQuickIntervals(_config);
            TextBox[] boxes = new TextBox[3];
            for (int i = 0; i < 3; i++)
            {
                boxes[i] = new TextBox { Text = current[i].ToString(CultureInfo.InvariantCulture),
                    MinHeight = 34, MaxLength = 5, VerticalContentAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 7, 0, 0) };
                panel.Children.Add(boxes[i]);
            }
            TextBlock error = Text(UiLanguage.T("Допустимый интервал: от 1 минуты до 7 дней.", "Allowed interval: 1 minute to 7 days."), 11, MutedBrush);
            error.Margin = new Thickness(0, 10, 0, 8);
            panel.Children.Add(error);
            Button save = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            save.Click += delegate
            {
                int[] values = new int[3];
                for (int i = 0; i < 3; i++)
                {
                    if (!Int32.TryParse(boxes[i].Text, NumberStyles.None, CultureInfo.InvariantCulture, out values[i]) ||
                        values[i] < 1 || values[i] > 10080)
                    {
                        error.Text = UiLanguage.T("Каждая кнопка: от 1 до 10080 минут.", "Each button: 1 to 10080 minutes.");
                        error.Foreground = FluentUi.Amber;
                        return;
                    }
                }
                AppConfig pending = _config.Copy();
                pending.SnoozeQuickMinutes = values;
                if (SaveConfigChanges(pending)) dialog.DialogResult = true;
            };
            actions.Children.Add(save);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.Click += delegate { dialog.DialogResult = false; };
            actions.Children.Add(cancel);
            dialog.ShowDialog();
        }

        private void ShowDueReminderAlert()
        {
            if (_reminderAlertWindow != null && !_notificationsMuted) return;
            if (_pendingReminderIds.Count == 0) return;
            // Decide what may be displayed only at actual delivery. Pending
            // snoozes may not bypass quiet hours after a restart.
            DateTime now = DateTime.Now;
            List<string> titles = new List<string>();
            List<string> ids = new List<string>();
            List<string> suppressed = new List<string>();
            for (int i = 0; i < _pendingReminderIds.Count; i++)
            {
                string id = _pendingReminderIds[i];
                ReminderItem occurrence = _reminderDocument.Reminders.Find(
                    delegate(ReminderItem item) { return item != null && item.Id == id; });
                if (_dismissedReminderAlertIds.Contains(id)) continue;
                if (SnoozedAlertInQuietHours(occurrence, now)) continue;
                if (occurrence == null || occurrence.AwaitingRestoreCheck || !occurrence.PendingAlert ||
                    !ParentAllowsDelivery(occurrence) || ReminderStore.IsTaskCompleted(occurrence)) continue;
                if (SuppressHourlyAlert(occurrence, now)) suppressed.Add(id);
                else
                {
                    ids.Add(id);
                    titles.Add(_pendingReminderNames[i]);
                }
            }
            _pendingReminderNames.Clear();
            _pendingReminderIds.Clear();
            // Preserve the established policy for obsolete automatic hourly events.
            if (suppressed.Count > 0) AcknowledgeReminderAlert(suppressed);
            if (ids.Count == 0)
            {
                UpdateReminderList();
                return;
            }
            if (_notificationsMuted)
            {
                // Suppress delivery, never complete or skip the task. The
                // committed pending occurrence remains actionable in the list.
                _dismissedReminderAlertIds.UnionWith(ids);
                UpdateReminderList();
                return;
            }
            _openReminderAlertIds.UnionWith(ids);
            // A card belongs to one delivery of one exact occurrence. A rename
            // is harmless, but a changed schedule/deadline must not let an old
            // button act on a newly delivered version of the same record.
            var alertTargets = new Dictionary<string, ReminderItem>(StringComparer.Ordinal);
            foreach (string alertId in ids)
            {
                var row = _reminderDocument.Reminders.Find(x => x.Id == alertId);
                if (row != null) alertTargets[alertId] = row.Copy();
            }
            Func<string,bool> currentAlert = delegate(string alertId)
            {
                var row = _reminderDocument.Reminders.Find(x => x.Id == alertId);
                ReminderItem target;
                return row != null && !ReminderStore.IsInbox(row) && alertTargets.TryGetValue(alertId,out target) &&
                    row.ScheduleEpoch == target.ScheduleEpoch && row.ParentId == target.ParentId &&
                    row.OriginalDueLocal == target.OriginalDueLocal && row.DueLocal == target.DueLocal &&
                    row.PendingAlert && !row.AwaitingRestoreCheck && ParentAllowsDelivery(row) &&
                    !ReminderStore.IsTaskClosed(row);
            };
            PlayNotificationSound(NotificationKind.Reminder);
            try
            {
                DeliverNotification(new NotificationRequest(NotificationKind.Reminder, 8000,
                    UiLanguage.T("AppShelf · Напоминание", "AppShelf · Reminder"),
                    titles.Count == 1 ? titles[0] : UiLanguage.T("Сработало напоминаний: ", "Reminders triggered: ") + titles.Count,
                    ids.ToArray()), false);
            }
            catch (Exception error) { ConfigStore.Log(error); }

            Window dialog = NewReminderWindow(UiLanguage.T("Напоминания", "Reminders"),
                ids.Count == 1 ? 510 : 630, ids.Count == 1 ? 355 : 505);
            _reminderAlertWindow = dialog;
            dialog.Topmost = true;
            // Opening the planner or its existing move picker must not leave
            // this popup covering the new view. Returning to the popup restores
            // its normal topmost behaviour.
            dialog.Activated += delegate { dialog.Topmost = true; };
            dialog.ShowInTaskbar = true;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            DockPanel layout = new DockPanel { Margin = new Thickness(20) };
            dialog.Content = layout;

            TextBlock header = Text(ids.Count == 1 ? UiLanguage.T("Время напоминания", "Reminder due") :
                UiLanguage.T("Сработало напоминаний: ", "Reminders triggered: ") + ids.Count, 21, WhiteBrush);
            header.FontWeight = FontWeights.Bold;
            header.Margin = new Thickness(0, 0, 0, 13);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);

            TextBlock hint = Text(UiLanguage.T("Закрытие окна сохранит необработанные напоминания до следующего запуска.", "Closing the window retains unprocessed reminders until the next launch."),
                11, MutedBrush);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 12, 0, 0);
            DockPanel.SetDock(hint, Dock.Bottom);
            layout.Children.Add(hint);

            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            FluentUi.StyleSettingsScroll(scroll);
            layout.Children.Add(scroll);
            StackPanel rows = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            scroll.Content = rows;

            // Remove only the processed item from the displayed batch. The original
            // recurring parent is never modified by this presentation code.
            Action<string, Border> completed = delegate(string id, Border card)
            {
                ids.Remove(id);
                _openReminderAlertIds.Remove(id);
                rows.Children.Remove(card);
                UpdateReminderList();
                if (ids.Count == 0) dialog.Close();
            };

            Dictionary<string, Border> alertCards = new Dictionary<string, Border>(StringComparer.Ordinal);
            Dictionary<string, Button> skipButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
            Dictionary<string, Button> skipDayButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
            var refreshIntervals = new Dictionary<string, Action>(StringComparer.Ordinal);
            Action<string, PluginReminderSnapshot> updateSkipOptions = delegate(string id, PluginReminderSnapshot snapshot)
            {
                bool other = HasOtherSeriesTasksToday(snapshot, id);
                skipButtons[id].Content = other ? UiLanguage.T("Пропустить срабатывание", "Skip occurrence") : UiLanguage.T("Пропустить", "Skip");
                skipDayButtons[id].Visibility = other ? Visibility.Visible : Visibility.Collapsed;
            };
            PluginReminderSnapshot initialSkipSnapshot = CreatePluginReminderSnapshot(DateTime.Now);
            _refreshOpenReminderAlert = delegate
            {
                PluginReminderSnapshot snapshot = CreatePluginReminderSnapshot(DateTime.Now);
                foreach (string id in ids.ToArray())
                {
                    ReminderItem item = _reminderDocument.Reminders.Find(delegate(ReminderItem row) { return row.Id == id; });
                    if (item == null || !currentAlert(id) || !ParentAllowsDelivery(item) || ReminderStore.IsTaskCompleted(item))
                        completed(id, alertCards[id]);
                    else { updateSkipOptions(id, snapshot); refreshIntervals[id](); }
                }
            };
            for (int i = 0; i < ids.Count; i++)
            {
                string occurrenceId = ids[i];
                string title = titles[i];
                Border card = new Border
                {
                    Background = FluentUi.Surface,
                    BorderBrush = FluentUi.BorderColor,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(13),
                    Margin = new Thickness(0, 0, 0, 9)
                };
                rows.Children.Add(card);
                alertCards.Add(occurrenceId, card);
                card.Tag = occurrenceId;
                System.Windows.Automation.AutomationProperties.SetAutomationId(card, "reminder-alert-occurrence");
                StackPanel panel = new StackPanel();
                card.Child = panel;
                TextBlock message = Text(title, 14, WhiteBrush);
                message.FontWeight = FontWeights.SemiBold;
                message.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(message);
                TextBlock deadline = Text("", 12, MutedBrush);
                deadline.TextWrapping = TextWrapping.Wrap;
                deadline.Margin = new Thickness(0, 4, 0, 0);
                System.Windows.Automation.AutomationProperties.SetAutomationId(deadline, "reminder-alert-deadline");
                panel.Children.Add(deadline);

                WrapPanel buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                panel.Children.Add(buttons);
                Button done = ActionButton(UiLanguage.T("Готово", "Done"), true);
                done.Margin = new Thickness(0, 0, 9, 7);
                done.Click += delegate
                {
                    if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId)) return;
                    if (!CompleteReminderTask(occurrenceId))
                    {
                        MessageBox.Show(dialog,
                            UiLanguage.T("Не удалось сохранить подтверждение напоминания. Повтори действие.", "Could not save reminder acknowledgment. Try again."),
                            UiLanguage.T("AppShelf — напоминания", "AppShelf — Reminders"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                };
                buttons.Children.Add(done);

                Button skip = ActionButton(UiLanguage.T("Пропустить", "Skip"), false);
                skip.Margin = new Thickness(0, 0, 9, 7);
                skip.Click += delegate
                {
                    if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId)) return;
                    if (!SkipReminderFromAlert(occurrenceId, false))
                        MessageBox.Show(dialog, UiLanguage.T("Не удалось пропустить дело.", "Could not skip task."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                buttons.Children.Add(skip);
                skipButtons.Add(occurrenceId, skip);
                Button skipDay = ActionButton(UiLanguage.T("Пропустить до конца дня", "Skip for rest of today"), false);
                skipDay.Margin = new Thickness(0, 0, 9, 7);
                skipDay.Click += delegate
                {
                    if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId)) return;
                    if (!SkipReminderFromAlert(occurrenceId, true))
                        MessageBox.Show(dialog, UiLanguage.T("Не удалось пропустить дела на сегодня.", "Could not skip today's tasks."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                buttons.Children.Add(skipDay);
                skipDayButtons.Add(occurrenceId, skipDay);
                updateSkipOptions(occurrenceId, initialSkipSnapshot);

                var options = new WrapPanel();
                buttons.Children.Add(options);
                Action rebuild = delegate
                {
                    // A context menu can be open when a peer changes the
                    // occurrence. Do not leave its stale captured actions visible.
                    foreach (UIElement option in options.Children)
                    {
                        var prior = option as Button;
                        if (prior != null && prior.ContextMenu != null) prior.ContextMenu.IsOpen = false;
                    }
                    options.Children.Clear();
                    var clock = DateTime.Now;
                    var slot = AlertSlot(occurrenceId, clock);
                    if (slot == null) return;
                    // All labels (including quick-action tooltips) use the same
                    // live snapshot, not the title captured when delivery began.
                    message.Text = slot.Expected.Title;
                    deadline.Text = AlertDeadlineLabel(slot, clock);
                    Action<int, DateTime> apply = delegate(int minutes, DateTime shown)
                    {
                        if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId) || !CommitAlertSnooze(slot, minutes, shown))
                            MessageBox.Show(dialog, ChangedTaskMessage(), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                    };
                    foreach (int value in ReminderQuickIntervals(_config))
                    {
                        int interval = value;
                        DateTime target;
                        if (!TryPlanSnoozeTarget(slot, interval, clock, out target)) continue;
                        Button button = ActionButton(SnoozeLabel(interval, target), false);
                        button.ToolTip = UiLanguage.T("Отложить только «", "Snooze only «") + slot.Expected.Title + "» · " +
                            SnoozeLabel(interval, target);
                        button.Margin = new Thickness(0, 0, 6, 7);
                        button.Click += delegate { apply(interval, target); };
                        options.Children.Add(button);
                    }
                    var menu = ReminderPlanMenu();
                    AddPlanMenuItem(menu, "alert-open", UiLanguage.T("Открыть срабатывание", "Open occurrence"),
                        delegate
                        {
                            if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId)) return;
                            OpenReminderAlertOccurrence(occurrenceId);
                        });
                    if (CanMovePlanSlot(slot, clock))
                        AddPlanMenuItem(menu, "alert-move", UiLanguage.T("Перенести…", "Move…"),
                            delegate
                            {
                                if (!ids.Contains(occurrenceId) || !currentAlert(occurrenceId) ||
                                    !CanMovePlanSlot(slot, DateTime.Now)) return;
                                dialog.Topmost = false;
                                try { OpenMovePicker(slot.Expected, slot, true); }
                                finally
                                {
                                    // A successful move may close the last card.
                                    // Keep any remaining cards available as before.
                                    if (dialog.IsVisible) { dialog.Topmost = true; dialog.Activate(); }
                                }
                            });
                    var presets = PlanIntervals();
                    presets.UnionWith(new[] { 120, 180, 360, 720, 1440, _config.SnoozeLastMinutes });
                    foreach (int value in presets)
                    {
                        int interval = value;
                        DateTime target;
                        if (!TryPlanSnoozeTarget(slot, interval, clock, out target)) continue;
                        AddPlanMenuItem(menu, "alert-" + interval, SnoozeLabel(interval, target),
                            delegate { apply(interval, target); });
                    }
                    DateTime earliest;
                    if (TryPlanSnoozeTarget(slot, 1, clock, out earliest))
                        AddPlanMenuItem(menu, "custom", UiLanguage.T("Свой интервал…", "Custom interval…"), delegate
                        {
                            int? chosen = ShowCustomSnoozeInterval(dialog);
                            if (!chosen.HasValue) return;
                            DateTime target;
                            if (!TryPlanSnoozeTarget(slot, chosen.Value, DateTime.Now, out target))
                            {
                                MessageBox.Show(dialog, UiLanguage.T("Интервал недоступен. Выберите другой срок.",
                                    "Interval unavailable. Choose another time."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }
                            if (ConfirmReminderAction(dialog, SnoozeLabel(chosen.Value, target), UiLanguage.T("Отложить", "Snooze")))
                                apply(chosen.Value, target);
                        });
                    AddPlanMenuItem(menu, "configure", UiLanguage.T("Настроить быстрые кнопки…", "Configure quick buttons…"),
                        delegate { ConfigureQuickSnoozeIntervals(dialog); });
                    Button more = ActionButton(UiLanguage.T("Ещё…", "More…"), false);
                    more.Margin = new Thickness(0, 0, 0, 7);
                    more.ContextMenu = menu;
                    more.Click += delegate { menu.PlacementTarget = more; menu.IsOpen = true; };
                    options.Children.Add(more);
                };
                refreshIntervals.Add(occurrenceId, rebuild);
                rebuild();
            }

            dialog.Closed += delegate
            {
                // Closing the window, including its X button, is not an
                // acknowledgement. Do not re-open dismissed items every ten
                // seconds; pendingAlert on disk causes replay on next startup.
                if (!_remindersShuttingDown)
                    foreach (string id in ids) _dismissedReminderAlertIds.Add(id);
                foreach (string id in ids) _openReminderAlertIds.Remove(id);
                _reminderAlertWindow = null;
                _refreshOpenReminderAlert = null;
                UpdateReminderList();
                if (_pendingReminderIds.Count > 0)
                    Dispatcher.BeginInvoke(new Action(ShowDueReminderAlert));
            };
            dialog.Show();
            dialog.Activate();
        }

        private static void ConfigureReminderTimes(Window owner, List<ReminderQuickTime> settings)
        {
            // Work on a second draft. Accepting this window still requires saving Settings.
            var draft = new List<ReminderQuickTime>(settings);
            Window choiceWindow = NewReminderWindow(UiLanguage.T("Быстрый выбор времени", "Quick times"), 448, 510);
            choiceWindow.Owner = owner;
            var panel = new StackPanel { Margin = new Thickness(18) };
            choiceWindow.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new ListBox { Name = "QuickTimeList", Height = 216,
                Background = TileBrush, Foreground = WhiteBrush, BorderBrush = StrokeBrush,
                Margin = new Thickness(0, 0, 0, 10) };
            System.Windows.Automation.AutomationProperties.SetName(list,
                UiLanguage.T("Кнопки в редакторе", "Buttons in the editor"));
            panel.Children.Add(list);
            var tools = new WrapPanel();
            Button add = ActionButton(UiLanguage.T("Добавить", "Add"), false);
            Button edit = ActionButton(UiLanguage.T("Изменить", "Edit"), false);
            Button remove = ActionButton(UiLanguage.T("Удалить", "Remove"), false);
            Button up = ActionButton("↑", false);
            Button down = ActionButton("↓", false);
            up.ToolTip = UiLanguage.T("Переместить выше", "Move up");
            down.ToolTip = UiLanguage.T("Переместить ниже", "Move down");
            System.Windows.Automation.AutomationProperties.SetName(up, (string)up.ToolTip);
            System.Windows.Automation.AutomationProperties.SetName(down, (string)down.ToolTip);
            Button reset = ActionButton(UiLanguage.T("Восстановить стандартные", "Restore defaults"), false);
            foreach (Button button in new[] { add, edit, remove, up, down, reset }) tools.Children.Add(button);
            panel.Children.Add(tools);
            TextBlock hint = Text(UiLanguage.T("Удалите все кнопки, чтобы скрыть быстрый выбор. Изменения применятся после сохранения настроек.",
                "Remove all buttons to hide quick times. Changes take effect when you save settings."), 12, MutedBrush);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 6, 0, 14);
            panel.Children.Add(hint);
            var actions = new WrapPanel();
            Button accept = ActionButton(UiLanguage.T("Готово", "Done"), true);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            actions.Children.Add(accept);
            actions.Children.Add(cancel);
            panel.Children.Add(actions);
            Action update = delegate
            {
                int i = list.SelectedIndex;
                edit.IsEnabled = remove.IsEnabled = i >= 0;
                up.IsEnabled = i > 0;
                down.IsEnabled = i >= 0 && i + 1 < draft.Count;
            };
            Action<int> refresh = delegate(int index)
            {
                list.Items.Clear();
                foreach (var choice in draft) list.Items.Add(choice.Label);
                list.SelectedIndex = Math.Min(index, draft.Count - 1);
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
                update();
            };
            Action<int> move = delegate(int step)
            {
                int i = list.SelectedIndex;
                var choice = draft[i];
                draft.RemoveAt(i);
                draft.Insert(i + step, choice);
                refresh(i + step);
            };
            up.Click += delegate { move(-1); };
            down.Click += delegate { move(1); };
            list.SelectionChanged += delegate { update(); };
            add.Click += delegate
            {
                if (EditQuickTime(choiceWindow, draft, -1)) refresh(draft.Count - 1);
            };
            edit.Click += delegate
            {
                int i = list.SelectedIndex;
                if (EditQuickTime(choiceWindow, draft, i)) refresh(i);
            };
            remove.Click += delegate
            {
                int i = list.SelectedIndex;
                draft.RemoveAt(i);
                refresh(i);
            };
            reset.Click += delegate { draft = ReminderQuickTime.Read(null); refresh(0); };
            accept.Click += delegate { choiceWindow.DialogResult = true; };
            refresh(0);
            if (choiceWindow.ShowDialog() != true) return;
            settings.Clear();
            settings.AddRange(draft);
        }

        private static bool EditQuickTime(Window owner, List<ReminderQuickTime> draft, int index)
        {
            var original = index < 0 ? new ReminderQuickTime { Kind = "at", Minutes = 540 } : draft[index];
            Window editor = NewReminderWindow(UiLanguage.T("Кнопка времени", "Time shortcut"), 400, 284);
            editor.Owner = owner;
            var panel = new StackPanel { Margin = new Thickness(18) };
            editor.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var kinds = new[] { "at", "after", "tomorrow" };
            var kind = new ComboBox { MinHeight = 34, Margin = new Thickness(0, 0, 0, 10) };
            kind.Items.Add(UiLanguage.T("Время выбранного дня", "Time on the selected date"));
            kind.Items.Add(UiLanguage.T("Через указанное число минут", "Minutes from now"));
            kind.Items.Add(UiLanguage.T("Время завтра", "Time tomorrow"));
            kind.SelectedIndex = Array.IndexOf(kinds, original.Kind);
            System.Windows.Automation.AutomationProperties.SetName(kind, UiLanguage.T("Тип кнопки", "Shortcut type"));
            panel.Children.Add(kind);
            var clock = new ReminderTimePicker(DateTime.Today.AddMinutes(original.Kind == "after" ? 540 : original.Minutes));
            panel.Children.Add(clock);
            var interval = new TextBox { Text = original.Kind == "after" ? original.Minutes.ToString() : "15" };
            System.Windows.Automation.AutomationProperties.SetName(interval, UiLanguage.T("Минуты", "Minutes"));
            panel.Children.Add(interval);
            var feedback = Text("", 13, MutedBrush);
            feedback.Margin = new Thickness(0, 8, 0, 12);
            feedback.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(feedback);
            var actions = new WrapPanel();
            Button ok = ActionButton(UiLanguage.T("Применить", "Apply"), true);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            actions.Children.Add(ok);
            actions.Children.Add(cancel);
            panel.Children.Add(actions);
            ReminderQuickTime candidate = null;
            Action validate = delegate
            {
                if (kind.SelectedIndex < 0) return;
                bool relative = kind.SelectedIndex == 1;
                interval.Visibility = relative ? Visibility.Visible : Visibility.Collapsed;
                clock.Visibility = relative ? Visibility.Collapsed : Visibility.Visible;
                TimeSpan value;
                int minutes;
                if (relative)
                    Int32.TryParse(interval.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes);
                else minutes = clock.TryReadTime(out value) ? (int)value.TotalMinutes : -1;
                candidate = new ReminderQuickTime { Kind = kinds[kind.SelectedIndex], Minutes = minutes };
                bool duplicate = draft.Exists(x => x != original && x.Kind == candidate.Kind && x.Minutes == minutes);
                ok.IsEnabled = candidate.Valid && !duplicate;
                feedback.Foreground = ok.IsEnabled ? AccentBrush : FluentUi.Amber;
                feedback.Text = duplicate ? UiLanguage.T("Такая кнопка уже есть", "Shortcut already exists") :
                    candidate.Valid ? candidate.Label : relative ?
                    UiLanguage.T("Введите целое число минут больше нуля", "Enter a positive whole number of minutes") :
                    UiLanguage.T("Укажите время от 00:00 до 23:59", "Enter a time from 00:00 to 23:59");
            };
            kind.SelectionChanged += delegate { validate(); };
            interval.TextChanged += delegate { validate(); };
            clock.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(delegate { validate(); }));
            ok.Click += delegate { validate(); if (ok.IsEnabled) editor.DialogResult = true; };
            validate();
            if (editor.ShowDialog() != true) return false;
            if (index < 0) draft.Add(candidate);
            else draft[index] = candidate;
            return true;
        }

        private static Window NewReminderWindow(string title, double width, double height)
        {
            Window dialog = new Window
            {
                Title = "AppShelf — " + title, Width = width, Height = height,
                MinWidth = 390, MinHeight = 240, Background = BackgroundBrush,
                Foreground = WhiteBrush, FontFamily = new FontFamily("Segoe UI"),
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            FluentUi.PrepareWindow(dialog);
            FluentUi.StyleReminderInputs(dialog);
            return dialog;
        }


        private bool ConfirmReminderAction(Window owner, string message, string buttonText)
        {
            bool deleting = buttonText == UiLanguage.T("Удалить", "Delete");
            Window dialog = NewReminderWindow(UiLanguage.T("Подтверждение", "Confirmation"), deleting ? 480 : 440, deleting ? 350 : 255);
            dialog.Owner = owner ?? this;
            dialog.MinWidth = 390;
            if (deleting) dialog.MinHeight = 330;
            DockPanel body = new DockPanel { Margin = new Thickness(21) };
            dialog.Content = body;
            WrapPanel actions = new WrapPanel();
            DockPanel.SetDock(actions, Dock.Bottom);
            body.Children.Add(actions);
            TextBlock prompt = Text(message, 15, WhiteBrush);
            prompt.TextWrapping = TextWrapping.Wrap;
            prompt.Margin = new Thickness(0, 5, 0, 18);
            ScrollViewer promptScroll = new ScrollViewer { Content = prompt,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(promptScroll);
            body.Children.Add(promptScroll);
            Button confirm = ActionButton(buttonText, true);
            if (deleting) confirm.Background = confirm.BorderBrush = FluentUi.Brush("#FFB0AD");
            confirm.Width = 96;
            confirm.Height = 38;
            confirm.Margin = new Thickness(0, 0, 8, 0);
            confirm.Click += delegate { dialog.DialogResult = true; };
            actions.Children.Add(confirm);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.Width = 96;
            cancel.Height = 38;
            cancel.Margin = new Thickness(0);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            actions.Children.Add(cancel);
            return dialog.ShowDialog() == true;
        }

        private static Button ReminderNavigationTab(string label, bool stretch = false, Dock? indicator = null)
        {
            // The active page is a navigation state, not a disabled command.
            Button tab = new Button { Content = label, Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent, BorderThickness = indicator == Dock.Left
                    ? new Thickness(2, 0, 0, 0) : new Thickness(0, 0, 0, 3),
                Foreground = MutedBrush, FontWeight = FontWeights.SemiBold, FontSize = 13,
                Padding = new Thickness(10, 5, 10, 5), MinHeight = 34,
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 4, 0) };
            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            FrameworkElementFactory frame = new FrameworkElementFactory(typeof(Border));
            frame.Name = "TabChrome";
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            frame.SetValue(UIElement.IsHitTestVisibleProperty, false);
            frame.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            root.AppendChild(frame);
            if (indicator.HasValue)
            {
                // Keep both selection lines separate from the rounded background.
                // TabContentHost reserves their space, even when unselected.
                FrameworkElementFactory line = new FrameworkElementFactory(typeof(Border));
                line.Name = "TabIndicator";
                if (indicator == Dock.Left)
                {
                    line.SetValue(FrameworkElement.WidthProperty, tab.BorderThickness.Left);
                    line.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
                }
                else
                {
                    line.SetValue(FrameworkElement.HeightProperty, tab.BorderThickness.Bottom);
                    line.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
                }
                line.SetValue(UIElement.IsHitTestVisibleProperty, false);
                line.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
                line.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("BorderBrush") {
                    RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                root.AppendChild(line);
            }
            else
            {
                frame.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") {
                    RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                frame.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") {
                    RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            }
            FrameworkElementFactory state = new FrameworkElementFactory(typeof(Border));
            state.Name = "TabState";
            state.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            state.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            state.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(state);
            FrameworkElementFactory host = new FrameworkElementFactory(typeof(Border));
            host.Name = "TabContentHost";
            host.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            host.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            host.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            host.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty,
                stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            host.AppendChild(content);
            root.AppendChild(host);
            template.VisualTree = root;
            MultiTrigger hover = new MultiTrigger();
            hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            hover.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.HoverLayer, "TabState"));
            template.Triggers.Add(hover);
            MultiTrigger pressed = new MultiTrigger();
            pressed.Conditions.Add(new Condition(System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, true));
            pressed.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.PressedLayer, "TabState"));
            template.Triggers.Add(pressed);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            template.Triggers.Add(disabled);
            tab.Template = template;
            tab.FocusVisualStyle = FluentUi.FocusVisualStyleFor(AccentBrush, 6);
            return tab;
        }

        private static void SetReminderNavigationTab(Button tab, bool selected)
        {
            tab.Foreground = selected ? AccentBrush : MutedBrush;
            tab.BorderBrush = selected ? AccentBrush : Brushes.Transparent;
            System.Windows.Automation.AutomationProperties.SetItemStatus(tab, selected
                ? UiLanguage.T("Выбрано", "Selected") : String.Empty);
        }

        // View preferences live beside window-sizes.json. No search text, IDs or reminder
        // contents belong here, in the document or in the sync journal.
        [DataContract]
        private sealed class ReminderListPreferences
        {
            [DataMember] public string Tab;
            [DataMember] public bool? Expanded;
            [DataMember] public double Offset;
            [DataMember] public bool ReopenList;
            [DataMember(EmitDefaultValue = false)] public bool WeekGrid;

            private static string FileName { get { return Path.Combine(ConfigStore.DirectoryPath, "reminders-list-ui.json"); } }

            internal static ReminderListPreferences Load()
            {
                try
                {
                    if (File.Exists(FileName) && new FileInfo(FileName).Length < 4096)
                    {
                        using (var stream = File.OpenRead(FileName))
                        {
                            var serializer = new DataContractJsonSerializer(typeof(ReminderListPreferences));
                            var state = (ReminderListPreferences)serializer.ReadObject(stream);
                            if (state != null && state.Offset >= 0 && !Double.IsInfinity(state.Offset)) return state;
                        }
                    }
                }
                catch (Exception error) { ConfigStore.Log(error); }
                return new ReminderListPreferences();
            }

            internal void Save()
            {
                try
                {
                    Directory.CreateDirectory(ConfigStore.DirectoryPath);
                    string temp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            new DataContractJsonSerializer(typeof(ReminderListPreferences)).WriteObject(file, this);
                        if (File.Exists(FileName)) File.Replace(temp, FileName, null);
                        else File.Move(temp, FileName);
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        private void RefreshReminderFilter()
        {
            if (_reminderView != ReminderView.Active || _reminderScroll == null) return;
            RenderReminderList();
            _reminderScroll.ScrollToTop();
        }

        private Action<CloudPalette> AddReminderListTools(DockPanel heading, TextBlock title, WrapPanel filters)
        {
            var preferences = ReminderListPreferences.Load();
            _reminderView = preferences.ReopenList && preferences.Tab != "Favorites" ? ReminderView.Active : ReminderView.Today;
            _reminderListFilter = preferences.Tab == "Disabled" ? ReminderListFilter.Disabled : ReminderListFilter.All;
            _planGrid = preferences.WeekGrid;
            _reminderDisabledExpanded = preferences.Expanded ?? true;
            _reminderListOffset = preferences.Offset;
            _reminderListDark = CloudDarkTheme();
            string[] names = { UiLanguage.T("Все", "All"), UiLanguage.T("Выключенные", "Disabled") };
            var tabs = new Button[names.Length];
            var counts = new TextBlock[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                var value = (ReminderListFilter)i;
                Button tab = tabs[i] = ReminderNavigationTab("", indicator: Dock.Bottom);
                tab.Margin = new Thickness(0, 0, 2, 0);
                tab.Padding = new Thickness(6, 3, 6, 3);
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock { Text = names[i], VerticalAlignment = VerticalAlignment.Center });
                counts[i] = Text("", 12, MutedBrush);
                counts[i].FontWeight = FontWeights.Normal;
                counts[i].Margin = new Thickness(5, 0, 0, 0);
                label.Children.Add(counts[i]);
                tab.Content = label;
                System.Windows.Automation.AutomationProperties.SetAutomationId(tab,
                    "reminder-filter-" + value.ToString().ToLowerInvariant());
                tab.Click += delegate
                {
                    if (_reminderListFilter == value) return;
                    _reminderListFilter = value;
                    _reminderListOffset = 0;
                    RefreshReminderFilter();
                };
                filters.Children.Add(tab);
            }
            CloudPalette colors = null;
            _updateReminderCounts = delegate(int total, int disabled)
            {
                int[] values = { total, disabled };
                for (int i = 0; i < tabs.Length; i++)
                {
                    bool selected = (int)_reminderListFilter == i;
                    counts[i].Text = values[i].ToString(CultureInfo.CurrentCulture);
                    counts[i].Foreground = colors.Secondary;
                    SetReminderNavigationTab(tabs[i], selected);
                    tabs[i].Foreground = selected ? colors.Accent : colors.Secondary;
                    if (selected) tabs[i].BorderBrush = colors.Accent;
                    System.Windows.Automation.AutomationProperties.SetName(tabs[i], names[i] + " " + counts[i].Text);
                }
            };
            string find = UiLanguage.T("Поиск по названию", "Search by title");
            Button open = ReminderPlanIcon("search", find, "search");
            System.Windows.Automation.AutomationProperties.SetAutomationId(open, "reminder-search-open");
            TextBox search = _reminderSearch = new TextBox { ToolTip = find };
            System.Windows.Automation.AutomationProperties.SetAutomationId(search, "reminder-search");
            Button clear = ReminderNavigationTab("");
            clear.Width = 32;
            clear.Padding = clear.Margin = clear.BorderThickness = new Thickness(0);
            clear.Content = FluentUi.MenuGlyph("close");
            System.Windows.Automation.AutomationProperties.SetAutomationId(clear, "reminder-search-clear");
            Grid editor = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 4, 0) };
            editor.Children.Add(search);
            clear.HorizontalAlignment = HorizontalAlignment.Right;
            editor.Children.Add(clear);

            DockPanel.SetDock(open, Dock.Right);
            heading.Children.Add(open);
            heading.Children.Add(title);
            heading.Children.Add(editor);
            Action layout = delegate
            {
                bool all = _reminderView == ReminderView.Active;
                bool editing = all && editor.Visibility == Visibility.Visible;
                filters.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
                open.Visibility = all && !editing ? Visibility.Visible : Visibility.Collapsed;
                title.Visibility = editing && heading.ActualWidth < 500 ? Visibility.Collapsed : Visibility.Visible;
                title.Margin = editing ? new Thickness(0, 0, 14, 0) : new Thickness(0);
            };
            heading.SizeChanged += delegate { layout(); };
            Action<bool> show = delegate(bool visible)
            {
                editor.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                layout();
                if (visible) search.Focus();
                else { search.Clear(); open.Focus(); }
            };
            open.Click += delegate { show(true); };
            clear.Click += delegate
            {
                if (search.Text.Length == 0) show(false);
                else { search.Clear(); search.Focus(); }
            };
            editor.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Escape) { args.Handled = true; show(false); }
            };
            Action describeClear = delegate
            {
                string label = search.Text.Length == 0 ? UiLanguage.T("Закрыть поиск", "Close search") :
                    UiLanguage.T("Очистить поиск", "Clear search");
                clear.ToolTip = label;
                System.Windows.Automation.AutomationProperties.SetName(clear, label);
            };
            describeClear();
            search.TextChanged += delegate { describeClear(); RefreshReminderFilter(); };
            return delegate(CloudPalette palette)
            {
                colors = palette;
                if (_reminderView != ReminderView.Active) editor.Visibility = Visibility.Collapsed;
                else
                {
                    if (search.Text.Length != 0) editor.Visibility = Visibility.Visible;
                    palette.StyleInput(search, find);
                    search.Padding = new Thickness(9, 4, 32, 4);
                    ((System.Windows.Shapes.Path)clear.Content).Stroke = palette.Secondary;
                    open.Content = LucideIcons.Icon("search", 18, palette.Text);
                }
                layout();
            };
        }

        private void ShowRemindersWindow()
        {
            if (_remindersWindow != null)
            {
                if (_remindersWindow.WindowState == WindowState.Minimized)
                    _remindersWindow.WindowState = WindowState.Normal;
                _remindersWindow.Activate();
                return;
            }
            Window dialog = NewReminderWindow(UiLanguage.T("Напоминания", "Reminders"), 680, 530);
            // Keep a usable list viewport below the wrapped toolbar at minimum width.
            dialog.MinHeight = 360;
            dialog.Owner = this;
            _remindersWindow = dialog;
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            StackPanel header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            TextBlock title = Text(UiLanguage.T("Напоминания", "Reminders"), 23, WhiteBrush);
            title.FontWeight = FontWeights.Bold;
            var heading = new DockPanel();
            header.Children.Add(heading);
            var filters = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            Action<CloudPalette> styleList = AddReminderListTools(heading, title, filters);
            Grid toolbar = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            toolbar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            header.Children.Add(toolbar);
            WrapPanel tabs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            Button todayTab = ReminderNavigationTab(UiLanguage.T("Сегодня", "Today"), indicator: Dock.Bottom);
            Button weekTab = ReminderNavigationTab(UiLanguage.T("Неделя", "Week"), indicator: Dock.Bottom);
            Button activeTab = ReminderNavigationTab(UiLanguage.T("Все", "All"), indicator: Dock.Bottom);
            Button inboxTab = _inboxTab = ReminderNavigationTab("Inbox 0", indicator: Dock.Bottom);
            System.Windows.Automation.AutomationProperties.SetAutomationId(inboxTab, "reminder-inbox");
            System.Windows.Automation.AutomationProperties.SetAutomationId(activeTab, "reminder-all");
            foreach (Button tab in new[] { todayTab, weekTab, inboxTab, activeTab })
            {
                tab.Padding = new Thickness(6, 5, 6, 5);
                tab.Margin = new Thickness(0, 0, 2, 0);
                tabs.Children.Add(tab);
            }
            toolbar.Children.Add(tabs);
            WrapPanel actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(actions, 1);
            toolbar.Children.Add(actions);
            Button add = ActionButton(UiLanguage.T("+  Добавить", "+  Add"), true);
            add.Margin = new Thickness(0, 0, 6, 0);
            add.IsEnabled = _remindersCanSave;
            add.ToolTip = UiLanguage.T("Добавить напоминание", "Add reminder");
            add.Click += delegate { EditReminder(null); };
            actions.Children.Add(add);
            var syncPalette = new CloudPalette(true);
            Button sync = ActionButton(String.Empty, false);
            sync.Padding = new Thickness(7, 6, 7, 6);
            sync.Width = 36;
            sync.Margin = new Thickness(0);
            sync.Tag = "ReminderSyncSettingsLink";
            string syncName = UiLanguage.T("Состояние обмена напоминаний", "Reminder sync status");
            System.Windows.Automation.AutomationProperties.SetName(sync, syncName);
            ToolTipService.SetShowsToolTipOnKeyboardFocus(sync, true);
            var syncMenu = new ContextMenu { PlacementTarget = sync, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            FluentUi.ApplyMenuTheme(syncMenu, syncPalette.Surface, syncPalette.Text, syncPalette.Line,
                syncPalette.Secondary, syncPalette.Accent, syncPalette.Hover);
            var syncStatus = new MenuItem { IsEnabled = false };
            var syncLast = new MenuItem { IsEnabled = false, Visibility = Visibility.Collapsed };
            var syncNow = new MenuItem { Header = UiLanguage.T("Синхронизировать сейчас", "Sync now"),
                Tag = "ReminderHeaderSyncNow", IsEnabled = false };
            var syncSettings = new MenuItem { Header = UiLanguage.T("Настройки облака…", "Cloud settings…"),
                Tag = "ReminderHeaderSyncSettings" };
            syncSettings.Click += delegate { syncMenu.IsOpen = false; ShowSettingsSection("sync"); };
            syncNow.Click += delegate
            {
                syncMenu.IsOpen = false;
                if (syncNow.IsEnabled) SyncRemindersNow();
            };
            foreach (MenuItem item in new[] { syncStatus, syncLast, syncNow, syncSettings }) syncMenu.Items.Add(item);
            sync.ContextMenu = syncMenu;
            Action<string, string, bool, long, Brush> renderSync =
                delegate(string label, string geometry, bool manual, long lastSuccess, Brush stroke)
            {
                sync.Content = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry),
                    Stroke = stroke, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                    Width = 18, Height = 18, Stretch = Stretch.Uniform };
                sync.ToolTip = syncName + ": " + label;
                System.Windows.Automation.AutomationProperties.SetItemStatus(sync, label);
                syncStatus.Header = label;
                syncNow.IsEnabled = manual;
                syncLast.Visibility = lastSuccess > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (lastSuccess > 0)
                    syncLast.Header = UiLanguage.T("Последний полный обмен: ", "Last full exchange: ") +
                        new DateTime(lastSuccess, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            };
            const string cloud = "M6,18 H18 A4,4 0 0 0 18,10 H16 A6,6 0 1 0 6,18";
            const string disconnected = "M6,18 H18 A4,4 0 0 0 18,10 H16 A6,6 0 1 0 6,18 M3,3 L21,21";
            string noConnection = UiLanguage.T("Облако не подключено", "No cloud connected");
            renderSync(noConnection, disconnected, false, 0, syncPalette.Secondary);
            bool syncReading = false;
            Action readSync = delegate
            {
                if (syncReading || !ReferenceEquals(_remindersWindow, dialog)) return;
                syncReading = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    bool bound = false, pending = false, unreadable = false;
                    ReminderSyncHealth state = new ReminderSyncHealth();
                    try
                    {
                        var config = ReminderSyncSettings.Load();
                        if (config != null && config.IsConfigured &&
                            (config.Provider == "webdav" || config.Provider == "yandex"))
                        {
                            ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
                            {
                                bound = store.HasSyncBinding();
                                pending = bound && store.HasPendingChanges();
                                return true;
                            });
                            if (bound) state = ReminderSyncHealth.Read();
                        }
                    }
                    catch (Exception) { unreadable = true; }
                    if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        syncReading = false;
                        if (!ReferenceEquals(_remindersWindow, dialog)) return;
                        bool busy = Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) != 0;
                        long last = bound ? state.LastSuccessUtc : 0;
                        if (busy)
                            renderSync(UiLanguage.T("Выполняется обмен…", "Synchronizing…"),
                                "M19,8 A8,8 0 1 0 20,14 M19,3 V9 H13", false, last, syncPalette.Accent);
                        else if (unreadable || (bound && state.LastFailed))
                            renderSync(unreadable ? UiLanguage.T("Синхронизация недоступна", "Sync unavailable") :
                                UiLanguage.T("Ошибка синхронизации", "Sync failed"),
                                cloud + " M11,9 V13 M11,15 V15.3", bound && !unreadable, last, syncPalette.Wrong);
                        else if (!bound)
                            renderSync(noConnection, disconnected, false, 0, syncPalette.Secondary);
                        else if (state.Paused)
                            renderSync(UiLanguage.T("Автосинхронизация на паузе", "Automatic sync paused"),
                                cloud + " M10,9 V14 M13,9 V14", true, last, syncPalette.Secondary);
                        else if (state.Incomplete || pending)
                            renderSync(UiLanguage.T("Есть несинхронизированные изменения", "Changes pending"),
                                cloud + " M10,14 H14 M12,12 V16", true, last, syncPalette.Accent);
                        else if (last > 0)
                            renderSync(UiLanguage.T("Обмен с облаком завершён", "Cloud exchange complete"),
                                cloud + " M9,12 L11,14 15,10", true, last, syncPalette.Accent);
                        else
                            renderSync(UiLanguage.T("Подключено; обмен ещё не выполнен", "Connected; not yet synchronized"),
                                cloud, true, 0, syncPalette.Secondary);
                    }));
                });
            };
            sync.Click += delegate { syncMenu.IsOpen = true; readSync(); };
            var syncTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                { Interval = TimeSpan.FromSeconds(3) };
            syncTimer.Tick += delegate { readSync(); };
            dialog.Loaded += delegate { readSync(); syncTimer.Start(); };
            dialog.Closed += delegate { syncTimer.Stop(); syncMenu.IsOpen = false; };
            actions.Children.Add(sync);
            // Measure the two groups at their natural widths. Move the actions
            // as a group to row two when the available width is insufficient.
            Action arrangeToolbar = delegate
            {
                tabs.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                // Measure children individually; WrapPanel's previous margin must
                // not influence the breakpoint when switching views.
                double actionWidth = 0;
                foreach (UIElement child in actions.Children)
                {
                    if (child.Visibility == Visibility.Collapsed) continue;
                    child.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                    actionWidth += child.DesiredSize.Width;
                }
                bool wrap = toolbar.ActualWidth > 0 && toolbar.ActualWidth < tabs.DesiredSize.Width + actionWidth + 16;
                Grid.SetColumnSpan(tabs, wrap ? 2 : 1);
                Grid.SetRow(actions, wrap ? 1 : 0);
                Grid.SetColumn(actions, wrap ? 0 : 1);
                Grid.SetColumnSpan(actions, wrap ? 2 : 1);
                actions.HorizontalAlignment = wrap ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                actions.Margin = wrap ? new Thickness(0, 6, 0, 0) : new Thickness(12, 0, 0, 0);
            };
            toolbar.SizeChanged += delegate { arrangeToolbar(); };
            _arrangeReminderToolbar = arrangeToolbar;
            header.Children.Add(filters);
            Border separator = new Border { Height = 1, Background = StrokeBrush,
                Margin = new Thickness(0, 8, 0, 0) };
            header.Children.Add(separator);
            header.Children.Add(CreateInboxQuickInput());
            Action switchTab = delegate
            {
                SetReminderNavigationTab(todayTab, _reminderView == ReminderView.Today);
                SetReminderNavigationTab(weekTab, _reminderView == ReminderView.Week);
                SetReminderNavigationTab(activeTab, _reminderView == ReminderView.Active);
                SetReminderNavigationTab(inboxTab, _reminderView == ReminderView.Inbox);
                bool light = !_reminderListDark;
                var palette = new CloudPalette(!light);
                var syncIcon = (System.Windows.Shapes.Path)sync.Content;
                syncIcon.Stroke = syncIcon.Stroke == syncPalette.Wrong ? palette.Wrong :
                    syncIcon.Stroke == syncPalette.Accent ? palette.Accent : palette.Secondary;
                syncPalette = palette;
                FluentUi.ApplyMenuTheme(syncMenu, palette.Surface, palette.Text, palette.Line,
                    palette.Secondary, palette.Accent, palette.Hover);
                // Today and All share the selected system palette.
                dialog.Background = light ? palette.Back : BackgroundBrush;
                dialog.Foreground = title.Foreground = light ? palette.Text : WhiteBrush;
                separator.Background = sync.BorderBrush = light ? palette.Line : StrokeBrush;
                sync.Background = light ? palette.Surface : TileBrush;
                add.Background = add.BorderBrush = light ? palette.Accent : AccentBrush;
                add.Foreground = light ? palette.AccentText : BackgroundBrush;
                if (light)
                {
                    todayTab.Foreground = activeTab.Foreground = weekTab.Foreground = inboxTab.Foreground = palette.Secondary;
                    Button currentTab = _reminderView == ReminderView.Active ? activeTab :
                        _reminderView == ReminderView.Week ? weekTab : _reminderView == ReminderView.Inbox ? inboxTab : todayTab;
                    currentTab.BorderBrush = currentTab.Foreground = palette.Accent;
                }
                styleList(palette);
                add.Visibility = _reminderView == ReminderView.Inbox ? Visibility.Collapsed : Visibility.Visible;
                _inboxQuick.Visibility = _reminderView == ReminderView.Inbox ? Visibility.Visible : Visibility.Collapsed;
                StyleInboxQuickInput(palette);
                arrangeToolbar();
                UpdateReminderList();
                if (_reminderView == ReminderView.Active) _reminderScroll.ScrollToVerticalOffset(_reminderListOffset);
                else _reminderScroll.ScrollToTop();
            };
            _openReminderToday = delegate { _reminderView = ReminderView.Today; switchTab(); };
            todayTab.Click += delegate { _openReminderToday(); };
            weekTab.Click += delegate
            {
                _planWeek = null;
                _gridDetail = _scrollToWeekDay = null;
                _reminderView = ReminderView.Week;
                switchTab();
            };
            inboxTab.Click += delegate
            {
                _reminderView = ReminderView.Inbox; switchTab();
                if (_inboxInput.IsEnabled) _inboxInput.Focus();
            };
            activeTab.Click += delegate { _reminderView = ReminderView.Active; switchTab(); };
            _weekNavigation = new DockPanel { Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 7, 0, 6) };
            DockPanel.SetDock(_weekNavigation, Dock.Top);
            root.Children.Add(_weekNavigation);
            Grid content = _reminderContent = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(content);
            _weekRail = new StackPanel();
            System.Windows.Automation.AutomationProperties.SetAutomationId(_weekRail, "plan-rail");
            _weekRailHost = new ScrollViewer { Content = _weekRail, Visibility = Visibility.Collapsed,
                Width = 96, Margin = new Thickness(0, 0, 10, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(_weekRailHost);
            DockPanel dayContent = new DockPanel();
            Grid.SetColumn(dayContent, 1);
            content.Children.Add(dayContent);
            _weekDayHeader = new StackPanel { Visibility = Visibility.Collapsed };
            DockPanel.SetDock(_weekDayHeader, Dock.Top);
            dayContent.Children.Add(_weekDayHeader);
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            dayContent.Children.Add(scroll);
            _remindersList = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
            scroll.Content = _remindersList;
            _reminderScroll = scroll;
            scroll.ScrollChanged += delegate
            {
                if (_reminderView == ReminderView.Active && _reminderSearch != null &&
                    String.IsNullOrWhiteSpace(_reminderSearch.Text))
                    _reminderListOffset = scroll.VerticalOffset;
            };
            dialog.Closed += delegate
            {
                new ReminderListPreferences { Tab = _reminderListFilter.ToString(), Expanded = _reminderDisabledExpanded,
                    Offset = _reminderListOffset, ReopenList = _reminderView == ReminderView.Active, WeekGrid = _planGrid }.Save();
                foreach (var row in _reminderRows.Values) row.Card.ContextMenu.IsOpen = false;
                _updateReminderCounts = null;
                _reminderDisabledGroup = null;
                _reminderRows.Clear();
                _remindersWindow = null;
                _remindersList = null;
                _reminderSearch = null;
                _inboxInput = null; _inboxTab = _inboxAdd = _inboxReadiness = null;
                _inboxQuick = null; _inboxPlaceholder = _inboxError = null;
                _arrangeReminderToolbar = null;
                _reminderListFilter = ReminderListFilter.All;
                _reminderScroll = null;
                _weekNavigation = null;
                _reminderContent = null;
                _weekRailHost = null;
                _weekRail = _weekDayHeader = null;
                _reminderView = ReminderView.Active;
                _planToday = DateTime.MinValue;
                _planWeek = null;
                _gridDetail = _scrollToWeekDay = null;
                _openReminderToday = null;
                _planExpansion.Clear();
                _planLimits.Clear();
                _collapsedWeekDays.Clear();
            };
            switchTab();
            dialog.Show();
        }

        private bool ParentAllowsDelivery(ReminderItem row)
        {
            if (row == null || ReminderStore.IsInbox(row)) return false;
            if (String.IsNullOrEmpty(row.ParentId)) return row.ExplicitlyActive != false;
            var parent = _reminderDocument.Reminders.Find(x => x.Id == row.ParentId);
            return parent != null && !ReminderStore.IsInbox(parent) && parent.Active && !parent.AwaitingRestoreCheck &&
                parent.ExplicitlyActive != false && parent.Repeat != "once";
        }

        private static void StageReminderIntent(ReminderDocument pending, ReminderItem previous,
            ReminderItem next, DateTime now)
        {
            if (previous.ExplicitlyActive == false && next.Active && next.Repeat != "once")
            {
                // Android projects today's ordinary slots from the anchor. The
                // Windows cursor alone cannot communicate elapsed disabled time.
                // Close only those slots not already owned by an exception.
                foreach (var planned in ProjectReminderSlots(next, now.Date))
                {
                    if (planned > now) break;
                    string id = ReminderStore.OccurrenceId(next, planned);
                    if (pending.Reminders.Exists(row => row.Id == id)) continue;
                    string original = ReminderStore.ToValue(planned);
                    pending.Reminders.Add(new ReminderItem {
                        Id = id, ParentId = next.Id, Title = next.Title, Repeat = "once", OccurrenceRepeat = next.Repeat,
                        ScheduleEpoch = next.ScheduleEpoch,
                        DueLocal = original, OriginalDueLocal = original, TaskSkipped = true, TaskCompleted = false,
                        Active = false, SkipReason = "manual"
                    });
                }
            }
            ReminderStore.ApplySeriesIntent(pending, previous, next, now);
        }

        private void PublishChildren(ReminderDocument pending, string id)
        {
            for (int i = 0; i < pending.Reminders.Count; i++)
            {
                var staged = pending.Reminders[i];
                if (i == _reminderDocument.Reminders.Count)
                {
                    _reminderDocument.Reminders.Add(staged);
                    continue;
                }
                if (staged.ParentId != id || Object.ReferenceEquals(staged, _reminderDocument.Reminders[i])) continue;
                _reminderDocument.Reminders[i].ApplyFrom(staged);
                _dismissedReminderAlertIds.Remove(staged.Id);
            }
        }

        private void ChangeReminderEnabled(ReminderItem expected, bool enabled)
        {
            if (!_remindersCanSave || _reminderDocument == null) return;
            int index = _reminderDocument.Reminders.FindIndex(delegate(ReminderItem row) { return row.Id == expected.Id; });
            if (index < 0) return;
            ReminderItem current = _reminderDocument.Reminders[index];
            if (!current.SameState(expected) || !ReminderStore.CanChangeReminderEnabled(current) ||
                !CanWriteSeries(current.Id)) return;
            ReminderItem next = ReminderStore.WithReminderEnabled(current, enabled);
            if (!ReminderStore.IsValid(next)) return;
            ReminderDocument pending = _reminderDocument.Stage();
            pending.Reminders[index] = next;
            StageReminderIntent(pending, current, next, DateTime.Now);
            if (!SaveReminders(pending)) return;
            PublishChildren(pending, current.Id);
            current.ApplyFrom(next);
            _dismissedReminderAlertIds.Remove(current.Id);
            RefreshReminderViewsAfterMutation();
        }

        // A shared vector, not another action in the row. Image supplies a
        // native automation peer, while the schedule belongs to each occurrence.
        private static readonly Lazy<DrawingImage> RepeatGlyph = new Lazy<DrawingImage>(delegate
        {
            Pen pen = new Pen(MutedBrush, 2) { StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            Geometry arrows = Geometry.Parse("M3,11 V9 Q3,6 6,6 H21 M17,2 L21,6 17,10 " +
                "M21,13 V15 Q21,18 18,18 H3 M7,14 L3,18 7,22");
            DrawingImage source = new DrawingImage(new GeometryDrawing(null, pen, arrows));
            source.Freeze();
            return source;
        });

        private static Image ReminderRepeatIcon(string rule)
        {
            string label = UiLanguage.T("Повтор: ", "Repeat: ") + rule;
            Image icon = new Image { Source = RepeatGlyph.Value, Width = 16, Height = 16,
                Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Top,
                Focusable = false, ToolTip = label, Stretch = Stretch.Uniform };
            System.Windows.Automation.AutomationProperties.SetAutomationId(icon, "reminder-repeat");
            System.Windows.Automation.AutomationProperties.SetName(icon, label);
            return icon;
        }

        private static readonly Lazy<ControlTemplate> PlanCheckTemplate =
            new Lazy<ControlTemplate>(delegate { return CreatePlanCheckTemplate(22); });

        private static ControlTemplate CreatePlanCheckTemplate(double diameter, Brush accent = null,
            Brush muted = null, Brush hover = null, Brush pressed = null)
        {
            // The callers size the hit area separately from the visible ring.
            Brush accentBrush = accent ?? AccentBrush;
            Brush mutedBrush = muted ?? MutedBrush;
            Brush hoverBrush = hover ?? FluentUi.HoverLayer;
            Brush pressedBrush = pressed ?? FluentUi.PressedLayer;
            ControlTemplate t = new ControlTemplate(typeof(CheckBox));
            FrameworkElementFactory hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            FrameworkElementFactory ring = new FrameworkElementFactory(typeof(Border));
            ring.Name = "Ring";
            ring.SetValue(FrameworkElement.WidthProperty, diameter);
            ring.SetValue(FrameworkElement.HeightProperty, diameter);
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(diameter / 2));
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            ring.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            ring.SetValue(Border.BorderBrushProperty, mutedBrush);
            FrameworkElementFactory tick = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            tick.Name = "Tick";
            tick.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M0,4 L4,8 12,0"));
            tick.SetValue(System.Windows.Shapes.Shape.StrokeProperty, FluentUi.Background);
            tick.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 2.0);
            tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tick.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tick.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            ring.AppendChild(tick);
            hit.AppendChild(ring);
            t.VisualTree = hit;
            Trigger done = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            done.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.Green, "Ring"));
            done.Setters.Add(new Setter(Border.BorderBrushProperty, FluentUi.Green, "Ring"));
            done.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Tick"));
            t.Triggers.Add(done);
            MultiTrigger hoverUnchecked = new MultiTrigger();
            hoverUnchecked.Conditions.Add(new Condition(CheckBox.IsCheckedProperty, false));
            hoverUnchecked.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
            hoverUnchecked.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            hoverUnchecked.Setters.Add(new Setter(Border.BackgroundProperty, hoverBrush, "Ring"));
            hoverUnchecked.Setters.Add(new Setter(Border.BorderBrushProperty, accentBrush, "Ring"));
            t.Triggers.Add(hoverUnchecked);
            MultiTrigger pressedUnchecked = new MultiTrigger();
            pressedUnchecked.Conditions.Add(new Condition(CheckBox.IsCheckedProperty, false));
            pressedUnchecked.Conditions.Add(new Condition(Button.IsPressedProperty, true));
            pressedUnchecked.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
            pressedUnchecked.Setters.Add(new Setter(Border.BackgroundProperty, pressedBrush, "Ring"));
            pressedUnchecked.Setters.Add(new Setter(Border.BorderBrushProperty, accentBrush, "Ring"));
            t.Triggers.Add(pressedUnchecked);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            t.Triggers.Add(disabled);
            return t;
        }

        private void ApplyPlanAction(PlanSlot slot, string action)
        {
            if (_remindersList == null || (_reminderView != ReminderView.Today && _reminderView != ReminderView.Week)) return;
            if (!ApplyReminderTaskActionsCore(new[] { slot.Expected }, action, DateTime.MinValue, true, slot))
                ShowPlanFailure(slot);
        }

        private bool CanMovePlanSlot(PlanSlot slot, DateTime now)
        {
            if (slot == null || _reminderDocument == null) return false;
            ReminderItem row = slot.Expected;
            if (slot.ShownOn != now.Date || slot.Completed || row.AwaitingRestoreCheck ||
                CurrentReminder(row) == null || slot.Skipped ||
                row.ExplicitlyActive == false || (row.TaskSkipped && row.SkipReason != "dayEnded")) return false;
            if (row.Repeat != "once" && slot.Due.Date < now.Date) return false;
            if (row.Repeat == "once" && ReminderStore.ToValue(slot.Due) != PlanDueLocal(row)) return false;
            if (String.IsNullOrEmpty(row.ParentId)) return row.Repeat == "once" || row.Active;
            // A recorded repeat needs a live, unambiguous parent and the original
            // slot. Never convert an orphan or a legacy inferred date into a series edit.
            DateTime anchor;
            if (!ReminderStore.TryParse(row.OriginalDueLocal, out anchor)) return false;
            ReminderItem parent = _reminderDocument.Reminders.Find(x => x.Id == row.ParentId);
            return parent != null && parent.Active && parent.Repeat != "once" && !parent.AwaitingRestoreCheck &&
                (slot.Parent == null || parent.SameState(slot.Parent)) &&
                parent.ExplicitlyActive != false && ReminderStore.OccurrenceId(parent, anchor) == row.Id;
        }

        private bool CanSkipPlanSlot(PlanSlot slot, DateTime now)
        {
            return CanMovePlanSlot(slot, now) && !slot.Skipped;
        }

        private sealed class SelectedDaySkip
        {
            internal readonly ReminderDocument Owner;
            internal readonly PlanSlot Selection;
            internal readonly string Revision;
            internal readonly List<PluginReminderRow> Targets;
            internal SelectedDaySkip(ReminderDocument owner,PlanSlot selection,string revision,List<PluginReminderRow> targets)
            {
                Owner=owner; Selection=selection; Revision=revision; Targets=targets;
            }
        }

        private SelectedDaySkip PrepareSelectedDaySkip(PlanSlot slot, DateTime now)
        {
            if (!Dispatcher.CheckAccess() || !_remindersCanSave || !CanSkipPlanSlot(slot, now) ||
                (slot.Expected.Repeat == "once" && String.IsNullOrEmpty(slot.Expected.ParentId))) return null;
            // Past days contain only carried exceptions, never projected missed cycles.
            var date = slot.Due.Date;
            var plan = BuildReminderPlan(_reminderDocument, now.Date, date > now.Date ? (DateTime?)date : null, now);
            var candidates = date < now.Date ? plan.Overdue : plan.Days.Find(d => d.Date == date).Slots;
            var targets = new List<PluginReminderRow>();
            bool selected = false;
            foreach (var row in candidates)
            {
                if (row.SeriesId != slot.SeriesId || row.Due.Date != date || row.Due < slot.Due) continue;
                if (!CanSkipPlanSlot(row, now)) return null;
                string id = ReminderWidgetEntryId(row);
                targets.Add(new PluginReminderRow { Id = id, SeriesId = row.SeriesId,
                    DueLocal = ReminderStore.ToValue(row.Due), Projected = row.Expected.Repeat != "once" });
                if (id == ReminderWidgetEntryId(slot) && row.Due == slot.Due) selected = true;
            }
            if (!selected || targets.Count < 2) return null;
            var snapshot = CreatePluginReminderSnapshot(date);
            return snapshot.Available ? new SelectedDaySkip(_reminderDocument, slot, snapshot.Revision, targets) : null;
        }

        private bool ApplySelectedDaySkip(SelectedDaySkip original,DateTime now)
        {
            var previous = _reminderDocument;
            bool applied = false;
            try
            {
                applied = WithFreshReminderAction(delegate { return ApplySelectedDaySkipLocked(original, now); }, false);
            }
            catch (Exception error) { ConfigStore.Log(error); }
            if (applied || !Object.ReferenceEquals(previous, _reminderDocument))
                RefreshReminderViewsAfterMutation();
            return applied;
        }

        private bool ApplySelectedDaySkipLocked(SelectedDaySkip original,DateTime now)
        {
            if(original==null||!Object.ReferenceEquals(original.Owner,_reminderDocument)) return false;
            var current=PrepareSelectedDaySkip(original.Selection,now);
            if(current==null||current.Revision!=original.Revision||current.Targets.Count!=original.Targets.Count) return false;
            for (int i = 0; i < current.Targets.Count; ++i)
                if (current.Targets[i].Id != original.Targets[i].Id ||
                    current.Targets[i].DueLocal != original.Targets[i].DueLocal) return false;
            return ApplyPluginOccurrenceActions(current.Targets,"skip",DateTime.MinValue,now);
        }

        private bool ConfirmDaySkip(Window owner, SelectedDaySkip selection)
        {
            return ConfirmReminderAction(owner,
                UiLanguage.T("Пропустить срабатывания этой серии с ", "Skip this series' occurrences from ") +
                selection.Selection.Due.ToString("d MMMM yyyy HH:mm", CultureInfo.GetCultureInfo(UiLanguage.Current)) +
                UiLanguage.T(" до конца этого дня? Срабатываний: ", " through the end of that day? Occurrences: ") +
                selection.Targets.Count + ".", UiLanguage.T("Пропустить", "Skip"));
        }

        private void AddSelectedDaySkipMenuItem(ContextMenu menu, PlanSlot slot)
        {
            if (slot.Expected.Repeat == "once" && String.IsNullOrEmpty(slot.Expected.ParentId)) return;
            SelectedDaySkip pending = null;
            var item = new MenuItem { Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "plan-skip-day");
            menu.Opened += delegate
            {
                pending = PrepareSelectedDaySkip(slot, DateTime.Now);
                item.Visibility = pending == null ? Visibility.Collapsed : Visibility.Visible;
                if (pending == null) return;
                string label = UiLanguage.T("Пропустить до конца дня: с ", "Skip through end of day: from ") +
                    slot.Due.ToString("d MMMM HH:mm", CultureInfo.GetCultureInfo(UiLanguage.Current)) +
                    " (" + pending.Targets.Count + ")";
                item.Header = label;
                System.Windows.Automation.AutomationProperties.SetName(item, label);
            };
            item.Click += delegate
            {
                var selection = pending;
                if (selection == null || !ConfirmDaySkip(ReminderDialogOwner(), selection)) return;
                if (!ApplySelectedDaySkip(selection, DateTime.Now)) ShowPlanFailure(slot);
            };
            menu.Items.Add(item);
        }

        internal static bool TryReminderSnoozeTime(DateTime due, int minutes, DateTime now,
            ReminderItem quietRule, DateTime? next, out DateTime target)
        {
            target = DateTime.MinValue;
            if (minutes < 1 || minutes > 10080) return false;
            DateTime baseline = due > now ? due : now;
            try
            {
                DateTime minute = baseline.AddTicks(-(baseline.Ticks % TimeSpan.TicksPerMinute));
                if (minute.Date.AddDays(1) - minute < TimeSpan.FromMinutes(30)) return false;
                DateTime proposed = ReminderStore.FirstNonQuietHour(quietRule, minute.AddMinutes(minutes));
                if (proposed.Date != baseline.Date || proposed <= baseline ||
                    ReminderStore.IsQuietHour(quietRule, proposed) ||
                    TimeZoneInfo.Local.IsInvalidTime(proposed) ||
                    (next.HasValue && next.Value > minute && next.Value - proposed < TimeSpan.FromMinutes(30))) return false;
                target = proposed;
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private DateTime? NextOtherDeadline(PlanSlot slot, DateTime after, DateTime? through = null)
        {
            var root = slot.Parent ?? slot.Expected;
            if (root.Repeat == "once") return null;
            string selectedId = ReminderWidgetEntryId(slot);
            DateTime? next = null;
            var owned = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in _reminderDocument.Reminders)
            {
                if (child.ParentId != root.Id) continue;
                owned.Add(child.Id);
                DateTime due;
                if (child.Id != selectedId && child.ExplicitlyActive != false && !ReminderStore.IsTaskClosed(child) &&
                    ReminderStore.TryParse(child.DueLocal, out due) && due > after &&
                    (!next.HasValue || due < next.Value)) next = due;
            }
            var cursor = ReminderStore.AfterOccurrence(root, after);
            DateTime planned;
            for (int i = 0; i <= owned.Count + 1 && ReminderStore.TryParse(cursor.DueLocal, out planned); ++i)
            {
                if ((through.HasValue && planned > through.Value) || (next.HasValue && planned >= next.Value)) break;
                string id = ReminderStore.OccurrenceId(root, planned);
                if (planned > after && id != selectedId && !owned.Contains(id) &&
                    !ReminderStore.IsQuietHour(root, planned)) return planned;
                cursor = ReminderStore.AfterOccurrence(cursor, planned);
            }
            return next;
        }

        private bool TryPlanSnoozeTarget(PlanSlot slot, int minutes, DateTime now, out DateTime target)
        {
            target = DateTime.MinValue;
            if (!CanMovePlanSlot(slot, now)) return false;
            DateTime baseline = slot.Due > now ? slot.Due : now;
            try
            {
                var next = NextOtherDeadline(slot, baseline, baseline.Date.AddDays(1).AddMinutes(30));
                return TryReminderSnoozeTime(slot.Due, minutes, now, slot.Parent ?? slot.Expected, next, out target);
            }
            catch (ArgumentOutOfRangeException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private SortedSet<int> PlanIntervals()
        {
            var intervals = new SortedSet<int>(new[] { 5, 10, 15, 30, 60 });
            intervals.UnionWith(ReminderQuickIntervals(_config));
            return intervals;
        }

        private bool HasPlanInterval(PlanSlot slot, DateTime now)
        {
            DateTime due;
            foreach (int minutes in PlanIntervals())
                if (TryPlanSnoozeTarget(slot, minutes, now, out due)) return true;
            return false;
        }

        private static string SnoozeLabel(int minutes, DateTime target)
        {
            return SnoozeDurationText(minutes) + "  →  " + target.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        private static string ChangedTaskMessage()
        {
            return UiLanguage.T("Срабатывание уже изменилось. Обновите список.",
                "The occurrence has changed. Refresh the list.");
        }

        private Window ReminderDialogOwner()
        {
            // Preserve the editor's original ownership, including isolated STA
            // callers without a global Application. Only a visible compact shelf
            // can replace the main window when no planner window is open.
            if (_remindersWindow != null) return _remindersWindow;
            if (_desktopShelf != null && _desktopShelf.IsVisible) return _desktopShelf;
            return this;
        }

        private void ShowPlanFailure(PlanSlot slot)
        {
            UpdateReminderList();
            string reason;
            switch (SeriesWriteBlock(slot.SeriesId, true))
            {
                case ReminderSeriesWriteBlock.Storage:
                    reason = UiLanguage.T("Не удалось прочитать хранилище напоминаний.", "Could not read reminder storage."); break;
                case ReminderSeriesWriteBlock.Exchange:
                    reason = UiLanguage.T("Завершите изменение подключения или подготовку обмена.",
                        "Finish changing the connection or preparing sync."); break;
                case ReminderSeriesWriteBlock.Transition:
                    reason = UiLanguage.T("Завершите подготовку Inbox или отмените готовность.",
                        "Finish Inbox preparation or withdraw readiness."); break;
                case ReminderSeriesWriteBlock.Conflict:
                    reason = UiLanguage.T("Сначала разрешите конфликт этого напоминания.",
                        "Resolve the conflict for this reminder first."); break;
                default:
                    reason = ChangedTaskMessage(); break;
            }
            if (_remindersList == null || _remindersWindow == null || !_remindersWindow.IsVisible)
            {
                MessageBox.Show(ReminderDialogOwner(), reason, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var error = Text(reason, 13, LightToday ? PlanColors.Wrong : FluentUi.Amber);
            error.TextWrapping = TextWrapping.Wrap;
            error.Margin = new Thickness(0, 0, 0, 8);
            var row = FindReminderWidgetTarget(_remindersList, ReminderWidgetEntryId(slot));
            var parent = row == null ? null : row.Parent as StackPanel;
            if (parent == null) _remindersList.Children.Insert(0, error);
            else parent.Children.Insert(parent.Children.IndexOf(row), error);
            error.BringIntoView();
        }

        private static readonly Lazy<CloudPalette> DarkPlan = new Lazy<CloudPalette>(() => new CloudPalette(true));
        private static readonly Lazy<CloudPalette> LightPlan = new Lazy<CloudPalette>(() => new CloudPalette(false));
        private bool LightToday { get { return !_reminderListDark; } }
        private CloudPalette PlanColors { get { return (LightToday ? LightPlan : DarkPlan).Value; } }

        private Button ReminderPlanIcon(string icon, string title, string id)
        {
            Button button = ReminderNavigationTab("");
            button.Content = LucideIcons.Icon(icon, 17, PlanColors.Text);
            button.Width = button.Height = 34;
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = button.Padding = button.BorderThickness = new Thickness(0);
            button.ToolTip = title;
            button.FocusVisualStyle = FluentUi.FocusVisualStyleFor(AccentBrush, 8);
            ToolTipService.SetShowOnDisabled(button, true);
            ToolTipService.SetShowsToolTipOnKeyboardFocus(button, true);
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, "plan-" + id);
            return button;
        }

        private ContextMenu ReminderPlanMenu(CloudPalette palette = null)
        {
            var menu = new ContextMenu();
            var colors = palette ?? PlanColors;
            FluentUi.ApplyMenuTheme(menu, colors.Surface, colors.Text, colors.Line, colors.Secondary, colors.Accent, colors.Hover);
            return menu;
        }

        private void OpenPlanSnooze(PlanSlot slot, Button button)
        {
            CloudPalette compactPalette = button.ContextMenu == null ? null : button.ContextMenu.Tag as CloudPalette;
            var menu = ReminderPlanMenu(compactPalette);
            DateTime now = DateTime.Now;
            foreach (int minutes in PlanIntervals())
            {
                DateTime target;
                if (!TryPlanSnoozeTarget(slot, minutes, now, out target)) continue;
                int interval = minutes;
                AddPlanMenuItem(menu, "snooze-" + interval, SnoozeLabel(interval, target), delegate
                {
                    DateTime current;
                    if (!TryPlanSnoozeTarget(slot, interval, DateTime.Now, out current) || current != target ||
                        !ApplyReminderTaskActionsCore(new[] { slot.Expected }, "reschedule", target, true, slot, true))
                        ShowPlanFailure(slot);
                });
            }
            if (menu.Items.Count == 0) { ShowPlanFailure(slot); return; }
            menu.PlacementTarget = compactPalette == null ? button : (button.Parent as FrameworkElement ?? button);
            menu.Placement = compactPalette == null ? System.Windows.Controls.Primitives.PlacementMode.Bottom :
                System.Windows.Controls.Primitives.PlacementMode.Right;
            menu.IsOpen = true;
        }

        private ReminderItem PlanEditTarget(PlanSlot slot)
        {
            if (!_remindersCanSave || _reminderDocument == null || slot.ShownOn != DateTime.Now.Date) return null;
            ReminderItem current = _reminderDocument.Reminders.Find(x => x.Id == slot.Expected.Id);
            if (current == null || !current.SameState(slot.Expected)) return null;
            if (!String.IsNullOrEmpty(current.ParentId))
                return _reminderDocument.Reminders.Find(x => x.Id == current.ParentId && x.Repeat != "once");
            if (current.Repeat != "once" || !ReminderStore.IsTaskClosed(current) || slot.Overdue) return current;
            return null;
        }

        private void EditFromPlan(PlanSlot slot)
        {
            ReminderItem target = PlanEditTarget(slot);
            if (target != null) EditReminderAt(target, null, target.Repeat != "once");
        }

        private void AddOnPlanDay(DateTime date)
        {
            if (_reminderView == ReminderView.Week && date.Date >= DateTime.Now.Date)
                EditReminderAt(null, date.Date, false);
        }

        private void AddPlanMenuItem(ContextMenu menu, string id, string text, Action command)
        {
            MenuItem item = new MenuItem { Header = text };
            if (_reminderView == ReminderView.Today || _reminderView == ReminderView.Week || menu.Tag is CloudPalette)
            {
                CloudPalette palette = menu.Tag as CloudPalette ?? PlanColors;
                string icon = null;
                switch (id)
                {
                    case "complete": icon = "check"; break;
                    case "snooze": icon = "clock"; break;
                    case "move-today": icon = "clock-arrow-up"; break;
                    case "move": icon = "calendar-days"; break;
                    case "skip": icon = "skip-forward"; break;
                    case "details": icon = "info"; break;
                    case "edit": case "edit-series": icon = "pencil"; break;
                    case "to-inbox": icon = "list"; break;
                    case "disable": icon = "bell-off"; break;
                    case "delete": icon = "trash-2"; break;
                }
                if (icon != null) item.Icon = LucideIcons.Icon(icon, 16, id == "delete" ? palette.Wrong : palette.Secondary);
            }
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, "plan-" + id);
            System.Windows.Automation.AutomationProperties.SetName(item, text);
            item.Click += delegate { command(); };
            menu.Items.Add(item);
        }

        // The initial slot and latest deadline may survive an upgrade or sync
        // without the intermediate changes. Never present that interval as a log.
        internal static string PlanOriginLabel(PlanSlot slot,bool compactDate=false)
        {
            ReminderItem item = slot.Expected;
            DateTime original;
            if ((!item.MovedByUser && !item.Snoozed) ||
                !ReminderStore.TryParse(item.OriginalDueLocal, out original) || original == slot.Due) return null;
            CultureInfo culture = CultureInfo.GetCultureInfo(UiLanguage.Current);
            string from = original.ToString(!item.MovedByUser && original.Date == slot.Due.Date
                ? "HH:mm" : compactDate ? "dd.MM, HH:mm" : "d MMMM, HH:mm", culture);
            return (item.MovedByUser ? UiLanguage.T("Перенесено с ", "Rescheduled from ")
                : UiLanguage.T("Отложено с ", "Snoozed from ")) + from;
        }

        internal static DateTime? PlanOriginalSlot(PlanSlot slot)
        {
            DateTime original;
            if (ReminderStore.TryParse(slot.Expected.OriginalDueLocal, out original)) return original;
            // An unmaterialized recurrence projection is the original slot.
            // A legacy detached row without metadata is not.
            if (slot.Expected.Repeat != "once") return slot.Due;
            return null;
        }

        internal static bool TryPlanEffectiveTime(PlanSlot slot, out DateTime due)
        {
            if (slot.Skipped)
            {
                if (ReminderStore.TryParse(slot.Expected.SkippedScheduledDueLocal, out due)) return true;
                return false;
            }
            due = slot.Due;
            return true;
        }

        private void ShowPlanDetails(PlanSlot slot)
        {
            Window dialog = NewReminderWindow(UiLanguage.T("Сведения о напоминании", "Reminder details"), 440, 340);
            dialog.Owner = ReminderDialogOwner();
            StackPanel panel = new StackPanel { Margin = new Thickness(20) };
            ScrollViewer scroll = new ScrollViewer { Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(scroll);
            dialog.Content = scroll;
            CultureInfo culture = CultureInfo.GetCultureInfo(UiLanguage.Current);
            DateTime? original = PlanOriginalSlot(slot);
            ReminderItem item = slot.Expected;
            string kind = String.IsNullOrEmpty(item.ParentId) ? ReminderStore.RepeatLabel(item) :
                item.OccurrenceRepeat == null
                    ? UiLanguage.T("Срабатывание серии — правило неизвестно", "Series occurrence — rule unknown")
                    : item.OccurrenceRepeat == "custom_weekdays"
                        ? UiLanguage.T("Срабатывание серии по выбранным дням", "Selected-weekdays series occurrence")
                        : item.OccurrenceRepeat == "hourly"
                            ? UiLanguage.T("Срабатывание почасовой серии", "Hourly series occurrence")
                            : ReminderStore.RepeatLabel(new ReminderItem { Repeat = item.OccurrenceRepeat });
            DateTime effective;
            bool knownDue = TryPlanEffectiveTime(slot, out effective);
            List<string> lines = new List<string> {
                item.Title,
                UiLanguage.T("Тип: ", "Type: ") + kind,
                UiLanguage.T("Текущее время срабатывания: ", "Current due time: ") + (knownDue
                    ? effective.ToString("d MMMM yyyy, HH:mm", culture) : UiLanguage.T("неизвестно", "unknown")),
            };
            if (original.HasValue && original.Value != effective)
                lines.Insert(2, UiLanguage.T("Исходное время: ", "Original time: ") +
                    original.Value.ToString("d MMMM yyyy, HH:mm", culture));
            if (item.MovedByUser || item.Snoozed)
                lines.Add(item.MovedByUser ? UiLanguage.T("Перенесено", "Rescheduled") : UiLanguage.T("Отложено", "Snoozed"));
            for (int i = 0; i < lines.Count; i++)
            {
                TextBlock line = Text(lines[i], i == 0 ? 16 : 13, i == 0 || i == 4 ? WhiteBrush : MutedBrush);
                line.TextWrapping = TextWrapping.Wrap;
                line.Margin = new Thickness(0, 0, 0, i == 3 ? 12 : 6);
                panel.Children.Add(line);
            }
            Button close = ActionButton(UiLanguage.T("Закрыть", "Close"), true);
            close.Margin = new Thickness(0, 6, 0, 0);
            close.IsCancel = true;
            close.Click += delegate { dialog.Close(); };
            panel.Children.Add(close);
            dialog.ShowDialog();
        }

        private void RunPlanSeriesCommand(PlanSlot slot, Action<ReminderItem> command)
        {
            var current = PlanEditTarget(slot);
            if (current == null || !CanMovePlanSlot(slot, DateTime.Now)) { ShowPlanFailure(slot); return; }
            if (!CanWriteSeries(current.Id))
            {
                MessageBox.Show(ReminderDialogOwner(), UiLanguage.T("Дождитесь окончания обмена и разрешите конфликты напоминания.",
                    "Wait for sync and resolve any reminder conflicts."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            command(current.Copy());
        }

        private MenuItem PlanMenuHeading(string caption, bool title, CloudPalette palette = null)
        {
            // A heading is not a disabled command. Keep the palette's full
            // contrast and reserve the larger pointer targets for actions.
            var colors = palette ?? PlanColors;
            var label = Text(caption, title ? 14 : 12, title ? colors.Text : colors.Accent);
            label.FontWeight = FontWeights.SemiBold;
            label.MaxWidth = 300;
            label.TextWrapping = TextWrapping.Wrap;
            var heading = new MenuItem { Header = label, Padding = new Thickness(9, 2, 9, 2),
                Focusable = false, IsTabStop = false, IsHitTestVisible = false, StaysOpenOnClick = true };
            System.Windows.Automation.AutomationProperties.SetName(heading, caption);
            return heading;
        }

        private Button PlanMore(PlanSlot slot, string description)
        {
            var button = ReminderPlanIcon("ellipsis", UiLanguage.T("Действия: ", "Actions: ") + description, "more");
            ConfigurePlanMore(slot, description, button, false, PlanColors);
            return button;
        }

        // The same occurrence menu is used by Today, Week and compact surfaces.
        // The compact entry must not depend on which tab was last open.
        private void ConfigurePlanMore(PlanSlot slot, string description, Button more, bool compact, CloudPalette palette)
        {
            DateTime now = DateTime.Now;
            bool today = compact || _reminderView == ReminderView.Today || _reminderView == ReminderView.Week;
            bool recurring = slot.Expected.Repeat != "once" || !String.IsNullOrEmpty(slot.Expected.ParentId);
            ContextMenu menu = ReminderPlanMenu(palette);
            if (compact) menu.Tag = palette;
            if (today)
            {
                if (compact)
                {
                    var heading = PlanMenuHeading(slot.Expected.Title, true, palette);
                    var labels = new StackPanel();
                    var title = (TextBlock)heading.Header; heading.Header = null;
                    labels.Children.Add(title);
                    string repeat = slot.Parent != null ? ReminderStore.RepeatLabel(slot.Parent) :
                        slot.Expected.Repeat != "once" ? ReminderStore.RepeatLabel(slot.Expected) :
                        recurring ? UiLanguage.T("Срабатывание серии", "Series occurrence") :
                        UiLanguage.T("Без повтора", "No repeat");
                    var subtitle = Text(slot.Due.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture) +
                        " · " + repeat, 11, palette.Secondary);
                    subtitle.TextWrapping = TextWrapping.Wrap; subtitle.MaxWidth = 300;
                    labels.Children.Add(subtitle);
                    heading.Header = labels;
                    menu.Items.Add(heading);
                }
                else menu.Items.Add(PlanMenuHeading(description, true, palette));
                menu.Items.Add(PlanMenuHeading(UiLanguage.T("Срабатывание", "Occurrence"), false, palette));
            }
            bool writable = CanMovePlanSlot(slot, now);
            // The root snapshot is authoritative: a detached row is never itself
            // converted. The entire series can be converted explicitly from its
            // still-current occurrence, with the type transition rotating its epoch.
            ReminderItem inboxTarget = recurring ? slot.Parent ?? slot.Expected : slot.Expected;
            bool toInbox = writable && EligibleForInbox(inboxTarget);
            if (writable)
            {
                AddPlanMenuItem(menu, "complete", UiLanguage.T("Выполнить дело", "Complete task"),
                    delegate { ApplyPlanMenuAction(slot, "complete", compact); });
                if (compact || HasPlanInterval(slot, now))
                {
                    AddPlanMenuItem(menu, "snooze", UiLanguage.T("Отложить", "Snooze"),
                        delegate { OpenPlanSnooze(slot, more); });
                    if (compact)
                    {
                        var snooze = (MenuItem)menu.Items[menu.Items.Count - 1];
                        Action refreshSnooze = delegate { snooze.Visibility =
                            HasPlanInterval(slot, DateTime.Now) ? Visibility.Visible : Visibility.Collapsed; };
                        refreshSnooze(); menu.Opened += delegate { refreshSnooze(); };
                    }
                }
                AddPlanMenuItem(menu, "move", today ? UiLanguage.T("Перенести…", "Move…") :
                    recurring ? UiLanguage.T("Перенести это срабатывание", "Reschedule this occurrence")
                              : UiLanguage.T("Перенести напоминание", "Reschedule reminder"),
                    delegate { OpenMovePicker(slot.Expected, slot, today); });
                AddPlanMenuItem(menu, "skip", recurring
                    ? UiLanguage.T("Пропустить это срабатывание", "Skip this occurrence")
                    : UiLanguage.T("Пропустить напоминание", "Skip reminder"),
                    delegate { ApplyPlanMenuAction(slot, "skip", compact); });
                AddSelectedDaySkipMenuItem(menu, slot);
            }
            else if (today)
                menu.Items.Add(new MenuItem { Header = UiLanguage.T("Сохранение недоступно", "Saving unavailable"), IsEnabled = false });
            AddPlanMenuItem(menu, "details", UiLanguage.T("Сведения о напоминании", "Reminder details"),
                delegate { ShowPlanDetails(slot); });
            ReminderItem edit = writable ? PlanEditTarget(slot) : null;
            if (edit != null || toInbox)
            {
                menu.Items.Add(new Separator());
                if (today) menu.Items.Add(PlanMenuHeading(recurring ?
                    UiLanguage.T("Серия", "Series") : UiLanguage.T("Напоминание", "Reminder"), false, palette));
                if (edit != null) AddPlanMenuItem(menu, recurring ? "edit-series" : "edit",
                    recurring ? UiLanguage.T("Редактировать серию", "Edit series") :
                    UiLanguage.T("Редактировать напоминание", "Edit reminder"),
                    delegate { RunPlanSeriesCommand(slot, x => EditFromPlan(slot)); });
                // Inbox changes the reminder itself, not its notification occurrence.
                // Revalidate the exact selected snapshot before acting on its root.
                if (toInbox)
                    AddPlanMenuItem(menu, "to-inbox", InboxConversionLabel(inboxTarget),
                        delegate
                        {
                            if (!CanMovePlanSlot(slot, DateTime.Now)) { ShowPlanFailure(slot); return; }
                            if (!ReturnToInbox(inboxTarget)) ShowInboxMutationError(inboxTarget);
                        });
                if (edit != null && today)
                {
                    AddPlanMenuItem(menu, "disable", recurring ? UiLanguage.T("Выключить серию", "Disable series") :
                        UiLanguage.T("Выключить напоминание", "Disable reminder"),
                        delegate { RunPlanSeriesCommand(slot, x => ChangeReminderEnabled(x, false)); });
                    menu.Items.Add(new Separator());
                    AddPlanMenuItem(menu, "delete", recurring ? UiLanguage.T("Удалить всю серию", "Delete entire series") :
                        UiLanguage.T("Удалить напоминание", "Delete reminder"),
                        delegate { RunPlanSeriesCommand(slot, DeleteManagedReminder); });
                    ((MenuItem)menu.Items[menu.Items.Count - 1]).Foreground = palette.Wrong;
                }
            }
            more.ContextMenu = menu;
            more.Click += delegate
            {
                menu.PlacementTarget = compact ? (more.Parent as FrameworkElement ?? more) : more;
                menu.Placement = compact ? System.Windows.Controls.Primitives.PlacementMode.Right :
                    System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            menu.Closed += delegate
            {
                menu.ClearValue(ContextMenu.PlacementTargetProperty);
                menu.ClearValue(ContextMenu.PlacementProperty);
            };
        }

        private void ApplyPlanMenuAction(PlanSlot slot, string action, bool compact)
        {
            if (!compact) { ApplyPlanAction(slot, action); return; }
            if (!ApplyReminderTaskActionsCore(new[] { slot.Expected }, action, DateTime.MinValue, true, slot))
                ShowPlanFailure(slot);
        }

        private static string CompactPlanHint(PlanSlot slot, string description)
        {
            var lines = new List<string> { description };
            string origin = PlanOriginLabel(slot, true);
            if (origin != null) lines.Add(origin);
            if (slot.Expected.Repeat != "once" || !String.IsNullOrEmpty(slot.Expected.ParentId))
                lines.Add(UiLanguage.T("Повторяющееся напоминание", "Recurring reminder"));
            if (origin != null)
                lines.Add(UiLanguage.T("Фактический срок: ", "Actual due: ") +
                    slot.Due.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture));
            return String.Join("\n", lines);
        }

        private static StackPanel CompactPlanMarkers(PlanSlot slot, Brush muted)
        {
            var markers = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (slot.Expected.Repeat != "once" || !String.IsNullOrEmpty(slot.Expected.ParentId))
                markers.Children.Add(LucideIcons.Icon("rotate-ccw", 11, muted));
            if (slot.Expected.MovedByUser || slot.Expected.Snoozed)
                markers.Children.Add(LucideIcons.Icon(slot.Expected.MovedByUser ? "arrow-right" : "clock", 11, muted));
            markers.Margin = new Thickness(2, 0, 2, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(markers, "compact-plan-markers");
            return markers;
        }

        // No invisible action space, but keep the focusable button in the keyboard order.
        private void AttachCompactPlanMenu(Grid row, Button more, ColumnDefinition actionColumn, StackPanel markers,
            PlanSlot slot, string description, CloudPalette palette)
        {
            ConfigurePlanMore(slot, description, more, true, palette);
            row.ContextMenu = more.ContextMenu;
            bool pointer = false, keyboard = false;
            Action show = delegate
            {
                bool visible = pointer || keyboard || more.ContextMenu.IsOpen;
                more.Opacity = visible ? 1 : 0;
                more.IsHitTestVisible = visible;
                actionColumn.Width = new GridLength(visible ? 24 : 0);
                markers.Visibility = markers.Children.Count > 0 && row.ActualWidth >= 220 ? Visibility.Visible : Visibility.Collapsed;
            };
            row.MouseEnter += delegate { pointer = true; show(); };
            row.MouseLeave += delegate { pointer = false; show(); };
            row.SizeChanged += delegate { show(); };
            KeyboardFocusChangedEventHandler focus = delegate(object sender, KeyboardFocusChangedEventArgs e)
            {
                Visual target = e.NewFocus as Visual;
                keyboard = target != null && (Object.ReferenceEquals(target, row) || row.IsAncestorOf(target));
                show();
            };
            row.AddHandler(Keyboard.GotKeyboardFocusEvent, focus, true);
            row.AddHandler(Keyboard.LostKeyboardFocusEvent, focus, true);
            more.ContextMenu.Opened += delegate { show(); };
            more.ContextMenu.Closed += delegate { show(); };
            show();
        }

        private static readonly Brush LateTimeDark = FluentUi.Brush("#FFB0AD");
        private static readonly Brush LateTimeLight = FluentUi.Brush("#9B221B");

        private static Brush LateTimeBrush(bool light)
        {
            return SystemParameters.HighContrast ? SystemColors.WindowTextBrush : light ? LateTimeLight : LateTimeDark;
        }

        private Border PlanCard(PlanSlot slot)
        {
            string time = slot.Due.ToString("HH:mm", CultureInfo.InvariantCulture);
            string fullTime = slot.Due.ToString(slot.Overdue ? "dd.MM.yyyy HH:mm" : "HH:mm", CultureInfo.InvariantCulture);
            string description = slot.Expected.Title + " · " + fullTime;
            var colors = PlanColors;
            Border card = new Border { Background = Brushes.Transparent, BorderBrush = colors.Line,
                BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 1, 0, 1) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(card, "plan-task-row");
            Grid row = new Grid { MinHeight = 34 };
            // Use the viewport before scrollbar subtraction so hiding shortcuts
            // cannot make the scrollbar and compact layout oscillate.
            ScrollViewer viewport = _reminderScroll;
            Func<bool> compactLayout = () => (viewport == null ? row.ActualWidth : viewport.ActualWidth) < 390;
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            card.Child = row;
            card.Tag = ReminderWidgetEntryId(slot);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

            StackPanel clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 6, 0) };
            Brush timeBrush = slot.IsLateAt(DateTime.Now) ? LateTimeBrush(LightToday) : colors.Secondary;
            TextBlock hour = Text(time, 13, timeBrush);
            System.Windows.Automation.AutomationProperties.SetAutomationId(hour, "plan-time");
            System.Windows.Automation.AutomationProperties.SetName(hour, fullTime);
            hour.ToolTip = fullTime;
            clock.Children.Add(hour);
            if (slot.Overdue)
                clock.Children.Add(Text(slot.Due.ToString("dd.MM.yy", CultureInfo.InvariantCulture), 10, timeBrush));
            row.Children.Add(clock);

            DockPanel info = new DockPanel { Margin = new Thickness(0, 3, 5, 3), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(info, 1);
            if (slot.Expected.Repeat != "once")
            {
                Image repeat = ReminderRepeatIcon(ReminderStore.RepeatLabel(slot.Expected));
                if (LightToday)
                {
                    var drawing = ((GeometryDrawing)RepeatGlyph.Value.Drawing).Clone();
                    drawing.Pen.Brush = colors.Secondary;
                    repeat.Source = new DrawingImage(drawing);
                }
                repeat.VerticalAlignment = VerticalAlignment.Center;
                info.Children.Add(repeat);
            }
            StackPanel words = new StackPanel();
            TextBlock title = Text(slot.Expected.Title, 14, slot.Completed || slot.Skipped ? colors.Secondary : colors.Text);
            title.TextWrapping = TextWrapping.Wrap;
            if (_reminderView == ReminderView.Today || _reminderView == ReminderView.Week)
            {
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.LineHeight = 19;
                title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                title.MaxHeight = 38;
                title.ToolTip = slot.Expected.Title;
                System.Windows.Automation.AutomationProperties.SetName(title, slot.Expected.Title);
            }
            words.Children.Add(title);
            string origin = PlanOriginLabel(slot);
            if (origin == null && slot.Expected.Repeat != "once")
                words.Children.Add(Text(ReminderStore.RepeatLabel(slot.Expected), 11, colors.Secondary));
            if (origin != null)
            {
                TextBlock provenance = Text(origin, 11, colors.Secondary);
                provenance.TextTrimming = TextTrimming.CharacterEllipsis;
                provenance.ToolTip = origin;
                System.Windows.Automation.AutomationProperties.SetAutomationId(provenance, "plan-origin");
                System.Windows.Automation.AutomationProperties.SetName(provenance, origin);
                string numericOrigin = PlanOriginLabel(slot,true);
                if (numericOrigin != origin)
                    words.SizeChanged += delegate
                    {
                        var measure = new FormattedText(origin,CultureInfo.GetCultureInfo(UiLanguage.Current),
                            provenance.FlowDirection,new Typeface(provenance.FontFamily,provenance.FontStyle,
                            provenance.FontWeight,provenance.FontStretch),provenance.FontSize,provenance.Foreground,
                            VisualTreeHelper.GetDpi(provenance).PixelsPerDip);
                        // Keep compact dates even when the removed shortcuts free extra title space.
                        string next = compactLayout() || measure.WidthIncludingTrailingWhitespace > words.ActualWidth
                            ? numericOrigin : origin;
                        if (provenance.Text != next) provenance.Text = next;
                    };
                words.Children.Add(provenance);
            }
            info.Children.Add(words);
            row.Children.Add(info);

            if (!slot.Skipped)
            {
                string label = UiLanguage.T("Выполнить: ", "Complete: ") + description;
                CheckBox mark = new CheckBox { Template = LightToday ? CreatePlanCheckTemplate(22, colors.Accent, colors.Secondary,
                    colors.Hover, colors.Line) : PlanCheckTemplate.Value, IsChecked = false,
                    IsEnabled = CanMovePlanSlot(slot, DateTime.Now), ToolTip = label, Width = 34, Height = 34,
                    Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                    FocusVisualStyle = FluentUi.FocusVisualStyleFor(AccentBrush, 8) };
                ToolTipService.SetShowOnDisabled(mark, true);
                ToolTipService.SetShowsToolTipOnKeyboardFocus(mark, true);
                System.Windows.Automation.AutomationProperties.SetName(mark, label);
                System.Windows.Automation.AutomationProperties.SetAutomationId(mark, "plan-check");
                // TogglePattern and a focused Space also take the safe occurrence path.
                mark.Checked += delegate { ApplyPlanAction(slot, "complete"); };
                Grid.SetColumn(mark, 2);
                row.Children.Add(mark);
            }
            if (!slot.Completed && !slot.Skipped)
            {
                DateTime now = DateTime.Now;
                if (HasPlanInterval(slot, now))
                {
                    Button snooze = ReminderPlanIcon("clock", UiLanguage.T("Отложить: ", "Snooze: ") + description, "snooze-button");
                    snooze.Click += delegate { OpenPlanSnooze(slot, snooze); };
                    Grid.SetColumn(snooze, 3);
                    row.Children.Add(snooze);
                }
                if (CanMovePlanSlot(slot, now))
                {
                    var move = ReminderPlanIcon("calendar-days", UiLanguage.T("Перенести… ", "Move… ") +
                        description, "move-today-button");
                    move.Click += delegate { OpenMovePicker(slot.Expected, slot, true); };
                    Grid.SetColumn(move, 4);
                    row.Children.Add(move);
                }
            }
            Button more = PlanMore(slot, description);
            if (more != null)
            {
                Grid.SetColumn(more, 5);
                row.Children.Add(more);
                card.ContextMenu = more.ContextMenu;
            }
            // PlanMore already offers both commands for this exact occurrence.
            row.SizeChanged += delegate
            {
                bool compact = more != null && compactLayout();
                row.ColumnDefinitions[3].Width = row.ColumnDefinitions[4].Width =
                    new GridLength(compact ? 0 : 34);
                // Keep the second line when the Week day rail leaves very little title space.
                bool narrow = row.ActualWidth < 320;
                Grid.SetColumnSpan(info, narrow ? 5 : 1);
                foreach (UIElement child in row.Children)
                {
                    int column = Grid.GetColumn(child);
                    if (column < 2) continue;
                    if (column == 3 || column == 4)
                    {
                        if (compact && child.IsKeyboardFocusWithin) more.Focus();
                        child.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                    }
                    Grid.SetRow(child, narrow ? 1 : 0);
                }
            };
            return card;
        }

        private void AddPlanRows(StackPanel panel, string key, List<PlanSlot> slots)
        {
            int limit;
            if (!_planLimits.TryGetValue(key, out limit)) limit = 50;
            if (_reminderView == ReminderView.Today) limit = slots.Count;
            for (int i = 0; i < Math.Min(limit, slots.Count); i++) panel.Children.Add(PlanCard(slots[i]));
            if (slots.Count <= limit) return;
            Button more = ActionButton(UiLanguage.T("Показать ещё", "Show more"), false);
            more.Click += delegate
            {
                _planLimits[key] = limit + 50;
                UpdateReminderList();
            };
            panel.Children.Add(more);
        }

        private void AddPlanGroup(string key, string heading, string tally, bool initial, bool highlight,
            List<PlanSlot> slots)
        {
            Button group = ReminderNavigationTab("", true);
            group.Margin = new Thickness(0, 4, 0, 0);
            group.Padding = new Thickness(3, 1, 3, 1);
            group.BorderThickness = new Thickness(0);
            group.MinHeight = 30;
            group.IsEnabled = slots.Count != 0;
            if (highlight) group.BorderBrush = AccentBrush;
            DockPanel label = new DockPanel();
            group.Content = label;
            TextBlock arrow = Text("", 12, PlanColors.Secondary);
            arrow.Width = 17;
            label.Children.Add(arrow);
            Brush tone = key == "overdue" ? LateTimeBrush(LightToday) : highlight ? PlanColors.Accent : PlanColors.Secondary;
            TextBlock count = Text(tally, 12, tone);
            count.Margin = new Thickness(8, 0, 4, 0);
            DockPanel.SetDock(count, Dock.Right);
            label.Children.Add(count);
            TextBlock name = Text(heading, 13, key == "overdue" ? tone : highlight ? PlanColors.Accent : PlanColors.Text);
            name.FontWeight = FontWeights.SemiBold;
            name.TextWrapping = TextWrapping.Wrap;
            label.Children.Add(name);
            StackPanel rows = new StackPanel { Margin = new Thickness(0, 0, 0, 3) };
            System.Windows.Automation.AutomationProperties.SetName(group, heading + " · " + tally);
            System.Windows.Automation.AutomationProperties.SetAutomationId(group, "plan-" + key);
            // An explicit choice survives refreshes, even if a group's count
            // crosses the threshold used for its initial expanded state.
            bool open;
            if (!_planExpansion.TryGetValue(key, out open)) open = initial;
            Action redraw = delegate
            {
                arrow.Text = slots.Count == 0 ? "" : open ? "▾" : "▸";
                System.Windows.Automation.AutomationProperties.SetItemStatus(group, open ?
                    UiLanguage.T("Развёрнуто", "Expanded") : UiLanguage.T("Свёрнуто", "Collapsed"));
                rows.Children.Clear();
                rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open) AddPlanRows(rows, key, slots);
            };
            group.Click += delegate
            {
                _planExpansion[key] = open = !open;
                redraw();
            };
            _remindersList.Children.Add(group);
            _remindersList.Children.Add(rows);
            redraw();
        }

        private static string PlanTally(PlanDay day)
        {
            return TaskCountLabel(day.Slots.Count);
        }

        private static string TaskCountLabel(int count)
        {
            return count == 0 ? UiLanguage.T("Нет дел", "No tasks") : UiLanguage.T("Дел: ", "Tasks: ") + count;
        }

        private void AddPlanDayHeader(PlanDay day, bool planning)
        {
            DockPanel header = new DockPanel { Margin = new Thickness(0, 5, 0, 7) };
            if (planning)
            {
                string shortDate = day.Date.ToString(UiLanguage.T("dd.MM", "MMM d"), CultureInfo.GetCultureInfo(UiLanguage.Current));
                Button add = ActionButton(UiLanguage.T("+  На ", "+  On ") + shortDate, true);
                add.IsEnabled = _remindersCanSave && day.Date >= DateTime.Now.Date;
                add.Margin = new Thickness(8, 0, 0, 0);
                add.VerticalAlignment = VerticalAlignment.Center;
                string title = UiLanguage.T("Добавить на ", "Add on ") + day.Date.ToString("d",
                    CultureInfo.GetCultureInfo(UiLanguage.Current));
                add.ToolTip = day.Date < DateTime.Now.Date ?
                    UiLanguage.T("На прошедшую дату напоминание не поставить.", "A reminder cannot be set in the past.") : title;
                ToolTipService.SetShowOnDisabled(add, true);
                System.Windows.Automation.AutomationProperties.SetName(add, title);
                System.Windows.Automation.AutomationProperties.SetAutomationId(add, "plan-add-selected");
                DockPanel.SetDock(add, Dock.Right);
                add.Click += delegate { AddOnPlanDay(day.Date); };
                header.Children.Add(add);
            }
            StackPanel labels = new StackPanel();
            TextBlock date = Text(day.Date.ToString(UiLanguage.T("dddd, d MMMM", "dddd, MMM d"),
                CultureInfo.GetCultureInfo(UiLanguage.Current)), 21, PlanColors.Text);
            date.FontWeight = FontWeights.SemiBold;
            date.TextWrapping = TextWrapping.Wrap;
            System.Windows.Automation.AutomationProperties.SetAutomationId(date, "plan-date");
            labels.Children.Add(date);
            header.Children.Add(labels);
            if (planning) _weekDayHeader.Children.Add(header);
            else _remindersList.Children.Add(header);
        }

        private static Control FindPlanControl(DependencyObject node, string id)
        {
            if (node == null) return null;
            var control = node as Control;
            if (control != null && System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id)
                return control;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject)
                {
                    var found = FindPlanControl((DependencyObject)child,id);
                    if (found != null) return found;
                }
            return null;
        }

        private void FocusWeekControl(Panel panel, string id)
        {
            foreach (UIElement child in panel.Children)
            {
                Button target = child as Button;
                if (target == null || System.Windows.Automation.AutomationProperties.GetAutomationId(target) != id) continue;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                {
                    if (_reminderView == ReminderView.Week && target.IsVisible && target.IsEnabled)
                    {
                        target.BringIntoView();
                        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
                        target.Focus();
                    }
                }));
                break;
            }
        }

        private static string PlanDayId(DateTime date)
        {
            return "plan-day-" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        private void ShowPlanWeek(DateTime monday)
        {
            if (monday < PlanMonday(DateTime.Now)) return;
            _gridDetail = _scrollToWeekDay = null;
            _planWeek = monday == PlanMonday(DateTime.Now) ? (DateTime?)null : monday;
            _planExpansion.Clear();
            _planLimits.Clear();
            UpdateReminderList();
            _reminderScroll.ScrollToTop();
        }

        private void RenderReminderWeek(ReminderPlan plan)
        {
            DateTime monday = plan.Days[0].Date;
            DateTime sunday = plan.Days[6].Date;
            DateTime current = PlanMonday(_planToday);
            bool currentWeek = monday == current;
            _weekNavigation.Children.Clear();
            _weekRail.Children.Clear();
            _weekDayHeader.Children.Clear();
            DockPanel nav = _weekNavigation;
            var palette = PlanColors;
            Button prev = ReminderActionIcon(UiLanguage.T("Предыдущая неделя", "Previous week"), "M12,3 L5,10 12,17");
            Button next = ReminderActionIcon(UiLanguage.T("Следующая неделя", "Next week"), "M5,3 L12,10 5,17");
            System.Windows.Automation.AutomationProperties.SetAutomationId(prev, "plan-prev");
            System.Windows.Automation.AutomationProperties.SetAutomationId(next, "plan-next");
            prev.IsEnabled = !currentWeek;
            next.IsEnabled = sunday <= DateTime.MaxValue.Date.AddDays(-7);
            foreach (Button arrow in new[]{prev,next})
            {
                arrow.Background = Brushes.Transparent;
                arrow.BorderBrush = Brushes.Transparent;
                ((System.Windows.Shapes.Path)arrow.Content).Stroke = palette.Text;
            }
            prev.Click += delegate { ShowPlanWeek(monday.AddDays(-7)); FocusWeekControl(nav, monday.AddDays(-7) == current ? "plan-next" : "plan-prev"); };
            next.Click += delegate { ShowPlanWeek(monday.AddDays(7)); FocusWeekControl(nav, "plan-next"); };
            nav.Children.Add(prev);
            nav.Children.Add(next);
            if (!currentWeek)
            {
                Button reset = ReminderPlanIcon("calendar-days", UiLanguage.T("К текущей неделе", "Go to current week"), "current");
                nav.Children.Add(reset);
                reset.Click += delegate { ShowPlanWeek(PlanMonday(DateTime.Now)); FocusWeekControl(nav, "plan-next"); };
            }
            string dateRange = monday.Month == sunday.Month && monday.Year == sunday.Year
                ? monday.ToString("dd", CultureInfo.InvariantCulture) + "–" + sunday.ToString("dd.MM.yy", CultureInfo.InvariantCulture)
                : monday.ToString(monday.Year == sunday.Year ? "dd.MM" : "dd.MM.yy", CultureInfo.InvariantCulture)
                    + "–" + sunday.ToString("dd.MM.yy", CultureInfo.InvariantCulture);
            var range = Text(dateRange, 14,
                currentWeek ? palette.Accent : palette.Text);
            range.FontWeight = FontWeights.SemiBold;
            range.VerticalAlignment = VerticalAlignment.Center;
            range.TextAlignment = TextAlignment.Left;
            range.Margin = new Thickness(6,0,3,0);
            range.TextTrimming = TextTrimming.CharacterEllipsis;
            range.ToolTip = monday.ToString("dd.MM.yyyy") + " – " + sunday.ToString("dd.MM.yyyy");
            System.Windows.Automation.AutomationProperties.SetName(range, range.ToolTip +
                (currentWeek ? UiLanguage.T(" · текущая неделя", " · current week") : ""));
            System.Windows.Automation.AutomationProperties.SetAutomationId(range, "plan-week-range");
            var modes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (bool grid in new[] { false, true })
            {
                bool choice = grid;
                Button b = ReminderNavigationTab(choice ? UiLanguage.T("Сетка", "Grid") : UiLanguage.T("Список", "List"));
                bool selected = _planGrid == choice;
                b.Background = selected ? palette.Hover : Brushes.Transparent;
                b.BorderBrush = Brushes.Transparent;
                b.BorderThickness = new Thickness(0);
                b.Foreground = selected ? palette.Accent : palette.Secondary;
                System.Windows.Automation.AutomationProperties.SetItemStatus(b, selected
                    ? UiLanguage.T("Выбрано", "Selected") : String.Empty);
                System.Windows.Automation.AutomationProperties.SetAutomationId(b, choice ? "plan-mode-grid" : "plan-mode-list");
                b.Padding = new Thickness(7, 2, 7, 2);
                b.MinHeight = 30;
                b.VerticalAlignment = VerticalAlignment.Center;
                b.Margin = new Thickness(0,0,1,0);
                b.Click += delegate
                {
                    if (_planGrid == choice) return;
                    if (!choice && _gridDetail.HasValue) _scrollToWeekDay = _gridDetail;
                    _planGrid = choice; RenderReminderList();
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                    {
                        var target = FindPlanControl(_weekNavigation, choice ? "plan-mode-grid" : "plan-mode-list");
                        if (target != null) target.Focus();
                    }));
                };
                modes.Children.Add(b);
            }
            DockPanel.SetDock(modes, Dock.Right);
            nav.Children.Add(modes);
            nav.Children.Add(range);
            string shortRange = range.Text;
            string longRange = monday.Month == sunday.Month && monday.Year == sunday.Year
                ? monday.Day.ToString(CultureInfo.CurrentCulture) + "–" +
                    sunday.ToString(UiLanguage.T("d MMMM yyyy", "d MMM yyyy"), CultureInfo.GetCultureInfo(UiLanguage.Current))
                : monday.ToString("dd.MM.yyyy") + " – " + sunday.ToString("dd.MM.yyyy");
            range.SizeChanged += delegate { range.Text = range.ActualWidth > 200 ? longRange : shortRange; };

            if (currentWeek && plan.Overdue.Count > 0)
                AddPlanGroup("overdue", UiLanguage.T("Просроченные", "Overdue"), plan.Overdue.Count.ToString(), true, false, plan.Overdue);

            var culture = CultureInfo.GetCultureInfo(UiLanguage.Current);
            if (!_planGrid)
            {
                foreach (PlanDay day in plan.Days)
                {
                    var rows = new StackPanel();
                    string key = day.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    System.Windows.Automation.AutomationProperties.SetAutomationId(rows, "plan-rows-" + key);
                    var header = WeekListDayHeading(day, culture, rows, key);
                    _remindersList.Children.Add(header);
                    _remindersList.Children.Add(rows);
                    if (_scrollToWeekDay == day.Date)
                    {
                        _scrollToWeekDay = null;
                        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { header.BringIntoView(); }));
                    }
                }
                return;
            }
            if (!_gridDetail.HasValue || _gridDetail.Value < monday || _gridDetail.Value > sunday)
                _gridDetail = currentWeek ? _planToday : monday;
            var gridPanel = new Grid { MinWidth = 840 };
            var gridScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = gridPanel };
            FluentUi.StyleSettingsScroll(gridScroll);
            System.Windows.Automation.AutomationProperties.SetAutomationId(gridPanel, "plan-week-grid");
            for (int i = 0; i < 7; i++)
            {
                PlanDay day = plan.Days[i];
                gridPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var col = new StackPanel { Margin = new Thickness(2) };
                Grid.SetColumn(col, i);
                var border = new Border { BorderBrush = day.Date == _gridDetail ? palette.Accent : palette.Line,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Child = col, Padding = new Thickness(4) };
                Grid.SetColumn(border, i);
                gridPanel.Children.Add(border);
                col.Children.Add(WeekDayHeading(day, culture, true));
                int limit = Math.Min(day.Slots.Count, 3);
                for (int j = 0; j < limit; j++)
                {
                    PlanSlot slot = day.Slots[j];
                    var preview = new StackPanel();
                    preview.Children.Add(Text(slot.Due.ToString("HH:mm"), 12, palette.Accent));
                    var title = Text(slot.Expected.Title, 12, palette.Text);
                    title.TextWrapping = TextWrapping.Wrap;
                    title.LineHeight = 16; title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                    title.MaxHeight = 32; title.TextTrimming = TextTrimming.CharacterEllipsis; title.ToolTip = slot.Expected.Title;
                    preview.Children.Add(title);
                    string origin = PlanOriginLabel(slot, true);
                    if (origin != null)
                    {
                        var hint = Text(origin, 10, palette.Secondary);
                        hint.TextTrimming = TextTrimming.CharacterEllipsis; hint.ToolTip = origin;
                        preview.Children.Add(hint);
                    }
                    var choose = ReminderNavigationTab("");
                    choose.Content = preview; choose.Background = palette.Surface;
                    choose.Margin = new Thickness(0, 3, 0, 0);
                    choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    System.Windows.Automation.AutomationProperties.SetName(choose, slot.Expected.Title + " " + slot.Due.ToString("g"));
                    choose.Click += delegate { _gridDetail = day.Date; RenderReminderList(); };
                    col.Children.Add(choose);
                }
                if (day.Slots.Count > limit)
                {
                    var more = ReminderNavigationTab("+" + (day.Slots.Count-limit) + UiLanguage.T(" ещё", " more"));
                    more.Click += delegate { _planGrid = false; _scrollToWeekDay = day.Date; RenderReminderList(); };
                    col.Children.Add(more);
                }
            }
            _remindersList.Children.Add(gridScroll);
            PlanDay detail = plan.Days.Find(x => x.Date == _gridDetail);
            _remindersList.Children.Add(WeekDayHeading(detail, culture, false));
            var detailRows = new StackPanel();
            string detailKey = detail.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            System.Windows.Automation.AutomationProperties.SetAutomationId(detailRows, "plan-rows-" + detailKey);
            AddPlanRows(detailRows, "day-" + detailKey, detail.Slots);
            _remindersList.Children.Add(detailRows);
        }

        // The calendar grid and its detail heading keep the original rendering.
        // Only the vertical agenda has separate day cards and disclosure toggles.
        private Border WeekListDayHeading(PlanDay day, CultureInfo culture, StackPanel rows, string key)
        {
            var palette = PlanColors;
            bool current = day.Date == _planToday;
            bool hasRows = day.Slots.Count != 0;
            bool expanded = !_collapsedWeekDays.Contains(day.Date);
            var panel = new DockPanel();
            Brush dayAccent = LightToday || SystemParameters.HighContrast ? palette.Hover : FluentUi.Brush("#223F69");
            var frame = new Border { Background = current ? dayAccent : palette.Surface,
                CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 6, 0, 3),
                Padding = new Thickness(3, 0, 3, 0), Child = panel };
            if (day.Date >= _planToday)
            {
                var add = ReminderPlanIcon("plus", UiLanguage.T("Добавить на ", "Add on ") +
                    day.Date.ToString("d", culture), "add-" + key);
                add.IsEnabled = _remindersCanSave;
                DockPanel.SetDock(add, Dock.Right);
                panel.Children.Add(add);
                // The add control is a sibling, not an event source inside the
                // disclosure button; opening the editor must not expand a day.
                add.Click += delegate { AddOnPlanDay(day.Date); };
            }

            string name = culture.TextInfo.ToTitleCase(day.Date.ToString("dddd, d MMMM", culture));
            string tally = hasRows ? day.Slots.Count.ToString() : UiLanguage.T("Нет дел", "No tasks");
            var label = new DockPanel();
            var count = Text(tally, 12, palette.Secondary);
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(7, 0, 4, 0);
            count.TextWrapping = TextWrapping.NoWrap;
            DockPanel.SetDock(count, Dock.Right);
            label.Children.Add(count);
            var arrow = Text("", 12, current ? palette.Accent : palette.Secondary);
            arrow.Width = 17;
            arrow.VerticalAlignment = VerticalAlignment.Center;
            if (hasRows) label.Children.Add(arrow);
            var title = Text(name, 14, current ? palette.Accent : palette.Text);
            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextWrapping = TextWrapping.Wrap;
            label.Children.Add(title);
            var toggle = ReminderNavigationTab("", true);
            toggle.Content = label;
            toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            toggle.Background = Brushes.Transparent;
            toggle.BorderThickness = new Thickness(0);
            toggle.Padding = new Thickness(3, 0, 3, 0);
            toggle.Margin = new Thickness(0);
            toggle.MinHeight = hasRows ? 34 : 30;
            toggle.Focusable = hasRows;
            toggle.IsHitTestVisible = hasRows;
            toggle.Cursor = hasRows ? Cursors.Hand : Cursors.Arrow;
            System.Windows.Automation.AutomationProperties.SetAutomationId(toggle, PlanDayId(day.Date));
            System.Windows.Automation.AutomationProperties.SetName(toggle, name + " · " + tally +
                (current ? UiLanguage.T(" · Сегодня", " · Today") : ""));
            panel.Children.Add(toggle);

            Action redraw = delegate
            {
                arrow.Text = expanded ? "▾" : "▸";
                System.Windows.Automation.AutomationProperties.SetItemStatus(toggle, !hasRows ? String.Empty : expanded
                    ? UiLanguage.T("Развёрнуто", "Expanded") : UiLanguage.T("Свёрнуто", "Collapsed"));
                rows.Children.Clear();
                rows.Visibility = hasRows && expanded ? Visibility.Visible : Visibility.Collapsed;
                if (expanded && hasRows) AddPlanRows(rows, "day-" + key, day.Slots);
            };
            if (hasRows)
                toggle.Click += delegate
                {
                    expanded = !expanded;
                    if (expanded) _collapsedWeekDays.Remove(day.Date);
                    else _collapsedWeekDays.Add(day.Date);
                    redraw();
                };
            redraw();
            return frame;
        }

        private DockPanel WeekDayHeading(PlanDay day, CultureInfo culture, bool grid)
        {
            var panel = new DockPanel { Margin = new Thickness(0, 5, 0, 3) };
            string name = culture.TextInfo.ToTitleCase(day.Date.ToString(grid ? "ddd d.MM" : "dddd, d MMMM", culture));
            string key = day.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (day.Date >= _planToday)
            {
                Button add = ReminderPlanIcon("plus", UiLanguage.T("Добавить на ", "Add on ") + day.Date.ToString("d", culture), "add-" + key);
                add.IsEnabled = _remindersCanSave;
                DockPanel.SetDock(add, Dock.Right);
                panel.Children.Add(add);
                add.Click += delegate { AddOnPlanDay(day.Date); };
            }
            string tally = day.Slots.Count == 0 ? UiLanguage.T("Нет дел", "No tasks") : day.Slots.Count.ToString();
            var label = Text(grid ? name + " · " + tally : name, grid ? 12 : 14,
                day.Date == _planToday ? PlanColors.Accent : PlanColors.Text);
            label.FontWeight = FontWeights.SemiBold;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextWrapping = TextWrapping.Wrap;
            if (!grid)
            {
                var count = Text(tally,12,PlanColors.Secondary);
                count.VerticalAlignment = VerticalAlignment.Center;
                count.Margin = new Thickness(7,0,7,0);
                DockPanel.SetDock(count,Dock.Right);
                panel.Children.Add(count);
                panel.Background = day.Date == _planToday ? PlanColors.Hover : Brushes.Transparent;
            }
            var select = ReminderNavigationTab("", true);
            select.Content = label;
            select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            select.BorderThickness = new Thickness(0);
            select.Padding = new Thickness(3, 0, 3, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(select, PlanDayId(day.Date));
            System.Windows.Automation.AutomationProperties.SetName(select, name + " · " + tally +
                (day.Date == _planToday ? UiLanguage.T(" · Сегодня", " · Today") : ""));
            select.Click += delegate { _gridDetail = day.Date; if (grid) RenderReminderList(); else panel.BringIntoView(); };
            panel.Children.Add(select);
            return panel;
        }

        private void RenderReminderPlan(DateTime today)
        {
            if (today != _planToday)
            {
                _planToday = today;
                _planExpansion.Clear();
                _planLimits.Clear();
            }
            bool week = _reminderView == ReminderView.Week;
            if (_planWeek.HasValue && _planWeek.Value <= PlanMonday(today)) _planWeek = null;
            ReminderPlan plan = week ? BuildWeekPlan(_reminderDocument, today, _planWeek ?? PlanMonday(today), DateTime.Now)
                : BuildReminderPlan(_reminderDocument, today, null, DateTime.Now);
            if (week) { RenderReminderWeek(plan); return; }
            var slots = plan.TodaySlots();
            var now = DateTime.Now;
            AddPlanDayHeader(plan.Days[0], false);
            var header = (DockPanel)_remindersList.Children[_remindersList.Children.Count - 1];
            var count = Text(UiLanguage.T("Сегодня ", "Today ") + slots.Count, 13, PlanColors.Secondary);
            count.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetAutomationId(count, "plan-today-count");
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Insert(0, count);
            if (slots.Count == 0)
            {
                _remindersList.Children.Add(Text(UiLanguage.T("На сегодня дел нет", "No unfinished tasks today"), 14, PlanColors.Secondary));
                return;
            }
            var overdue = slots.FindAll(x => x.Due <= now);
            var upcoming = slots.FindAll(x => x.Due > now);
            if (overdue.Count > 0)
                AddPlanGroup("overdue", UiLanguage.T("Просроченные", "Overdue"), overdue.Count.ToString(), true, false, overdue);
            AddPlanGroup("upcoming", UiLanguage.T("Предстоящие", "Upcoming"), upcoming.Count.ToString(), true, false, upcoming);
        }

        private void RegisterReminderWidget()
        {
            _pluginWidgets.RegisterCore(CoreWidgetSource.Reminders, new CoreWidgetSource
            {
                // Layout persistence contains no task titles or schedule snapshots.
                Read = delegate { return new PluginWidget { Id = CoreWidgetSource.Reminders,
                    Title = UiLanguage.T("Напоминания", "Reminders"), Kind = "card",
                    DefaultSize = "full", Elements = new PluginWidgetElement[0] }; },
                CreateReminders = delegate(Func<Action, bool> run) { return new ReminderWidgetCard(this, run); },
                Refresh = RefreshReminderWidget
            });
        }

        private void RefreshReminderWidget()
        {
            _widgetPlanDate = DateTime.Now.Date;
            if (_pluginWidgets != null) _pluginWidgets.RefreshCoreWidget(CoreWidgetSource.Reminders);
            UpdateFloatingShelves("today");
        }

        private void OpenReminderWidgetDay(bool overdue)
        {
            ShowRemindersWindow();
            if (_openReminderToday == null) return;
            if (overdue) _planExpansion["overdue"] = true;
            else _planExpansion["upcoming"] = true;
            _openReminderToday();
        }

        private static DateTime ReminderWidgetClock() { return DateTime.Now; }

        private static string ReminderWidgetEntryId(PlanSlot slot)
        {
            return slot.Expected.Repeat == "once" ? slot.Expected.Id : ReminderStore.OccurrenceId(slot.Expected, slot.Due);
        }

        // A known notification target is an occurrence ID, not a title,
        // a series ID or whichever notification was delivered most recently.
        // The latter (legacy transport) still uses the existing generic route.
        private void OpenReminderAlertOccurrence(string id)
        {
            if (_reminderAlertWindow != null && _reminderAlertWindow.IsVisible)
                _reminderAlertWindow.Topmost = false;
            var slot = AlertSlot(id, DateTime.Now);
            if (slot == null || !slot.Expected.PendingAlert || slot.Expected.AwaitingRestoreCheck)
            {
                ShowRemindersWindow();
                // Clear any earlier exact selection; never leave a different
                // occurrence looking as though this obsolete click selected it.
                if (_openReminderToday != null) _openReminderToday();
                return;
            }
            OpenReminderWidgetOccurrence(slot);
        }

        internal static string AlertDeadlineLabel(PlanSlot slot, DateTime now)
        {
            string label = slot.Due.ToString(slot.Due.Date == now.Date ? "HH:mm" : "dd.MM.yyyy, HH:mm",
                CultureInfo.InvariantCulture);
            string origin = PlanOriginLabel(slot, true);
            // Only claim normal schedule when the original is actually known.
            if (origin == null && !slot.Expected.MovedByUser && !slot.Expected.Snoozed &&
                PlanOriginalSlot(slot) == slot.Due)
                origin = UiLanguage.T("По расписанию", "Scheduled");
            return origin == null ? label : label + " · " + origin;
        }

        private void OpenReminderWidgetOccurrence(PlanSlot slot)
        {
            string id = ReminderWidgetEntryId(slot);
            ShowRemindersWindow();
            if (_openReminderToday == null || _reminderDocument == null) return;
            _planExpansion[slot.Due <= DateTime.Now ? "overdue" : "upcoming"] = true;
            _openReminderToday();
            Border target = FindReminderWidgetTarget(_remindersList, id);
            if (target == null) return;
            target.BorderBrush = AccentBrush;
            target.BorderThickness = new Thickness(1);
            target.Focusable = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!target.IsVisible) return;
                target.BringIntoView();
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
                target.Focus();
            }));
        }

        private static Border FindReminderWidgetTarget(DependencyObject view, string id)
        {
            Border current = view as Border;
            if (current != null && Object.Equals(current.Tag, id)) return current;
            foreach (object child in LogicalTreeHelper.GetChildren(view))
            {
                DependencyObject element = child as DependencyObject;
                if (element == null) continue;
                Border match = FindReminderWidgetTarget(element, id);
                if (match != null) return match;
            }
            return null;
        }

        private void UpdateWeekChrome()
        {
            if (_reminderContent == null) return;
            Visibility week = _reminderView == ReminderView.Week ? Visibility.Visible : Visibility.Collapsed;
            _weekNavigation.Visibility = week;
            _weekRailHost.Visibility = _weekDayHeader.Visibility = Visibility.Collapsed;
            if (_reminderContent.Children.Contains(_weekRailHost))
            {
                // No hidden scroll surface, old day heading or stale controls
                // in Today/Active/History, including their automation trees.
                _reminderContent.Children.Remove(_weekRailHost);
                _weekNavigation.Children.Clear();
                _weekDayHeader.Children.Clear();
                _weekRail.Children.Clear();
            }
        }

        private void UpdateReminderList()
        {
            RefreshReminderWidget();
            RenderReminderList();
        }

        private List<Border> VisiblePlanRows()
        {
            var result = new List<Border>();
            foreach (UIElement section in _remindersList.Children)
            {
                var panel = section as StackPanel;
                if (panel == null || panel.Visibility != Visibility.Visible) continue;
                foreach (UIElement element in panel.Children)
                {
                    var card = element as Border;
                    if (card != null && card.Tag is string) result.Add(card);
                }
            }
            return result;
        }

        private void RenderReminderList()
        {
            if (_remindersList == null || _reminderDocument == null) return;
            UpdateWeekChrome();
            UpdateInboxChrome();
            if (_reminderView == ReminderView.Inbox)
            {
                RenderInboxList();
                return;
            }
            if (_reminderView == ReminderView.Active)
            {
                RenderManagedReminders(DateTime.Now);
                return;
            }
            bool today = (_reminderView == ReminderView.Today || _reminderView == ReminderView.Week) && _reminderScroll != null;
            var previous = today ? VisiblePlanRows() : new List<Border>();
            int index = previous.FindIndex(x => x.IsKeyboardFocusWithin || (x.ContextMenu != null && x.ContextMenu.IsOpen));
            double offset = today ? _reminderScroll.VerticalOffset : 0;
            var focused = Keyboard.FocusedElement as DependencyObject;
            string action = focused == null ? "" : System.Windows.Automation.AutomationProperties.GetAutomationId(focused);
            if (index >= 0 && previous[index].ContextMenu != null && previous[index].ContextMenu.IsOpen)
            {
                previous[index].ContextMenu.IsOpen = false;
                action = "plan-more";
            }
            _reminderRows.Clear();
            _remindersList.Children.Clear();
            RenderReminderPlan(DateTime.Now.Date);
            if (!today) return;
            _reminderScroll.ScrollToVerticalOffset(offset);
            if (index < 0)
            {
                if (_reminderView == ReminderView.Week && action.StartsWith("plan-", StringComparison.Ordinal))
                {
                    var target = FindPlanControl(_weekNavigation, action) ?? FindPlanControl(_remindersList, action);
                    if (target != null && target.IsEnabled) target.Focus();
                }
                return;
            }
            var rows = VisiblePlanRows();
            if (rows.Count == 0) { _reminderScroll.Focus(); return; }
            var selected = rows.Find(x => Object.Equals(x.Tag, previous[index].Tag)) ?? rows[Math.Min(index, rows.Count - 1)];
            Control fallback = null;
            foreach (UIElement element in ((Grid)selected.Child).Children)
            {
                var control = element as Control;
                if (control == null || !control.IsEnabled || !control.Focusable) continue;
                if (fallback == null) fallback = control;
                if (System.Windows.Automation.AutomationProperties.GetAutomationId(control) == action)
                {
                    fallback = control;
                    break;
                }
            }
            if (fallback != null) fallback.Focus();
        }

        private MenuItem ActiveReminderMenuItem(string id, string text, Action action)
        {
            MenuItem item = new MenuItem { Header = text, IsEnabled = _remindersCanSave };
            System.Windows.Automation.AutomationProperties.SetAutomationId(item, id);
            System.Windows.Automation.AutomationProperties.SetName(item, text);
            item.Click += delegate { action(); };
            return item;
        }

        private sealed class ReminderListRow
        {
            internal ReminderItem Root, Shown;
            internal Border Card;
            internal string Time;
            internal bool Overdue, Dark, CanSave;
        }

        private static bool ReminderListDisabled(ReminderItem item)
        {
            return ReminderStore.IsTaskClosed(item) || !ReminderStore.IsReminderEnabled(item);
        }

        private static string ReminderListRepeat(ReminderItem item)
        {
            if (item.Repeat == "once") return String.Empty;
            if (item.Repeat == "hourly")
            {
                int hours = ReminderStore.HourlyInterval(item);
                return hours == 1 ? UiLanguage.T("Каждый час", "Every hour") :
                    String.Format(UiLanguage.T("Каждые {0} ч", "Every {0} h"), hours);
            }
            if (item.Repeat == "custom_weekdays")
            {
                int mask = ReminderStore.WeekdayMask(item.Repeat, item.RepeatWeekdays);
                string[] weekdays = { UiLanguage.T("Пн", "Mon"), UiLanguage.T("Вт", "Tue"),
                    UiLanguage.T("Ср", "Wed"), UiLanguage.T("Чт", "Thu"), UiLanguage.T("Пт", "Fri"),
                    UiLanguage.T("Сб", "Sat"), UiLanguage.T("Вс", "Sun") };
                var days = new List<string>();
                for (int i = 0; i < weekdays.Length; i++)
                {
                    if (mask == (1 << i))
                        return new[] { UiLanguage.T("По понедельникам", "Mondays"), UiLanguage.T("По вторникам", "Tuesdays"),
                            UiLanguage.T("По средам", "Wednesdays"), UiLanguage.T("По четвергам", "Thursdays"),
                            UiLanguage.T("По пятницам", "Fridays"), UiLanguage.T("По субботам", "Saturdays"),
                            UiLanguage.T("По воскресеньям", "Sundays") }[i];
                    if ((mask & (1 << i)) != 0) days.Add(weekdays[i]);
                }
                return String.Join(", ", days.ToArray());
            }
            string label = ReminderStore.RepeatLabel(item);
            return Char.ToUpperInvariant(label[0]) + label.Substring(1);
        }

        private static string ReminderListTime(ReminderItem root, ReminderItem shown, DateTime now, out DateTime date)
        {
            bool disabled = ReminderListDisabled(root);
            string value = disabled && root.Repeat != "once" ? root.SyncAnchorLocal ?? root.DueLocal : PlanDueLocal(shown);
            if (!ReminderStore.TryParse(value, out date))
                return UiLanguage.T("Дата неизвестна", "Unknown date");
            if (root.AwaitingRestoreCheck || shown.AwaitingRestoreCheck)
                return UiLanguage.T("Уведомления приостановлены до сверки с облаком",
                    "Alerts paused until checked against the cloud");
            // Only a recurring rule has a configured hour independent of its
            // next day. A one-off would lose its only scheduled date here.
            if (disabled && root.Repeat != "once")
                return date.ToString("HH:mm", CultureInfo.InvariantCulture);
            return date.Date == now.Date ? UiLanguage.T("Сегодня, ", "Today, ") + date.ToString("HH:mm", CultureInfo.InvariantCulture)
                : date.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
        }

        private void RenderManagedReminders(DateTime now)
        {
            _reminderListDay = now.Date;
            _reminderListNext = DateTime.MaxValue;
            var palette = new CloudPalette(_reminderListDark);
            string query = _reminderSearch == null ? "" : _reminderSearch.Text.Trim();
            var open = new List<ReminderItem>();
            var disabled = new List<ReminderItem>();
            // One row per schedule. A detached occurrence may be due before its
            // parent's cursor. Keep its time and status separate from the rule.
            var nearest = new Dictionary<string, ReminderItem>(StringComparer.Ordinal);
            foreach (var item in _reminderDocument.Reminders)
            {
                if (String.IsNullOrEmpty(item.ParentId) || ReminderStore.IsTaskClosed(item) ||
                    item.ExplicitlyActive == false) continue;
                ReminderItem previous;
                if (!nearest.TryGetValue(item.ParentId, out previous) || CompareActiveReminders(item, previous, now) < 0)
                    nearest[item.ParentId] = item;
            }
            Func<ReminderItem, ReminderItem> occurrence = delegate(ReminderItem root)
            {
                ReminderItem child;
                return nearest.TryGetValue(root.Id, out child) && CompareActiveReminders(child, root, now) < 0 ? child : root;
            };
            int total = 0, inactive = 0;
            foreach (var item in _reminderDocument.Reminders)
            {
                if (!String.IsNullOrEmpty(item.ParentId) || ReminderStore.IsInbox(item)) continue;
                bool off = ReminderListDisabled(item);
                total++;
                if (off) inactive++;
                if ((_reminderListFilter == ReminderListFilter.Disabled && !off) ||
                    (query.Length > 0 && item.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0)) continue;
                (off ? disabled : open).Add(item);
            }
            if (_updateReminderCounts != null) _updateReminderCounts(total, inactive);
            open.Sort(delegate(ReminderItem a, ReminderItem b)
            {
                return CompareActiveReminders(occurrence(a), occurrence(b), now);
            });
            disabled.Sort(delegate(ReminderItem a, ReminderItem b)
            {
                int order = StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title);
                return order == 0 ? String.CompareOrdinal(a.Id, b.Id) : order;
            });
            var elements = new List<UIElement>();
            var current = new Dictionary<string, ReminderListRow>(StringComparer.Ordinal);
            bool group = disabled.Count > 0 && _reminderListFilter == ReminderListFilter.All;
            bool expanded = _reminderDisabledExpanded || query.Length > 0;
            if (group)
            {
                if (_reminderDisabledGroup == null)
                {
                    _reminderDisabledGroup = ReminderNavigationTab("", true);
                    _reminderDisabledGroup.Padding = new Thickness(6, 4, 6, 4);
                    _reminderDisabledGroup.BorderThickness = new Thickness(0);
                    System.Windows.Automation.AutomationProperties.SetAutomationId(_reminderDisabledGroup, "reminder-disabled-group");
                    _reminderDisabledGroup.Click += delegate
                    {
                        _reminderDisabledExpanded = !_reminderDisabledExpanded;
                        RenderReminderList();
                    };
                }
                _reminderDisabledGroup.Content = (expanded ? "⌄  " : "›  ") +
                    UiLanguage.T("Выключенные", "Disabled") + " " + disabled.Count;
                _reminderDisabledGroup.Foreground = palette.Secondary;
                _reminderDisabledGroup.IsEnabled = query.Length == 0;
                System.Windows.Automation.AutomationProperties.SetItemStatus(_reminderDisabledGroup,
                    expanded ? UiLanguage.T("Развёрнуто", "Expanded") : UiLanguage.T("Свёрнуто", "Collapsed"));
            }
            if (_reminderListFilter == ReminderListFilter.All)
            {
                var inbox = OrderedInbox(_reminderDocument).FindAll(x => query.Length == 0 ||
                    x.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
                if (inbox.Count != 0)
                {
                    elements.Add(InboxGroupHeading("Inbox", inbox.Count.ToString(), palette));
                    string[] order = OrderedInbox(_reminderDocument).ConvertAll(x=>x.Id).ToArray();
                    bool writable = CanMutateInbox();
                    foreach (var row in inbox) elements.Add(CreateInboxRow(row, false, palette, order, writable));
                    if (open.Count != 0)
                        elements.Add(InboxGroupHeading(UiLanguage.T("Запланированные", "Scheduled"), "", palette));
                }
            }
            foreach (var section in new[] { open, disabled })
            {
                if (section == disabled && group)
                {
                    elements.Add(_reminderDisabledGroup);
                    if (!expanded) break;
                }
                foreach (var item in section)
                {
                    var shown = section == open ? occurrence(item) : item;
                    DateTime time;
                    string label = ReminderListTime(item, shown, now, out time);
                    bool overdue = section == open && time != DateTime.MinValue && time <= now;
                    if (section == open && time > now && time < _reminderListNext) _reminderListNext = time;
                    ReminderListRow row;
                    if (!_reminderRows.TryGetValue(item.Id, out row) || !row.Root.SameState(item) ||
                        !row.Shown.SameState(shown) || row.Time != label || row.Overdue != overdue ||
                        row.Dark != _reminderListDark || row.CanSave != _remindersCanSave)
                    {
                        row = new ReminderListRow { Root = item.Copy(), Shown = shown.Copy(), Time = label,
                            Overdue = overdue, Dark = _reminderListDark, CanSave = _remindersCanSave };
                        row.Card = CreateManagedReminder(row, palette);
                    }
                    elements.Add(row.Card);
                    current.Add(item.Id, row);
                }
            }
            if (elements.Count == 0) elements.Add(EmptyReminderList(query.Length != 0, palette));

            // Keep a live popup attached to its original row until the user closes it.
            // Commands re-check their snapshots, including after cloud replacement.
            foreach (var row in _reminderRows.Values)
            {
                if (!row.Card.ContextMenu.IsOpen) continue;
                ReminderListRow replacement;
                if (current.TryGetValue(row.Root.Id, out replacement)) elements.Remove(replacement.Card);
                int position = _remindersList.Children.IndexOf(row.Card);
                if (position >= 0) elements.Insert(Math.Min(position, elements.Count), row.Card);
                current[row.Root.Id] = row;
            }
            _reminderRows.Clear();
            foreach (var pair in current) _reminderRows.Add(pair.Key, pair.Value);
            var children = _remindersList.Children;
            var desired = new HashSet<UIElement>(elements);
            for (int i = children.Count - 1; i >= 0; i--)
                if (!desired.Contains(children[i])) children.RemoveAt(i);
            for (int i = 0; i < elements.Count; i++)
            {
                if (i < children.Count && children[i] == elements[i]) continue;
                var owner = elements[i] as Border;
                if (owner != null && owner.ContextMenu != null && owner.ContextMenu.IsOpen && children.Contains(owner))
                {
                    // Move other rows around the popup anchor, never detach the anchor.
                    while (children[i] != owner) children.RemoveAt(i);
                    continue;
                }
                if (children.Contains(elements[i])) children.Remove(elements[i]);
                children.Insert(i, elements[i]);
            }
        }

        private UIElement EmptyReminderList(bool searching, CloudPalette palette)
        {
            bool disabled = _reminderListFilter == ReminderListFilter.Disabled;
            var body = new StackPanel { Margin = new Thickness(6, 28, 6, 0) };
            var icon = LucideIcons.Icon(searching ? "search" : disabled ? "bell-off" : "bell", 24, palette.Secondary);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(icon);
            var message = Text(searching ? UiLanguage.T("Ничего не найдено", "Nothing found") :
                disabled ? UiLanguage.T("Нет выключенных напоминаний", "No disabled reminders") :
                UiLanguage.T("Нет напоминаний", "No reminders"), 14, palette.Secondary);
            message.Margin = new Thickness(0, 8, 0, 4);
            message.TextAlignment = TextAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetAutomationId(message, "reminder-empty");
            body.Children.Add(message);
            if (!searching && !disabled)
            {
                var hint = Text(UiLanguage.T("Нажми «Добавить», чтобы создать первое напоминание.", "Click Add to create your first reminder."),
                    12, palette.Secondary);
                hint.TextWrapping = TextWrapping.Wrap;
                hint.TextAlignment = TextAlignment.Center;
                body.Children.Add(hint);
            }
            return body;
        }

        private static FrameworkElement ReminderListMarker(ReminderListRow row, CloudPalette palette)
        {
            bool moved = row.Shown.MovedByUser;
            if (ReminderListDisabled(row.Root) || (!moved && !row.Shown.Snoozed)) return null;
            string label = moved ? UiLanguage.T("Перенесено", "Rescheduled") : UiLanguage.T("Отложено", "Snoozed");
            var icon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(moved ?
                    "M9,20 H5 Q3,20 3,18 V6 Q3,4 5,4 H19 Q21,4 21,6 V10 M7,2 V6 M17,2 V6 M3,9 H21 " +
                    "M22,17 A5,5 0 1 0 12,17 A5,5 0 1 0 22,17 M17,14 V17 L19,18" :
                    "M20,13 A8,8 0 1 0 4,13 A8,8 0 1 0 20,13 M12,8 V13 L15,15 M2,6 L6,2 M18,2 L22,6 M7,19 L5,22 M17,19 L19,22"),
                Stroke = palette.Secondary, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.Uniform, Width = 14, Height = 14, ToolTip = label,
                Margin = new Thickness(0, 2, 5, 0), VerticalAlignment = VerticalAlignment.Top };
            System.Windows.Automation.AutomationProperties.SetAutomationId(icon, moved ? "reminder-rescheduled" : "reminder-snoozed");
            System.Windows.Automation.AutomationProperties.SetName(icon, label);
            return icon;
        }

        private FrameworkElement CreateInboxQuickInput()
        {
            var panel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 2) };
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            panel.Children.Add(line);
            var inputHost = new Grid { Margin = new Thickness(0, 0, 8, 0) };
            _inboxInput = new TextBox { MinHeight = 36, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(10, 4, 10, 4), Name = "InboxQuickTitle" };
            System.Windows.Automation.AutomationProperties.SetAutomationId(_inboxInput, "inbox-quick-title");
            System.Windows.Automation.AutomationProperties.SetName(_inboxInput,
                UiLanguage.T("Название нового дела", "New task title"));
            inputHost.Children.Add(_inboxInput);
            _inboxPlaceholder = Text(UiLanguage.T("Название нового дела…", "New task title…"), 14, PlanColors.Secondary);
            _inboxPlaceholder.Margin = new Thickness(11, 0, 0, 0);
            _inboxPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            _inboxPlaceholder.IsHitTestVisible = false;
            inputHost.Children.Add(_inboxPlaceholder);
            line.Children.Add(inputHost);
            _inboxAdd = ActionButton("+", true);
            _inboxAdd.Margin = new Thickness(0);
            _inboxAdd.Width = 44; _inboxAdd.MinHeight = 36;
            _inboxAdd.FontSize = 21;
            System.Windows.Automation.AutomationProperties.SetAutomationId(_inboxAdd, "inbox-quick-add");
            System.Windows.Automation.AutomationProperties.SetName(_inboxAdd, UiLanguage.T("Добавить дело", "Add task"));
            Grid.SetColumn(_inboxAdd, 1); line.Children.Add(_inboxAdd);
            _inboxError = Text("", 12, PlanColors.Wrong);
            _inboxError.TextWrapping = TextWrapping.Wrap;
            _inboxError.Margin = new Thickness(0, 4, 0, 0);
            _inboxError.Visibility = Visibility.Collapsed;
            panel.Children.Add(_inboxError);
            _inboxReadiness = ActionButton(UiLanguage.T("Подготовить Inbox…", "Prepare Inbox…"), false);
            System.Windows.Automation.AutomationProperties.SetAutomationId(_inboxReadiness, "inbox-readiness");
            _inboxReadiness.Margin = new Thickness(0, 4, 0, 0);
            _inboxReadiness.HorizontalAlignment = HorizontalAlignment.Left;
            _inboxReadiness.Visibility = Visibility.Collapsed;
            _inboxReadiness.Click += delegate { ShowInboxReadiness(); };
            panel.Children.Add(_inboxReadiness);
            bool submitting = false;
            Action submit = delegate
            {
                if (submitting || String.IsNullOrWhiteSpace(_inboxInput.Text)) return;
                submitting = true;
                try
                {
                    if (CreateInboxTask(_inboxInput.Text))
                    {
                        _inboxInput.Clear();
                        _inboxError.Visibility = Visibility.Collapsed;
                    }
                    else ShowInboxMutationError();
                    if (_inboxInput.IsEnabled) _inboxInput.Focus();
                }
                finally { submitting = false; }
            };
            _inboxInput.TextChanged += delegate
            {
                _inboxPlaceholder.Visibility = _inboxInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _inboxAdd.IsEnabled = _inboxInput.IsEnabled && !String.IsNullOrWhiteSpace(_inboxInput.Text);
            };
            _inboxInput.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                submit();
            };
            _inboxAdd.Click += delegate { submit(); };
            _inboxQuick = panel;
            return panel;
        }

        private void StyleInboxQuickInput(CloudPalette palette)
        {
            palette.StyleInput(_inboxInput, UiLanguage.T("Название нового дела", "New task title"));
            _inboxInput.Background = palette.Surface; _inboxInput.Foreground = palette.Text;
            _inboxInput.BorderBrush = palette.Line; _inboxInput.CaretBrush = palette.Accent;
            _inboxPlaceholder.Foreground = palette.Secondary;
            _inboxAdd.Background = _inboxAdd.BorderBrush = palette.Accent;
            _inboxAdd.Foreground = palette.AccentText;
            _inboxError.Foreground = palette.Wrong;
        }

        private void UpdateInboxChrome()
        {
            if (_inboxTab == null || _reminderDocument == null) return;
            string caption = "Inbox " + OrderedInbox(_reminderDocument).Count.ToString(CultureInfo.CurrentCulture);
            if (!Object.Equals(_inboxTab.Content, caption))
            {
                _inboxTab.Content = caption;
                System.Windows.Automation.AutomationProperties.SetName(_inboxTab, caption);
                if (_arrangeReminderToolbar != null) _arrangeReminderToolbar();
            }
            if (_reminderView != ReminderView.Inbox) return;
            bool available = CanMutateInbox();
            _inboxInput.IsEnabled = available;
            _inboxAdd.IsEnabled = available && !String.IsNullOrWhiteSpace(_inboxInput.Text);
            _inboxReadiness.Visibility = available || CanEditInboxGate() ? Visibility.Collapsed : Visibility.Visible;
            if (!available)
            {
                _inboxError.Text = InboxBlockedMessage();
                _inboxError.Visibility = Visibility.Visible;
            }
            else if (_inboxError.Text == InboxBlockedMessage() || _inboxError.Text == UiLanguage.T(
                "Выполняется обмен. Дождитесь его завершения и повторите действие.", "Synchronizing. Wait for completion and try again."))
                _inboxError.Visibility = Visibility.Collapsed;
        }

        private void ShowInboxReadiness()
        {
            var palette=PlanColors;
            var dialog=new Window { Title=UiLanguage.T("Подготовка Inbox","Inbox readiness"), Width=510, MinWidth=320,
                SizeToContent=SizeToContent.Height, Owner=_remindersWindow??(Window)this,
                WindowStartupLocation=WindowStartupLocation.CenterOwner, ResizeMode=ResizeMode.NoResize };
            FluentUi.PrepareWindow(dialog,!LightToday,false);
            dialog.Background=palette.Back; dialog.Foreground=palette.Text;
            var panel=new StackPanel { Margin=new Thickness(18) };
            var scroll=new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, MaxHeight=560 };
            FluentUi.StyleSettingsScroll(scroll); dialog.Content=scroll;
            var caption=Text(UiLanguage.T("Inbox на всех устройствах","Inbox on every device"),18,palette.Text);
            caption.FontWeight=FontWeights.SemiBold; panel.Children.Add(caption);
            var guide=Text(UiLanguage.T("Обновите все устройства, включая те, которые сейчас не в сети. Завершите обмен и разрешите конфликты. Подготовка проверит готовность; старая версия на отключённом устройстве может сохранить прежнее уведомление. После начала подготовки возврат к старым версиям невозможен.",
                "Update every device, including offline devices. Finish synchronization and resolve conflicts. Readiness will be checked; an old offline device may retain its former alert. Downgrading is not supported after preparation starts."),13,palette.Secondary);
            guide.TextWrapping=TextWrapping.Wrap; guide.Margin=new Thickness(0,8,0,10); panel.Children.Add(guide);
            var status=Text("",13,palette.Text); status.TextWrapping=TextWrapping.Wrap; panel.Children.Add(status);
            var controls=new WrapPanel { Margin=new Thickness(0,10,0,0) }; panel.Children.Add(controls);
            bool busy=false,closed=false;
            var commands=new Dictionary<string,Button>(StringComparer.Ordinal);
            string[] commandKeys={"status","prepare","ready","withdraw","activate","recover"};
            Action<int> showCommands=delegate(int mask)
            {
                for(int i=0;i<commandKeys.Length;i++)
                {
                    Button button;
                    if(commands.TryGetValue(commandKeys[i],out button))
                        button.Visibility=((mask&(1<<i))!=0||(i==0&&mask==0))?Visibility.Visible:Visibility.Collapsed;
                }
            };
            dialog.Closed+=delegate {closed=true;};
            Action<string> run=delegate(string operation)
            {
                if(busy || Interlocked.CompareExchange(ref _reminderSyncBusy,1,0)!=0)
                {status.Text=UiLanguage.T("Дождитесь завершения обмена.","Wait for sync to finish.");return;}
                busy=true;controls.IsEnabled=false;status.Text=UiLanguage.T("Проверяем готовность…","Checking readiness…");
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string result=""; Exception issue=null; int flags=1;
                    ReminderSyncClient client=null;
                    try
                    {
                        var settings=ReminderSyncSettings.Load();
                        if(settings==null||!settings.IsConfigured)
                            throw new InvalidOperationException("Sync settings unavailable");
                        var writer=ReminderStore.WithSyncWriter(store=>store);
                        client=new ReminderSyncClient(writer,settings.CreateStore(),delegate(Func<SqliteReminderStore,object> action)
                        {
                            object applied=ReminderStore.WithSyncWriter(action);
                            if(applied is ReminderSyncApplyResult) ReloadRemindersAfterCloudSync();
                            return applied;
                        });
                        if(operation=="status")
                        {
                            if((client.GetInboxGateActions()&1)!=0)client.Synchronize();
                        }
                        else if(operation=="prepare")client.PrepareInboxActivation();
                        else if(operation=="ready")client.MarkInboxReady();
                        else if(operation=="withdraw")client.WithdrawInboxReadiness();
                        else if(operation=="activate")client.ActivateInbox();
                        else if(operation=="recover")client.ReviewInboxRecovery();
                    }
                    catch(Exception error){issue=error;ConfigStore.Log(new IOException(SafeReminderSyncError(error)));}
                    finally
                    {
                        if(client!=null)
                        {
                            try { flags=client.GetInboxGateActions(); result=client.GetInboxGateStatus(); }
                            catch(Exception error) { if(issue==null)issue=error; }
                        }
                        Interlocked.Exchange(ref _reminderSyncBusy,0);
                    }
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        busy=false;
                        if(!closed)
                        {
                            controls.IsEnabled=true;
                            showCommands(flags);
                            string details=TranslateInboxGateStatus(result);
                            status.Text=issue==null?details:UiLanguage.T("Не удалось подтвердить готовность. Данные и очередь сохранены. Проверьте обновления и синхронизацию на всех устройствах.",
                                "Readiness could not be verified. Data and queue are retained. Check updates and synchronization on all devices.")+
                                (String.IsNullOrEmpty(details)?"":"\n\n"+details);
                        }
                        ReloadRemindersAfterCloudSync();
                        UpdateReminderList();
                    }));
                });
            };
            foreach(var command in new[]{new[]{"status",UiLanguage.T("Проверить","Check")},
                new[]{"prepare",UiLanguage.T("Начать подготовку","Start preparation")},
                new[]{"ready",UiLanguage.T("Это устройство готово","This device is ready")},
                new[]{"withdraw",UiLanguage.T("Отменить готовность","Withdraw readiness")},
                new[]{"activate",UiLanguage.T("Включить Inbox","Enable Inbox")},
                new[]{"recover",UiLanguage.T("Повторить проверку безопасности","Retry safety check")}})
            {
                string action=command[0];
                var button=palette.Button("InboxGate-"+action,command[1],action=="activate");
                button.Margin=new Thickness(0,0,5,5); controls.Children.Add(button);
                commands.Add(action,button);
                button.Click+=delegate
                {
                    if(action=="prepare"||action=="activate"||action=="recover")
                    {
                        if(!ConfirmReminderAction(dialog,UiLanguage.T("Подтверждаете, что обновлены все установки, включая отключённые устройства, и старые версии больше не используются?",
                            "Confirm that every installation, including offline devices, is updated and no old version will be used."),UiLanguage.T("Подтвердить","Confirm")))return;
                    }
                    run(action);
                };
            }
            showCommands(1);
            dialog.Loaded+=delegate {run("status");};
            dialog.ShowDialog();
        }

        private static string TranslateInboxGateStatus(string text)
        {
            if (text == "Inbox available locally.") return UiLanguage.T("Inbox доступен локально.","Inbox available locally.");
            if (text == "Inbox requires snapshot synchronization.") return UiLanguage.T("Сначала завершите синхронизацию.","Finish synchronization first.");
            if (text.StartsWith("Inbox blocked:",StringComparison.Ordinal))
                return UiLanguage.T("Проверка безопасности не пройдена. Обновите все устройства и повторите проверку. Изменения сохраняются в очереди.",
                    "Safety check failed. Update all devices and retry. Changes remain in the queue.");
            if (text == "Inbox active.") return UiLanguage.T("Inbox включён на всех подготовленных устройствах.","Inbox active.");
            if (text == "Inbox activated; final reconciliation pending.")
                return UiLanguage.T("Inbox включён. Ожидается окончательная проверка обмена.","Inbox activated; final reconciliation pending.");
            return text.Replace("Inbox not activated.",UiLanguage.T("Inbox ещё не включён.","Inbox not activated."))
                .Replace(" Devices: ",UiLanguage.T(" Устройства: "," Devices: "))
                .Replace(" (application versions not verified).",UiLanguage.T(" (версии ещё не проверены)."," (application versions not verified)."))
                .Replace("Inbox readiness: ",UiLanguage.T("Готовность устройств: ","Inbox readiness: "))
                .Replace("Pending ordinary: ",UiLanguage.T("Изменения в очереди: ","Pending ordinary: "))
                .Replace(", held: ",UiLanguage.T(", новые дела ожидают: ",", held: "))
                .Replace(", conflicts: ",UiLanguage.T(", конфликты: ",", conflicts: "))
                .Replace("Last successful sync: ",UiLanguage.T("Последний успешный обмен: ","Last successful sync: "))
                .Replace("unknown",UiLanguage.T("неизвестно","unknown"))
                .Replace("Publication unsettled.",UiLanguage.T("Обмен не завершён.","Publication unsettled."));
        }

        private void ShowInboxMutationError(ReminderItem expected=null)
        {
            string message = !CanMutateInbox() ? InboxBlockedMessage() :
                UiLanguage.T("Не удалось сохранить изменение. Повторите действие.", "Could not save the change. Try again.");
            if(expected!=null&&CanMutateInbox())
            {
                if(CurrentReminder(expected)==null) message=ChangedTaskMessage();
                else if(ReminderStore.SupportsFirstMerge)
                {
                    try
                    {
                        string root=String.IsNullOrEmpty(expected.ParentId)?expected.Id:expected.ParentId;
                        if(ReminderStore.WithSyncWriter(store=> { foreach(var row in store.ReadSyncConflicts()) if(row.SeriesId==root) return true; return false; }))
                            message=UiLanguage.T("Сначала разрешите конфликт этого напоминания.","Resolve the conflict for this reminder first.");
                    } catch(Exception error) { ConfigStore.Log(new IOException(SafeReminderSyncError(error))); }
                }
            }
            if (_reminderView == ReminderView.Inbox && _inboxError != null)
            {
                _inboxError.Text = message;
                _inboxError.Visibility = Visibility.Visible;
            }
            else MessageBox.Show(_remindersWindow ?? this, message, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private Border InboxGroupHeading(string name, string tally, CloudPalette palette)
        {
            var panel = new DockPanel { Margin = new Thickness(8, 5, 8, 5) };
            if (tally.Length != 0)
            {
                var count = Text(tally, 12, palette.Secondary);
                count.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(count, Dock.Right); panel.Children.Add(count);
            }
            var title = Text(name, 14, palette.Text); title.FontWeight = FontWeights.SemiBold;
            panel.Children.Add(title);
            return new Border { Background = palette.Surface, CornerRadius = new CornerRadius(6),
                Margin = new Thickness(0, 5, 0, 3), Child = panel };
        }

        private void RenderInboxList()
        {
            var scroll = _reminderScroll;
            double offset = scroll == null ? 0 : scroll.VerticalOffset;
            _reminderRows.Clear();
            _remindersList.Children.Clear();
            var palette = PlanColors;
            var rows = OrderedInbox(_reminderDocument);
            if (rows.Count == 0)
            {
                var label = Text(UiLanguage.T("Здесь будут дела без срока", "Tasks without a due date go here"), 14, palette.Secondary);
                label.Margin = new Thickness(4, 12, 4, 0);
                _remindersList.Children.Add(label);
            }
            else
            {
                var order=rows.ConvertAll(x=>x.Id).ToArray();
                bool writable=CanMutateInbox();
                foreach (var row in rows) _remindersList.Children.Add(CreateInboxRow(row,true,palette,order,writable));
            }
            if (scroll != null) scroll.ScrollToVerticalOffset(offset);
        }

        private static DateTime? InboxTodayDue(DateTime now)
        {
            DateTime target = now.AddMinutes(30);
            target = target.Date.AddHours(target.Hour).AddMinutes(target.Minute);
            if (target.Date != now.Date) target = now.Date.AddMinutes(1439);
            return target > now && !TimeZoneInfo.Local.IsInvalidTime(target) ? (DateTime?)target : null;
        }

        private void OpenInboxScheduleMenu(ReminderItem expected, Button calendar)
        {
            if (!CanMutateInbox() || CurrentReminder(expected) == null) { ShowInboxMutationError(); return; }
            var menu = ReminderPlanMenu();
            menu.Items.Add(PlanMenuHeading(UiLanguage.T("Назначить срок", "Set due date"), true));
            DateTime now = DateTime.Now;
            var today = InboxTodayDue(now);
            var tomorrow = now.Date.AddDays(1).AddHours(9);
            Action<DateTime> assign = delegate(DateTime due)
            {
                if (!AssignInboxTask(expected, due)) ShowInboxMutationError();
            };
            if (today.HasValue)
                AddPlanMenuItem(menu, "inbox-schedule-today", UiLanguage.T("Сегодня", "Today") +
                    "    " + today.Value.ToString("HH:mm"), delegate { assign(today.Value); });
            else menu.Items.Add(new MenuItem {
                Header = UiLanguage.T("Сегодня: нет будущего времени", "Today: no future time"), IsEnabled = false });
            AddPlanMenuItem(menu, "inbox-schedule-tomorrow", UiLanguage.T("Завтра", "Tomorrow") + "    09:00",
                delegate { assign(tomorrow); });
            AddPlanMenuItem(menu, "inbox-schedule-custom", UiLanguage.T("Выбрать дату и время…", "Choose date and time…"),
                delegate { OpenMovePicker(expected, null, true); });
            calendar.ContextMenu = menu;
            menu.PlacementTarget = calendar;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void EditInboxTitle(ReminderItem expected)
        {
            if (!CanMutateInbox() || CurrentReminder(expected) == null) { ShowInboxMutationError(); return; }
            var palette = PlanColors;
            string caption = UiLanguage.T("Изменить название", "Rename task");
            var dialog = new Window { Title = "AppShelf — " + caption, Width = 440, MinWidth = 320,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = _remindersWindow ?? (Window)this, ResizeMode = ResizeMode.NoResize };
            FluentUi.PrepareWindow(dialog, !LightToday, false);
            dialog.Background = palette.Back; dialog.Foreground = palette.Text;
            var body = new StackPanel { Margin = new Thickness(18) }; dialog.Content = body;
            var title = new TextBox { Text = expected.Title, MinHeight = 36, FontSize = 14, Name = "InboxRenameTitle" };
            palette.StyleInput(title, UiLanguage.T("Название", "Title")); body.Children.Add(title);
            var err = Text("",12,palette.Wrong); err.TextWrapping = TextWrapping.Wrap; body.Children.Add(err);
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; body.Children.Add(row);
            var save = palette.Button("InboxRenameSave", UiLanguage.T("Сохранить", "Save"), true);
            var cancel = palette.Button("InboxRenameCancel", UiLanguage.T("Отмена", "Cancel"), false);
            save.IsDefault = true; cancel.IsCancel = true;
            row.Children.Add(save); row.Children.Add(cancel);
            cancel.Click += delegate { dialog.Close(); };
            save.Click += delegate
            {
                var live = CurrentReminder(expected);
                if (live == null || !CanMutateInbox() || String.IsNullOrWhiteSpace(title.Text))
                {
                    err.Text = String.IsNullOrWhiteSpace(title.Text) ? UiLanguage.T("Введите название", "Enter a title") : ChangedTaskMessage();
                    return;
                }
                if (title.Text.Trim() == live.Title) { dialog.Close(); return; }
                var pending = _reminderDocument.Stage(); var copy = live.Copy(); copy.Title = title.Text.Trim();
                pending.Reminders[pending.Reminders.IndexOf(live)] = copy;
                if (CommitInboxDocument(pending)) dialog.Close(); else err.Text = ChangedTaskMessage();
            };
            dialog.Loaded += delegate { title.SelectAll(); title.Focus(); };
            dialog.ShowDialog();
        }

        private sealed class InboxDrag
        {
            internal ReminderItem Expected;
            internal string[] Order;
        }
        private const string InboxDragFormat = "AppShelf.REM002.Inbox.Row";

        private Border CreateInboxRow(ReminderItem item, bool drag, CloudPalette palette, string[] order, bool canEdit)
        {
            var expected = item.Copy();
            var card = new Border { Tag = item.Id, MinHeight = 40, Padding = new Thickness(0, 2, 0, 2),
                BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = palette.Line, Background = Brushes.Transparent };
            System.Windows.Automation.AutomationProperties.SetAutomationId(card, "inbox-row");
            System.Windows.Automation.AutomationProperties.SetName(card, item.Title);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(drag ? 28 : 5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            card.Child = grid;
            bool writable = canEdit && !item.AwaitingRestoreCheck;
            var title = Text(item.Title, 14, palette.Text);
            title.VerticalAlignment = VerticalAlignment.Center; title.TextWrapping = TextWrapping.Wrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis; title.LineHeight = 19;
            title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; title.MaxHeight = 38;
            title.ToolTip = item.Title; title.Margin = new Thickness(3,0,5,0);
            Grid.SetColumn(title,1); grid.Children.Add(title);
            title.MouseLeftButtonUp += delegate { if (writable) EditInboxTitle(expected); };

            var check = new CheckBox { Template = LightToday ? CreatePlanCheckTemplate(22, palette.Accent, palette.Secondary, palette.Hover, palette.Line) :
                PlanCheckTemplate.Value, IsChecked = false, Width = 34, Height = 34,
                IsEnabled = writable, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            check.FocusVisualStyle = FluentUi.FocusVisualStyleFor(palette.Accent,8);
            System.Windows.Automation.AutomationProperties.SetAutomationId(check,"inbox-complete");
            System.Windows.Automation.AutomationProperties.SetName(check,UiLanguage.T("Выполнить: ", "Complete: ")+item.Title);
            check.Checked += delegate { if (!RemoveInboxTask(expected,false)) { check.IsChecked = false; ShowInboxMutationError(); } };
            Grid.SetColumn(check,2); grid.Children.Add(check);
            var calendar = ReminderPlanIcon("calendar-days", UiLanguage.T("Назначить срок: ", "Set due date: ")+item.Title,"inbox-calendar");
            calendar.IsEnabled = writable;
            calendar.Content = LucideIcons.Icon("calendar-days",17,palette.Accent);
            calendar.Click += delegate { OpenInboxScheduleMenu(expected,calendar); };
            Grid.SetColumn(calendar,3); grid.Children.Add(calendar);
            var more = ReminderPlanIcon("ellipsis",UiLanguage.T("Действия: ", "Actions: ")+item.Title,"inbox-more");
            var menu = ReminderPlanMenu();
            AddPlanMenuItem(menu,"inbox-rename",UiLanguage.T("Изменить название", "Rename"),delegate { EditInboxTitle(expected); });
            int index = Array.IndexOf(order,item.Id);
            if(index>0) AddPlanMenuItem(menu,"inbox-up",UiLanguage.T("Выше", "Move up"),
                delegate { if(!ReorderInboxTask(expected,order,index-1)) ShowInboxMutationError(); });
            if(index>=0 && index<order.Length-1) AddPlanMenuItem(menu,"inbox-down",UiLanguage.T("Ниже", "Move down"),
                delegate { if(!ReorderInboxTask(expected,order,index+1)) ShowInboxMutationError(); });
            menu.Items.Add(new Separator());
            AddPlanMenuItem(menu,"inbox-delete",UiLanguage.T("Удалить", "Delete"),delegate { RemoveInboxTask(expected,true); });
            ((MenuItem)menu.Items[menu.Items.Count-1]).Foreground=palette.Wrong;
            more.IsEnabled=writable; more.ContextMenu=menu;
            more.Click+=delegate { menu.PlacementTarget=more; menu.IsOpen=true; };
            card.ContextMenu=menu;
            Grid.SetColumn(more,4); grid.Children.Add(more);

            if(drag)
            {
                var grip=LucideIcons.Icon("grip-vertical",17,palette.Secondary);
                var handle=new Border { Background=Brushes.Transparent, Child=grip, Cursor=writable?Cursors.SizeNS:Cursors.Arrow,
                    Width=28, Height=34, VerticalAlignment=VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(handle,UiLanguage.T("Перетащить: ", "Drag: ")+item.Title);
                grid.Children.Add(handle);
                Point? start=null;
                handle.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) { if(writable)start=e.GetPosition(handle); };
                handle.PreviewMouseLeftButtonUp+=delegate { start=null; };
                handle.PreviewMouseMove+=delegate(object sender,MouseEventArgs e)
                {
                    if(!start.HasValue || e.LeftButton!=MouseButtonState.Pressed) {start=null;return;}
                    Point point=e.GetPosition(handle);
                    if(Math.Abs(point.Y-start.Value.Y)<SystemParameters.MinimumVerticalDragDistance &&
                       Math.Abs(point.X-start.Value.X)<SystemParameters.MinimumHorizontalDragDistance) return;
                    start=null;
                    if(!CanMutateInbox() || CurrentReminder(expected)==null)return;
                    DragDrop.DoDragDrop(handle,new DataObject(InboxDragFormat,new InboxDrag{Expected=expected,Order=order}),DragDropEffects.Move);
                };
                Action reset=delegate {card.BorderBrush=palette.Line;card.BorderThickness=new Thickness(0,0,0,1);};
                card.AllowDrop=writable;
                card.DragOver+=delegate(object sender,DragEventArgs e)
                {
                    var data=e.Data.GetDataPresent(InboxDragFormat,false)?e.Data.GetData(InboxDragFormat,false) as InboxDrag:null;
                    e.Effects=data==null||data.Expected.Id==expected.Id?DragDropEffects.None:DragDropEffects.Move;
                    if(e.Effects==DragDropEffects.Move)
                    {
                        card.BorderBrush=palette.Accent;
                        card.BorderThickness=e.GetPosition(card).Y<card.ActualHeight/2?new Thickness(0,2,0,1):new Thickness(0,0,0,2);
                        if(_reminderScroll!=null)
                        {
                            double y=e.GetPosition(_reminderScroll).Y;
                            if(y<35)_reminderScroll.LineUp();
                            else if(y>_reminderScroll.ViewportHeight-35)_reminderScroll.LineDown();
                        }
                    }
                    e.Handled=true;
                };
                card.DragLeave+=delegate {reset();};
                card.Drop+=delegate(object sender,DragEventArgs e)
                {
                    reset(); e.Handled=true;
                    var data=e.Data.GetDataPresent(InboxDragFormat,false)?e.Data.GetData(InboxDragFormat,false) as InboxDrag:null;
                    if(data==null||data.Expected.Id==expected.Id)return;
                    int from=Array.IndexOf(data.Order,data.Expected.Id), to=Array.IndexOf(data.Order,expected.Id);
                    if(from<0||to<0){ShowInboxMutationError();return;}
                    int position=to+(e.GetPosition(card).Y>=card.ActualHeight/2?1:0)-(from<to?1:0);
                    if(!ReorderInboxTask(data.Expected,data.Order,position))ShowInboxMutationError();
                };
            }
            return card;
        }

        private const long InboxRankStep = 1024L;

        private static List<ReminderItem> OrderedInbox(ReminderDocument document, string excluding = null)
        {
            var rows = document.Reminders.FindAll(x => ReminderStore.IsInbox(x) && x.Id != excluding &&
                ReminderStore.IsValid(x));
            rows.Sort(delegate(ReminderItem a, ReminderItem b)
            {
                long ar, br;
                ReminderStore.IsValidInboxRank(a.InboxRank, out ar);
                ReminderStore.IsValidInboxRank(b.InboxRank, out br);
                int order = ar.CompareTo(br);
                return order == 0 ? String.CompareOrdinal(a.Id, b.Id) : order;
            });
            return rows;
        }

        // Work on staged copies only. Rebalance is rank-only and atomic.
        private static string RankForInboxInsertion(ReminderDocument pending, string excluding, int position)
        {
            var rows = OrderedInbox(pending, excluding);
            if (position < 0 || position > rows.Count) throw new ArgumentOutOfRangeException("position");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                decimal? lo = position == 0 ? (decimal?)null :
                    Decimal.Parse(rows[position - 1].InboxRank, CultureInfo.InvariantCulture);
                decimal? hi = position == rows.Count ? (decimal?)null :
                    Decimal.Parse(rows[position].InboxRank, CultureInfo.InvariantCulture);
                decimal rank = !lo.HasValue && !hi.HasValue ? InboxRankStep :
                    !lo.HasValue ? hi.Value - InboxRankStep :
                    !hi.HasValue ? lo.Value + InboxRankStep :
                    lo.Value + Decimal.Floor((hi.Value - lo.Value) / 2);
                if (rank >= Int64.MinValue && rank <= Int64.MaxValue &&
                    (!lo.HasValue || rank > lo.Value) && (!hi.HasValue || rank < hi.Value))
                    return ((long)rank).ToString(CultureInfo.InvariantCulture);
                for (int i = 0; i < rows.Count; i++)
                {
                    var copy = rows[i].Copy();
                    copy.InboxRank = checked((i + 1L) * InboxRankStep).ToString(CultureInfo.InvariantCulture);
                    pending.Reminders[pending.Reminders.IndexOf(rows[i])] = copy;
                    rows[i] = copy;
                }
            }
            throw new InvalidOperationException("Inbox rank interval cannot be allocated.");
        }

        private static ReminderItem NewInboxItem(string id, string title, string rank, ReminderItem previous = null)
        {
            return new ReminderItem { Id = id, Title = title.Trim(), Kind = "inbox", InboxRank = rank,
                ScheduleEpoch = Guid.NewGuid().ToString("D"), Repeat = "once", Active = false,
                ExplicitlyActive = true, TaskCompleted = false, Favorite = previous != null && previous.Favorite };
        }

        private static ReminderItem ScheduleInboxItem(ReminderItem previous, string title, DateTime due)
        {
            return new ReminderItem { Id = previous.Id, Title = title.Trim(), Kind = "scheduled",
                ScheduleEpoch = Guid.NewGuid().ToString("D"), Active = true, ExplicitlyActive = true,
                Repeat = "once", DueLocal = ReminderStore.ToValue(due), OriginalDueLocal = ReminderStore.ToValue(due),
                SyncAnchorLocal = ReminderStore.ToValue(due), OnceDeliveryConsumed = false, TaskCompleted = false,
                Favorite = previous.Favorite };
        }

        private bool CanEditInboxGate()
        {
            if (!_remindersCanSave || _reminderDocument == null) return false;
            if (!ReminderStore.SupportsFirstMerge) return true;
            try { return ReminderStore.WithSyncWriter(store => store.CanEditInbox()); }
            catch (Exception error) { ConfigStore.Log(new IOException(SafeReminderSyncError(error))); return false; }
        }

        private bool CanMutateInbox()
        {
            return Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) == 0 && CanEditInboxGate();
        }

        private string InboxBlockedMessage()
        {
            if (!_remindersCanSave) return UiLanguage.T("Сохранение заблокировано из-за ошибки хранилища.", "Saving is blocked by a storage error.");
            if (Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) != 0)
                return UiLanguage.T("Выполняется обмен. Дождитесь его завершения и повторите действие.",
                    "Synchronizing. Wait for completion and try again.");
            return UiLanguage.T("Inbox недоступен. Завершите синхронизацию и убедитесь, что все устройства обновлены перед включением Inbox.",
                "Inbox is unavailable. Finish synchronization and ensure all devices are updated before enabling Inbox.");
        }

        private bool CommitInboxDocument(ReminderDocument pending)
        {
            if (!CanMutateInbox()) return false;
            var previous = _reminderDocument.Reminders;
            foreach (var row in previous)
            {
                var next = pending.Reminders.Find(x => x.Id == row.Id);
                if ((next == null || !row.SameState(next)) && !CanWriteSeries(row.Id)) return false;
            }
            pending.Version = 2;
            if (!SaveReminders(pending)) return false;
            // Preserve live object identities for existing editors; replace only
            // changed state after the transaction (including journal) succeeds.
            var old = new Dictionary<string, ReminderItem>(StringComparer.Ordinal);
            foreach (var row in previous) old.Add(row.Id, row);
            _reminderDocument.Version = pending.Version;
            previous.Clear();
            foreach (var row in pending.Reminders)
            {
                ReminderItem live;
                if (old.TryGetValue(row.Id, out live))
                {
                    old.Remove(row.Id);
                    if (live.ScheduleEpoch != row.ScheduleEpoch || ReminderStore.IsInbox(row))
                        _dismissedReminderAlertIds.Remove(row.Id);
                    if (!Object.ReferenceEquals(live, row)) live.ApplyFrom(row);
                    previous.Add(live);
                }
                else previous.Add(row);
            }
            // A series conversion removes its obsolete detached rows. Their
            // dismissal tokens must not survive the successful type transition.
            foreach (string removed in old.Keys) _dismissedReminderAlertIds.Remove(removed);
            RefreshReminderViewsAfterMutation();
            return true;
        }

        private bool CreateInboxTask(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || !CanMutateInbox()) return false;
            var pending = _reminderDocument.Stage();
            pending.Reminders.Add(NewInboxItem(Guid.NewGuid().ToString("N"), name,
                RankForInboxInsertion(pending, null, OrderedInbox(pending).Count)));
            return CommitInboxDocument(pending);
        }

        private static bool EligibleForInbox(ReminderItem row)
        {
            if (row == null || ReminderStore.IsInbox(row) || !ReminderStore.IsValid(row) ||
                !String.IsNullOrEmpty(row.ParentId) || row.AwaitingRestoreCheck || row.SyncLocalOnly ||
                row.ExplicitlyActive == false) return false;
            if (row.Repeat != "once")
                return row.Active && ReminderStore.IsReminderEnabled(row) && !ReminderStore.IsTaskClosed(row);
            return (!ReminderStore.IsTaskClosed(row) || row.SkipReason == "dayEnded") &&
                (ReminderStore.IsReminderEnabled(row) || row.PendingAlert ||
                    row.TaskCompleted == false && row.OnceDeliveryConsumed == true || row.SkipReason == "dayEnded");
        }

        private static string InboxConversionLabel(ReminderItem root)
        {
            return root.Repeat != "once" ? UiLanguage.T("Всю серию в Inbox", "Move entire series to Inbox") :
                UiLanguage.T("В Inbox", "Move to Inbox");
        }

        private static string InboxConversionPrompt(ReminderItem root)
        {
            return root.Repeat != "once" ?
                UiLanguage.T("Перенести всю серию в Inbox? Повторения и назначенные сроки будут отменены.",
                    "Move the entire series to Inbox? Recurrences and scheduled deadlines will be cancelled.") :
                UiLanguage.T("Перенести в Inbox? Срок и уведомление будут сняты.",
                    "Move to Inbox? The due date and notification will be cancelled.");
        }

        private bool SameInboxConversionChildren(ReminderItem root, List<ReminderItem> children)
        {
            return _reminderDocument != null &&
                _reminderDocument.Reminders.FindAll(x => x.ParentId == root.Id).Count == children.Count &&
                !children.Exists(x => CurrentReminder(x) == null);
        }

        private static void RetireConvertedSeriesChildren(ReminderDocument pending, ReminderItem root)
        {
            // The new Inbox root gets a fresh scheduleEpoch. Removing all old
            // projections rather than creating per-slot tombstones is intentional:
            // the existing sync envelope carries the generation change atomically.
            if (root != null && root.Repeat != "once")
                pending.Reminders.RemoveAll(x => x.ParentId == root.Id);
        }

        // Keep the one confirmed intent while the network pass owns the
        // mutation boundary. A progress window has only a cancellation action;
        // there is no second confirmation and no premature success.
        private bool WaitForReminderExchange()
        {
            if (Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)==0) return true;
            var dialog=NewReminderWindow(UiLanguage.T("Сохранение напоминания","Saving reminder"),390,160);
            dialog.Owner=_remindersWindow??(Window)this;
            dialog.SizeToContent=SizeToContent.Height; dialog.ResizeMode=ResizeMode.NoResize;
            var body=new StackPanel{Margin=new Thickness(18)};
            dialog.Content=body;
            var note=Text(UiLanguage.T("Выполняется обмен. Изменение будет сохранено после его завершения.",
                "Synchronizing. The change will be saved after sync."),13,PlanColors.Text);
            note.TextWrapping=TextWrapping.Wrap; body.Children.Add(note);
            var cancel=ActionButton(UiLanguage.T("Отмена","Cancel"),false); cancel.Margin=new Thickness(0,12,0,0);
            body.Children.Add(cancel); cancel.Click+=delegate { dialog.Close(); };
            var timer=new DispatcherTimer(DispatcherPriority.Background,dialog.Dispatcher){Interval=TimeSpan.FromMilliseconds(200)};
            bool completed=false; DateTime until=DateTime.UtcNow.AddMinutes(2);
            timer.Tick+=delegate
            {
                if(Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)==0)
                { completed=true; dialog.Close(); }
                else if(DateTime.UtcNow>=until)
                {
                    timer.Stop();
                    note.Text=UiLanguage.T("Обмен ещё не завершён. Изменение не сохранено. Повторите действие позднее.",
                        "Sync is still running. The change was not saved. Try again later.");
                    cancel.Content=UiLanguage.T("Закрыть","Close");
                }
            };
            dialog.Closed+=delegate { timer.Stop(); };
            timer.Start(); dialog.ShowDialog(); return completed;
        }

        private bool ReturnToInbox(ReminderItem expected)
        {
            if (!CanEditInboxGate() || !EligibleForInbox(expected) || CurrentReminder(expected) == null) return false;
            // Modal confirmation permits dispatch/sync; preserve the exact root
            // and child set the user agreed to retire, not a later series edit.
            var children = _reminderDocument.Reminders.FindAll(x => x.ParentId == expected.Id).ConvertAll(x => x.Copy());
            if (!ConfirmReminderAction(ReminderDialogOwner(), InboxConversionPrompt(expected), UiLanguage.T("В Inbox", "Move to Inbox"))) return true;
            if (Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)!=0 && !WaitForReminderExchange()) return true;
            var live = CurrentReminder(expected);
            if (live == null || !EligibleForInbox(live) || !CanMutateInbox() ||
                !SameInboxConversionChildren(expected, children)) return false;
            var pending = _reminderDocument.Stage();
            pending.Reminders[pending.Reminders.IndexOf(live)] = NewInboxItem(live.Id, live.Title,
                RankForInboxInsertion(pending, null, OrderedInbox(pending).Count), live);
            RetireConvertedSeriesChildren(pending, live);
            return CommitInboxDocument(pending);
        }

        private bool AssignInboxTask(ReminderItem expected, DateTime due)
        {
            if (!CanMutateInbox() || !ReminderStore.IsInbox(expected) || due <= DateTime.Now ||
                due.Second != 0 || due.Millisecond != 0 || TimeZoneInfo.Local.IsInvalidTime(due)) return false;
            var live = CurrentReminder(expected);
            if (live == null || live.AwaitingRestoreCheck) return false;
            var pending = _reminderDocument.Stage();
            pending.Reminders[pending.Reminders.IndexOf(live)] = ScheduleInboxItem(live, live.Title, due);
            return CommitInboxDocument(pending);
        }

        private bool RemoveInboxTask(ReminderItem expected, bool confirm)
        {
            if (!CanMutateInbox() || !ReminderStore.IsInbox(expected) || CurrentReminder(expected) == null) return false;
            if (confirm && !ConfirmReminderAction(_remindersWindow,
                UiLanguage.T("Удалить дело «", "Delete task «") + expected.Title + "»?",
                UiLanguage.T("Удалить", "Delete"))) return false;
            var live = CurrentReminder(expected);
            if (live == null) return false;
            var pending = _reminderDocument.Stage();
            pending.Reminders.Remove(live);
            return CommitInboxDocument(pending);
        }

        private bool ReorderInboxTask(ReminderItem expected, string[] order, int position)
        {
            if (!CanMutateInbox() || CurrentReminder(expected) == null || !ReminderStore.IsInbox(expected)) return false;
            var rows = OrderedInbox(_reminderDocument);
            if (rows.Count != order.Length) return false;
            for (int i = 0; i < order.Length; i++) if (rows[i].Id != order[i]) return false;
            int current = rows.FindIndex(x => x.Id == expected.Id);
            if (current < 0 || position < 0 || position >= rows.Count || current == position) return current == position;
            var pending = _reminderDocument.Stage();
            var live = CurrentReminder(expected);
            var copy = live.Copy();
            copy.InboxRank = RankForInboxInsertion(pending, live.Id, position);
            pending.Reminders[pending.Reminders.IndexOf(live)] = copy;
            return CommitInboxDocument(pending);
        }

        private ReminderItem CurrentReminder(ReminderItem expected)
        {
            if (!_remindersCanSave || _reminderDocument == null) return null;
            var current = _reminderDocument.Reminders.Find(delegate(ReminderItem row) { return row.Id == expected.Id; });
            return current != null && current.SameState(expected) ? current : null;
        }

        private void DeleteManagedReminder(ReminderItem expected)
        {
            if (CurrentReminder(expected) == null) return;
            var children = _reminderDocument.Reminders.FindAll(x => x.ParentId == expected.Id);
            var snapshots = children.ConvertAll(x => x.Copy());
            bool series = expected.Repeat != "once";
            if (!ConfirmReminderAction(ReminderDialogOwner(),
                (series ? UiLanguage.T("Удалить всю серию «", "Delete the entire series «") :
                    UiLanguage.T("Удалить напоминание «", "Delete reminder «")) + expected.Title +
                (expected.SyncLocalOnly
                    ? UiLanguage.T("» на этом устройстве?", "» on this device?")
                    : series ? UiLanguage.T("»? Все её срабатывания на всех устройствах будут удалены.",
                        "»? All its occurrences on all devices will be deleted.")
                    : UiLanguage.T("» на всех синхронизируемых устройствах?", "» on all synced devices?")),
                UiLanguage.T("Удалить", "Delete"))) return;
            // The modal dialog can run concurrently with a delivery or a cloud refresh.
            if (CurrentReminder(expected) == null ||
                _reminderDocument.Reminders.FindAll(x => x.ParentId == expected.Id).Count != snapshots.Count ||
                snapshots.Exists(x => CurrentReminder(x) == null) || !CanWriteSeries(expected.Id))
            {
                MessageBox.Show(ReminderDialogOwner(), ChangedTaskMessage(), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var pending = _reminderDocument.Stage();
            pending.Reminders.RemoveAll(x => x.Id == expected.Id || x.ParentId == expected.Id);
            if (!SaveReminders(pending)) return;
            _reminderDocument.Reminders.RemoveAll(x => x.Id == expected.Id || x.ParentId == expected.Id);
            _dismissedReminderAlertIds.Remove(expected.Id);
            foreach (var child in snapshots) _dismissedReminderAlertIds.Remove(child.Id);
            RefreshReminderViewsAfterMutation();
        }

        private Border CreateManagedReminder(ReminderListRow row, CloudPalette palette)
        {
            ReminderItem expected = row.Root;
            bool disabled = ReminderListDisabled(expected);
            var card = new Border { Tag = expected.Id, Background = Brushes.Transparent, BorderBrush = palette.Line,
                BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 3, 0, 3),
                MinHeight = 44, Focusable = true, FocusVisualStyle = FluentUi.FocusVisualStyleFor(palette.Accent, 6),
                Cursor = Cursors.Hand };
            System.Windows.Automation.AutomationProperties.SetAutomationId(card, "reminder-row");
            System.Windows.Automation.AutomationProperties.SetName(card, expected.Title);
            card.MouseEnter += delegate { card.Background = palette.Hover; };
            card.MouseLeave += delegate { card.Background = Brushes.Transparent; };
            var body = new DockPanel();
            card.Child = body;
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
            body.Children.Add(info);
            var title = Text(expected.Title, 14, disabled ? palette.Secondary : palette.Text);
            title.FontWeight = disabled ? FontWeights.Normal : FontWeights.SemiBold;
            title.TextWrapping = TextWrapping.Wrap;
            title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            title.LineHeight = 19;
            title.MaxHeight = 2 * title.LineHeight;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.ToolTip = expected.Title;
            System.Windows.Automation.AutomationProperties.SetAutomationId(title, "reminder-title");
            info.Children.Add(title);
            var schedule = new DockPanel();
            var marker = ReminderListMarker(row, palette);
            if (marker != null) schedule.Children.Add(marker);
            string repeat = ReminderListRepeat(expected);
            string details = row.Time + (repeat.Length == 0 ? "" : " · " + repeat);
            var summary = Text(details, 12, palette.Secondary);
            summary.TextWrapping = TextWrapping.Wrap;
            if (row.Overdue)
            {
                if (repeat.Length == 0) summary.Foreground = palette.Wrong;
                else
                {
                    summary.Inlines.Clear();
                    summary.Inlines.Add(new System.Windows.Documents.Run(row.Time) { Foreground = palette.Wrong });
                    summary.Inlines.Add(new System.Windows.Documents.Run(" · " + repeat) { Foreground = palette.Secondary });
                }
            }
            System.Windows.Automation.AutomationProperties.SetAutomationId(summary, "reminder-summary");
            System.Windows.Automation.AutomationProperties.SetName(summary, details);
            schedule.Children.Add(summary);
            info.Children.Add(schedule);
            card.ToolTip = details;

            Action edit = delegate
            {
                var live = CurrentReminder(expected);
                if (live != null) EditReminder(live);
            };
            card.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.Handled) return;
                e.Handled = true;
                edit();
            };
            card.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (card.IsKeyboardFocused && e.Key == Key.Enter) { e.Handled = true; edit(); }
            };
            var menu = new ContextMenu();
            FluentUi.ApplyMenuTheme(menu, palette.Surface, palette.Text, palette.Line,
                palette.Secondary, palette.Accent, palette.Hover);
            card.ContextMenu = menu;
            var editAction = ActiveReminderMenuItem("reminder-edit", UiLanguage.T("Редактировать", "Edit"), edit);
            var toggle = ActiveReminderMenuItem("reminder-toggle", disabled ?
                UiLanguage.T("Включить", "Enable") : UiLanguage.T("Выключить", "Disable"),
                delegate
                {
                    DateTime due;
                    if (disabled && (ReminderStore.IsTaskClosed(expected) ||
                        (expected.Repeat == "once" && ReminderStore.TryParse(expected.DueLocal, out due) && due <= DateTime.Now)))
                    {
                        var live = CurrentReminder(expected);
                        if (live != null) ShowReminderEditor(live, null, false, true);
                    }
                    else ChangeReminderEnabled(expected, disabled);
                });
            var remove = ActiveReminderMenuItem("reminder-delete", UiLanguage.T("Удалить", "Delete"),
                delegate { DeleteManagedReminder(expected); });
            remove.Foreground = palette.Wrong;
            menu.Items.Add(editAction);
            if (!disabled && EligibleForInbox(expected))
                menu.Items.Add(ActiveReminderMenuItem("reminder-to-inbox", InboxConversionLabel(expected),
                    delegate { if (!ReturnToInbox(expected)) ShowInboxMutationError(expected); }));
            menu.Items.Add(toggle);
            menu.Items.Add(new Separator());
            menu.Items.Add(remove);
            menu.Closed += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_reminderView == ReminderView.Active && _remindersList != null) RenderReminderList();
                }));
            };
            return card;
        }

        private void ShowReminderTaskReschedule(ReminderItem expected)
        {
            ShowReminderMoveDialog(expected, null);
        }

        private void ShowReminderMoveDialog(ReminderItem expected, PlanSlot slot)
        {
            OpenMovePicker(expected, slot, false);
        }

        private string MoveWarning(PlanSlot slot, DateTime when)
        {
            if (slot == null) return "";
            string message = "";
            if (ReminderStore.IsQuietHour(slot.Parent ?? slot.Expected, when))
                message = UiLanguage.T("Выбранное время попадает в тихие часы. ", "The chosen time falls in quiet hours. ");
            DateTime start = when < slot.Due ? when.AddTicks(-1) : slot.Due;
            DateTime end = when < slot.Due ? slot.Due.AddTicks(-1) : when;
            DateTime? next = NextOtherDeadline(slot, start, end);
            if (next.HasValue && next.Value <= end)
                message += UiLanguage.T("Пересечение с другим сроком серии ", "Crosses another occurrence at ") +
                    next.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) +
                    UiLanguage.T(". Оба дела сохранятся. ", ". Both tasks will remain. ");
            return message.Length == 0 ? "" : message + UiLanguage.T("Перенести на ", "Move to ") +
                when.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + "?";
        }

        private void OpenMovePicker(ReminderItem expected, PlanSlot slot, bool today)
        {
            if (!_remindersCanSave) return;
            bool inbox = ReminderStore.IsInbox(expected);
            string title = inbox ? UiLanguage.T("Назначить срок", "Set due date") :
                UiLanguage.T("Перенести срабатывание", "Reschedule occurrence");
            bool dark = !today || _reminderListDark;
            var palette = new CloudPalette(dark);
            Window dialog;
            if (today)
            {
                dialog = new Window { Title = "AppShelf — " + title, Width = 480, MinWidth = 320,
                    SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    UseLayoutRounding = true };
                FluentUi.PrepareWindow(dialog, dark, false);
                FluentUi.StyleReminderInputs(dialog, dark);
                dialog.Background = palette.Back;
                dialog.Foreground = palette.Text;
                dialog.SourceInitialized += delegate { FitReminderEditor(dialog); };
            }
            else dialog = NewReminderWindow(title, 440, 470);
            dialog.Owner = ReminderDialogOwner();
            StackPanel panel = new StackPanel { Margin = new Thickness(today ? 16 : 20) };
            ScrollViewer moveScroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(moveScroll);
            dialog.Content = moveScroll;
            DateTime now = DateTime.Now;
            DateTime initial = inbox ? InboxTodayDue(now) ?? now.Date.AddDays(1).AddHours(9) : slot != null && slot.Due > now ? slot.Due : now.AddHours(1);
            if (!inbox && today && (slot == null || slot.Due <= now) && initial.Date != now.Date)
                initial = now.Date.AddMinutes(1439);
            TextBlock reminderName = Text(expected.Title, 14, palette.Text);
            if (today) reminderName.FontWeight = FontWeights.SemiBold;
            reminderName.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(reminderName);
            if (slot != null)
            {
                TextBlock origin = Text((expected.Repeat != "once" || !String.IsNullOrEmpty(expected.ParentId)
                    ? UiLanguage.T("Только это срабатывание: ", "This occurrence only: ")
                    : UiLanguage.T("Исходное время: ", "Scheduled for: ")) +
                    (today ? slot.Due.ToString("d", CultureInfo.CurrentCulture) + " " +
                        slot.Due.ToString("HH:mm", CultureInfo.InvariantCulture) :
                        slot.Due.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)), 13, palette.Secondary);
                origin.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(origin);
            }
            DatePicker day = new DatePicker {
                Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag),
                SelectedDate = initial.Date, SelectedDateFormat = DatePickerFormat.Short,
                Margin = new Thickness(0, 12, 0, 10) };
            ReminderTimePicker time = new ReminderTimePicker(initial, palette) { Margin = new Thickness(0, 0, 0, 8) };
            if (today)
            {
                var fields = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                var dateBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                var timeBox = new StackPanel();
                string dateLabel = UiLanguage.T("Дата", "Date");
                System.Windows.Automation.AutomationProperties.SetName(day, dateLabel);
                dateBox.Children.Add(palette.Label(dateLabel, 12, palette.Secondary));
                day.Margin = new Thickness(0, 4, 0, 8);
                day.MinHeight = 38;
                dateBox.Children.Add(day);
                timeBox.Children.Add(palette.Label(UiLanguage.T("Время (ЧЧ:ММ)", "Time (HH:MM)"), 12, palette.Secondary));
                time.Margin = day.Margin;
                timeBox.Children.Add(time);
                fields.Children.Add(dateBox);
                fields.Children.Add(timeBox);
                fields.SizeChanged += delegate
                {
                    double width = fields.ActualWidth;
                    dateBox.Width = width < 322 ? Math.Max(0, width - 12) : (width - 12) * 0.55;
                    timeBox.Width = width < 322 ? width : Math.Floor((width - 12) * 0.45);
                };
                panel.Children.Add(fields);
            }
            else
            {
                panel.Children.Add(day);
                panel.Children.Add(time);
            }
            string invalidMoveDate = null;
            day.SelectedDateChanged += delegate { invalidMoveDate = null; };
            day.DateValidationError += delegate(object sender, DatePickerDateValidationErrorEventArgs e)
            { e.ThrowException = false; invalidMoveDate = e.Text; };
            if (today) GuardMoveDate(day, delegate(string value) { invalidMoveDate = value; });
            panel.Children.Add(time.QuickChoices(day, delegate { return DateTime.Now; }, delegate { invalidMoveDate = null; },
                today ? _config.ReminderQuickTimes : null));
            TextBlock validation = Text(initial <= now && today ?
                UiLanguage.T("На сегодня нет допустимого будущего времени. Выберите другую дату.", "No future time remains today. Select another date.") : "",
                12, today ? palette.Wrong : MutedBrush);
            validation.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(validation);
            string moveLabel = inbox ? UiLanguage.T("Назначить срок", "Set due date") : UiLanguage.T("Перенести", "Reschedule");
            Button save = today ? palette.Button("Move", moveLabel, true) : ActionButton(moveLabel, true);
            save.Margin = new Thickness(0, 12, 0, 0);
            save.Click += delegate
            {
                DateTime date;
                TimeSpan selected;
                TextBox dateInput = day.Template == null ? null : day.Template.FindName("PART_TextBox", day) as TextBox;
                string dateText = invalidMoveDate ?? (dateInput == null ? day.Text : dateInput.Text);
                bool validDate = today ? TryReminderDate(dateText, out date) :
                    DateTime.TryParse(dateText, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out date);
                if (!validDate ||
                    !time.TryGetTime(out selected) || date.Date.Add(selected) <= DateTime.Now ||
                    TimeZoneInfo.Local.IsInvalidTime(date.Date.Add(selected)))
                {
                    validation.Text = UiLanguage.T("Выбери будущие дату и время.", "Select a future date and time.");
                    return;
                }
                DateTime chosen = date.Date.Add(selected);
                if (slot != null && chosen == slot.Due)
                {
                    validation.Text = UiLanguage.T("Выберите другое время.", "Choose another time.");
                    return;
                }
                if (slot != null && !CanMovePlanSlot(slot, DateTime.Now)) { validation.Text = ChangedTaskMessage(); return; }
                if (inbox)
                {
                    if (AssignInboxTask(expected, chosen)) dialog.Close();
                    else validation.Text = ChangedTaskMessage();
                    return;
                }
                string warning = MoveWarning(slot, chosen);
                if (warning.Length != 0 && !ConfirmReminderAction(dialog, warning, UiLanguage.T("Перенести", "Reschedule"))) return;
                if (warning != MoveWarning(slot, chosen)) { validation.Text = ChangedTaskMessage(); return; }
                if (ApplyReminderTaskActionsCore(new[] { expected }, "reschedule", chosen, true, slot))
                    dialog.Close();
                else validation.Text = ChangedTaskMessage();
            };
            string cancelLabel = UiLanguage.T("Отмена", "Cancel");
            Button cancel = today ? palette.Button("Cancel", cancelLabel, false) : ActionButton(cancelLabel, false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.Close(); };
            if (today)
            {
                var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
                save.Margin = new Thickness(0, 0, 4, 0);
                cancel.Margin = new Thickness(4, 0, 0, 0);
                actions.Children.Add(save);
                actions.Children.Add(cancel);
                panel.Children.Add(actions);
            }
            else
            {
                panel.Children.Add(save);
                panel.Children.Add(cancel);
            }
            dialog.ShowDialog();
        }

        // DatePicker otherwise accepts time-only input or drops an invalid suffix on blur.
        private static void GuardMoveDate(DatePicker day, Action<string> pending)
        {
            day.Loaded += delegate
            {
                var input = day.Template.FindName("PART_TextBox", day) as TextBox;
                if (input == null) return;
                Action guard = delegate
                {
                    DateTime date;
                    string entered = input.Text;
                    if (TryReminderDate(entered, out date) || String.IsNullOrWhiteSpace(entered)) return;
                    var previous = day.SelectedDate;
                    input.Text = previous.HasValue ? previous.Value.ToString("d") : "";
                    pending(entered);
                    day.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!day.IsLoaded || previous != day.SelectedDate) return;
                        input.Text = entered;
                        pending(null);
                    }));
                };
                input.PreviewLostKeyboardFocus += delegate { guard(); };
                input.PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) guard(); };
            };
        }

        private void EditReminder(ReminderItem existing)
        {
            EditReminderAt(existing, null, false);
        }

        // Keep validation and preview on the same clock and recurrence rules as Save.
        private sealed class ReminderEditorDraft
        {
            internal DateTime Due;
            internal string Title, Repeat;
            internal bool Active, Quiet;
            internal int Weekdays, Hours, Start, End;

            internal bool SameSchedule(ReminderItem source)
            {
                DateTime original;
                return source != null && ReminderStore.TryParse(source.DueLocal, out original) &&
                    Due == original.AddSeconds(-original.Second) && Repeat == source.Repeat &&
                    (Repeat != "custom_weekdays" || Weekdays == source.RepeatWeekdays) &&
                    (Repeat != "hourly" || (Hours == ReminderStore.HourlyInterval(source) &&
                        Quiet == source.QuietHoursEnabled && (!Quiet ||
                        (Start == source.QuietStartHour && End == source.QuietEndHour))));
            }

            internal bool RequiresNewDue(ReminderItem existing, DateTime now)
            {
                if (existing == null || !Active || existing.Repeat != "once") return false;
                DateTime prior;
                if (!ReminderStore.TryParse(existing.SkippedScheduledDueLocal ?? existing.DueLocal, out prior)) return true;
                bool closed = ReminderStore.IsTaskClosed(existing);
                if (!closed && (ReminderStore.IsReminderEnabled(existing) || prior > now)) return false;
                return Due <= now || Due == prior.AddSeconds(-prior.Second);
            }

            internal ReminderItem Build(ReminderItem existing, string id, out DateTime first)
            {
                first = Due;
                string name = existing != null && Title == existing.Title ? existing.Title : Title.Trim();
                bool restart = Active && ReminderStore.IsTaskClosed(existing);
                if (!restart && SameSchedule(existing))
                {
                    // Preserve the actual cursor (including seconds), pending alert, snooze,
                    // local overrides, exceptions, sync anchor and delivery state on a rename.
                    var copy = existing.Copy();
                    if (!ReminderStore.IsTaskClosed(existing) && ReminderStore.IsReminderEnabled(existing) != Active)
                        copy = ReminderStore.WithReminderEnabled(existing, Active);
                    copy.Title = name;
                    return copy;
                }

                var edited = new ReminderItem {
                    Id = restart ? ReminderStore.RestartId(existing.Id) : id, Title = name,
                    Repeat = Repeat, Active = true, TaskCompleted = false,
                    RepeatWeekdays = Repeat == "custom_weekdays" ? (int?)Weekdays : null,
                    RepeatHours = Repeat == "hourly" && Hours > 1 ? (int?)Hours : null,
                    QuietHoursEnabled = Quiet,
                    QuietStartHour = Quiet ? (int?)Start : null, QuietEndHour = Quiet ? (int?)End : null,
                    Favorite = existing != null && existing.Favorite,
                    Kind = existing == null || restart ? null : existing.Kind,
                    ScheduleEpoch = existing == null || restart ? null : existing.ScheduleEpoch,
                    ParentId = existing == null ? null : existing.ParentId,
                    ExcludedSlots = existing == null || Repeat == "once" ? null : existing.ExcludedSlots
                };
                if (ReminderStore.IsWeekdayRepeat(Repeat))
                    first = ReminderStore.FirstSelectedWeekday(Due, ReminderStore.WeekdayMask(Repeat, Weekdays));
                else if (Quiet) first = ReminderStore.FirstAllowedHourly(edited, Due);
                if (Repeat == "monthly" || Repeat == "yearly")
                {
                    DateTime previous;
                    bool keep = existing != null && existing.Repeat == Repeat &&
                        ReminderStore.TryParse(existing.DueLocal, out previous) && previous.Date == Due.Date;
                    edited.RepeatDay = keep ? existing.RepeatDay ?? Due.Day : Due.Day;
                    if (Repeat == "yearly") edited.RepeatMonth = keep ? existing.RepeatMonth ?? Due.Month : Due.Month;
                }
                edited.DueLocal = ReminderStore.ToValue(first);
                if (Repeat == "once")
                {
                    // This is an explicit change to the root schedule. Retaining its old
                    // slot would turn the edit into a local snooze in the sync journal.
                    // A detached occurrence, on the other hand, keeps its parent slot.
                    edited.OriginalDueLocal = !restart && existing != null && !String.IsNullOrEmpty(existing.ParentId)
                        ? existing.OriginalDueLocal ?? existing.DueLocal : edited.DueLocal;
                    edited.OccurrenceRepeat = existing == null ? null : existing.OccurrenceRepeat;
                }
                else if (ReminderStore.IsExcludedSlot(edited, first))
                {
                    edited = ReminderStore.AfterOccurrence(edited, first);
                    if (!ReminderStore.TryParse(edited.DueLocal, out first))
                        throw new ArgumentOutOfRangeException("Due");
                }
                ReminderStore.PreserveReminderIntent(edited, restart ? null : existing);
                if (restart)
                {
                    edited.AwaitingRestoreCheck = existing.AwaitingRestoreCheck;
                    edited.SyncLocalOnly = existing.SyncLocalOnly;
                }
                if (ReminderStore.IsReminderEnabled(edited) != Active || edited.Active != Active)
                    edited = ReminderStore.WithReminderEnabled(edited, Active);
                return edited;
            }
        }

        internal static DateTime ReminderEditorInitialDue(DateTime now, DateTime? selectedDate)
        {
            DateTime due = now.AddMinutes(30);
            if (!selectedDate.HasValue) return due;
            if (selectedDate.Value.Date > now.Date) return selectedDate.Value.Date.AddHours(9);
            // At 23:59 keep the selected day and prompt for another date.
            return due.Date == now.Date ? due : now.Date.AddHours(23).AddMinutes(59);
        }

        internal static bool TryReminderDate(string text, out DateTime value)
        {
            var culture = CultureInfo.CurrentCulture;
            var pattern = culture.DateTimeFormat.ShortDatePattern;
            string compact = pattern.Replace("dd", "d").Replace("MM", "M");
            return DateTime.TryParseExact(text, new[] { pattern, compact, "yyyy'-'MM'-'dd" }, culture,
                DateTimeStyles.AllowWhiteSpaces, out value);
        }

        private static void FitReminderEditor(Window dialog)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
            var source = PresentationSource.FromVisual(dialog);
            if (handle == IntPtr.Zero || source == null || source.CompositionTarget == null) return;
            var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var scale = source.CompositionTarget.TransformFromDevice;
            var bounds = new Rect(scale.Transform(new Point(work.Left, work.Top)),
                scale.Transform(new Point(work.Right, work.Bottom)));
            dialog.MinWidth = Math.Min(320, bounds.Width);
            dialog.MinHeight = Math.Min(180, bounds.Height);
            dialog.MaxHeight = bounds.Height;
            dialog.MaxWidth = bounds.Width;
            dialog.Width = Math.Min(bounds.Width, 480);
            if (!dialog.IsLoaded || Double.IsNaN(dialog.Top) || Double.IsNaN(dialog.Left)) return;
            double top = Math.Max(bounds.Top, Math.Min(dialog.Top, bounds.Bottom - dialog.ActualHeight));
            double left = Math.Max(bounds.Left, Math.Min(dialog.Left, bounds.Right - dialog.Width));
            if (Math.Abs(dialog.Top - top) > 0.5) dialog.Top = top;
            if (Math.Abs(dialog.Left - left) > 0.5) dialog.Left = left;
        }

        private static CheckBox ReminderToggle(string name, string label, bool enabled, CloudPalette palette,
            ControlTemplate template)
        {
            var toggle = new CheckBox {
                Name = name, Content = label, IsChecked = enabled, Foreground = palette.Text,
                Background = palette.Secondary, BorderBrush = palette.Accent,
                HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 30, FontSize = 14,
                FocusVisualStyle = FluentUi.FocusVisualStyleFor(palette.Accent, 6),
                Cursor = Cursors.Hand, Template = template };
            System.Windows.Automation.AutomationProperties.SetName(toggle, label);
            return toggle;
        }

        private static ControlTemplate ReminderCheckTemplate(bool weekday)
        {
            // Retain native checkbox input, UI Automation and keyboard toggling.
            string content = weekday ? @"
 <Border Name='Track' CornerRadius='7' Background='{TemplateBinding Background}' Padding='5,6'>
  <TextBlock Name='Day' Text='{Binding Content,RelativeSource={RelativeSource TemplatedParent}}'
             Foreground='{TemplateBinding Foreground}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
 </Border>" : @"
 <DockPanel>
  <Border Name='Track' DockPanel.Dock='Right' Background='{TemplateBinding Background}' Width='39'
          Height='21' CornerRadius='11' Padding='3' Margin='6,0,0,0'>
   <Ellipse Name='Knob' Width='15' Height='15' HorizontalAlignment='Left'
            Fill='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'/>
  </Border>
  <TextBlock Text='{Binding Content,RelativeSource={RelativeSource TemplatedParent}}'
             Foreground='{TemplateBinding Foreground}' TextWrapping='Wrap' VerticalAlignment='Center'/>
 </DockPanel>";
            string selected = weekday ? @"
   <Setter TargetName='Day' Property='Foreground' Value='{Binding Tag,RelativeSource={RelativeSource TemplatedParent}}'/>
   <Setter Property='FontWeight' Value='SemiBold'/>" : @"
   <Setter TargetName='Knob' Property='HorizontalAlignment' Value='Right'/>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='CheckBox'>
 <Grid Background='Transparent'>" + content + @"</Grid>
 <ControlTemplate.Triggers>
  <Trigger Property='IsChecked' Value='True'>
   <Setter TargetName='Track' Property='Background' Value='{Binding BorderBrush,RelativeSource={RelativeSource TemplatedParent}}'/>" + selected + @"
  </Trigger>
  <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Track' Property='Opacity' Value='0.86'/></Trigger>
  <Trigger Property='IsPressed' Value='True'><Setter TargetName='Track' Property='Opacity' Value='0.70'/></Trigger>
 </ControlTemplate.Triggers>
</ControlTemplate>");
        }

        private void EditReminderAt(ReminderItem existing, DateTime? selectedDate, bool wholeSeries)
        {
            ShowReminderEditor(existing, selectedDate, wholeSeries, false);
        }

        private void ShowReminderEditor(ReminderItem existing, DateTime? selectedDate, bool wholeSeries, bool enable)
        {
            if (!_remindersCanSave) return;
            ReminderItem expected = existing == null ? null : existing.Copy();
            var expectedChildren = expected == null ? null :
                _reminderDocument.Reminders.FindAll(x => x.ParentId == expected.Id).ConvertAll(x => x.Copy());
            bool closed = ReminderStore.IsTaskClosed(expected);
            bool initiallyActive = expected == null || enable || (!closed && ReminderStore.IsReminderEnabled(expected));
            DateTime due;
            if (expected == null || !ReminderStore.TryParse(expected.DueLocal, out due))
                due = ReminderEditorInitialDue(DateTime.Now, selectedDate);
            string id = expected == null ? Guid.NewGuid().ToString("N") : expected.Id;
            bool dark = CloudDarkTheme(); // Reminder editor
            var palette = new CloudPalette(dark);
            Window dialog = new Window {
                Owner = ReminderDialogOwner(), Width = 480, MinWidth = Math.Min(320, SystemParameters.WorkArea.Width),
                MinHeight = 180, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, UseLayoutRounding = true };
            FluentUi.PrepareWindow(dialog, dark, false);
            FluentUi.StyleReminderInputs(dialog, dark);
            dialog.Background = palette.Back;
            dialog.Foreground = palette.Text;
            bool dragging = false;
            dialog.SourceInitialized += delegate { FitReminderEditor(dialog); };
            dialog.Loaded += delegate { FitReminderEditor(dialog); };
            dialog.SizeChanged += delegate { if (!dragging) FitReminderEditor(dialog); };
            dialog.LocationChanged += delegate { if (!dragging) FitReminderEditor(dialog); };

            DockPanel root = new DockPanel { Margin = new Thickness(19, 5, 19, 9) };
            dialog.Content = new Border { BorderBrush = palette.Line, BorderThickness = new Thickness(1), Child = root };
            var footer = new Border { Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(0, 10, 0, 0),
                BorderBrush = palette.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            var actions = new WrapPanel();
            var footerStack = new StackPanel();
            footer.Child = footerStack; footerStack.Children.Add(actions);
            var deferredSaveStatus=Text("",12,palette.Secondary);
            deferredSaveStatus.TextWrapping=TextWrapping.Wrap;
            deferredSaveStatus.Margin=new Thickness(0,6,0,0);
            deferredSaveStatus.Visibility=Visibility.Collapsed;
            footerStack.Children.Add(deferredSaveStatus);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            Button save = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            save.IsDefault = true;
            save.Background = save.BorderBrush = palette.Accent;
            save.Foreground = palette.AccentText;
            save.Margin = new Thickness(0, 0, 10, 0);
            save.MinWidth = 112; save.MinHeight = 35;
            actions.Children.Add(save);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.Background = palette.Surface; cancel.BorderBrush = palette.Line;
            cancel.Foreground = palette.Text;
            cancel.Margin = new Thickness(0); cancel.MinWidth = 92; cancel.MinHeight = 35;
            actions.Children.Add(cancel);
            var header = new DockPanel { Margin = new Thickness(-4, 0, -9, 9), Background = Brushes.Transparent };
            var close = palette.Button("ReminderEditorClose", UiLanguage.T("Закрыть", "Close"), false, true);
            var cross = (System.Windows.Shapes.Path)FluentUi.MenuGlyph("close");
            cross.Stroke = palette.Secondary;
            close.Content = cross;
            close.MinWidth = 30;
            close.Margin = new Thickness(0);
            close.Click += delegate { dialog.Close(); };
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            var heading = Text("", 16, palette.Text);
            heading.FontWeight = FontWeights.SemiBold;
            heading.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(heading);
            header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (close.IsMouseOver || e.LeftButton != MouseButtonState.Pressed) return;
                e.Handled = true;
                // Clamping every mouse move to the old work area would trap
                // the editor on its original monitor.
                dragging = true;
                try { dialog.DragMove(); }
                catch (InvalidOperationException) { }
                finally { dragging = false; FitReminderEditor(dialog); }
            };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            FluentUi.StyleSettingsScroll(scroll);
            root.Children.Add(scroll);
            var panel = new StackPanel();
            scroll.Content = panel;
            Func<string, TextBlock> label = delegate(string text)
            {
                var block = Text(text, 12, palette.Secondary);
                block.TextWrapping = TextWrapping.Wrap;
                block.Margin = new Thickness(0, 0, 0, 4);
                return block;
            };
            TextBlock status = label("");
            status.Visibility = Visibility.Collapsed;
            panel.Children.Add(status);
            string nameLabel = UiLanguage.T("Название", "Title");
            panel.Children.Add(label(nameLabel));
            TextBox title = new TextBox { Name = "ReminderTitle", MinHeight = 35, Padding = new Thickness(10, 4, 10, 4),
                VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14,
                Background = palette.Surface, Foreground = palette.Text, BorderBrush = palette.Line,
                CaretBrush = palette.Accent, Text = expected == null ? "" : expected.Title };
            System.Windows.Automation.AutomationProperties.SetName(title, nameLabel);
            panel.Children.Add(title);
            var titleError = new StackPanel();
            panel.Children.Add(titleError);

            bool initialInbox = ReminderStore.IsInbox(expected), inboxMode = initialInbox;
            bool showMode = expected == null || initialInbox || EligibleForInbox(expected);
            var selector = new StackPanel { Margin = new Thickness(0, 9, 0, 0),
                Visibility = showMode ? Visibility.Visible : Visibility.Collapsed };
            panel.Children.Add(selector);
            selector.Children.Add(label(UiLanguage.T("Срок", "Due")));
            var modeChoices = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            selector.Children.Add(modeChoices);
            var scheduledChoice = palette.Button("ReminderScheduledMode", UiLanguage.T("По расписанию", "Scheduled"), false);
            var inboxChoice = palette.Button("ReminderInboxMode", UiLanguage.T("Без срока · Inbox", "No due date · Inbox"), false);
            scheduledChoice.Margin = new Thickness(0, 0, 4, 0);
            inboxChoice.Margin = new Thickness(4, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(scheduledChoice, "reminder-scheduled-mode");
            System.Windows.Automation.AutomationProperties.SetAutomationId(inboxChoice, "reminder-inbox-mode");
            modeChoices.Children.Add(scheduledChoice); modeChoices.Children.Add(inboxChoice);
            var inboxHint = label("");
            inboxHint.Margin = new Thickness(0, 6, 0, 0);
            selector.Children.Add(inboxHint);
            var scheduledFields = new StackPanel();
            panel.Children.Add(scheduledFields);
            var schedule = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            schedule.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            schedule.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            schedule.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            schedule.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            scheduledFields.Children.Add(schedule);
            string dateLabel = UiLanguage.T("Дата", "Date");
            TextBlock dateHeading = label(dateLabel);
            schedule.Children.Add(dateHeading);
            var day = new DatePicker { Name = "ReminderDate",
                Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag),
                SelectedDate = due.Date, SelectedDateFormat = DatePickerFormat.Short, MinHeight = 36 };
            System.Windows.Automation.AutomationProperties.SetName(day, dateLabel);
            Grid.SetRow(day, 1); schedule.Children.Add(day);
            var timeLabel = label(UiLanguage.T("Время (ЧЧ:ММ)", "Time (HH:MM)"));
            Grid.SetColumn(timeLabel, 1); schedule.Children.Add(timeLabel);
            var time = new ReminderTimePicker(due, palette);
            Grid.SetRow(time, 1); Grid.SetColumn(time, 1); schedule.Children.Add(time);
            schedule.SizeChanged += delegate
            {
                bool wrap = schedule.ActualWidth < Math.Max(316, time.MinWidth * 2.25);
                if (wrap && schedule.RowDefinitions.Count == 2)
                {
                    schedule.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    schedule.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                day.Margin = new Thickness(0, 0, wrap ? 0 : 12, wrap ? 8 : 0);
                foreach (UIElement item in schedule.Children) Grid.SetColumnSpan(item, wrap ? 2 : 1);
                Grid.SetColumn(timeLabel, wrap ? 0 : 1); Grid.SetColumn(time, wrap ? 0 : 1);
                Grid.SetRow(timeLabel, wrap ? 2 : 0); Grid.SetRow(time, wrap ? 3 : 1);
            };
            var dueError = new StackPanel();
            scheduledFields.Children.Add(dueError);
            string pendingInvalidDate = null;
            Action refresh = delegate { };
            FrameworkElement quick = time.QuickChoices(day, delegate { return DateTime.Now; },
                delegate { pendingInvalidDate = null; refresh(); }, _config.ReminderQuickTimes);
            quick.Margin = new Thickness(0, 9, 0, 0);
            scheduledFields.Children.Add(quick);
            var repeatLabel = label(UiLanguage.T("Повтор", "Repeat"));
            repeatLabel.Margin = new Thickness(0, 9, 0, 4);
            scheduledFields.Children.Add(repeatLabel);
            ComboBox repeat = new ComboBox { Name = "ReminderRepeat", MinHeight = 36, FontSize = 14 };
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Один раз", "Once"), Tag = "once" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Каждый час", "Every hour"), Tag = "hourly" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Ежедневно", "Daily"), Tag = "daily" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Еженедельно", "Weekly"), Tag = "weekly" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Ежемесячно", "Monthly"), Tag = "monthly" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Ежегодно", "Yearly"), Tag = "yearly" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("По будням", "Weekdays"), Tag = "weekdays" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("По выходным", "Weekends"), Tag = "weekends" });
            repeat.Items.Add(new ComboBoxItem { Content = UiLanguage.T("По выбранным дням недели", "Selected weekdays"), Tag = "custom_weekdays" });
            string repeatMode = expected == null ? "once" : expected.Repeat;
            if (initialInbox) repeat.IsEnabled = false;
            repeat.SelectedIndex = 0;
            for (int i = 0; i < repeat.Items.Count; i++)
            {
                ComboBoxItem option = repeat.Items[i] as ComboBoxItem;
                if (option != null && (string)option.Tag == repeatMode)
                {
                    repeat.SelectedIndex = i;
                    break;
                }
            }
            scheduledFields.Children.Add(repeat);
            StackPanel weekdayPicker = new StackPanel { Margin = new Thickness(0, 10, 0, 4) };
            weekdayPicker.Visibility = repeatMode == "custom_weekdays" ? Visibility.Visible : Visibility.Collapsed;
            weekdayPicker.Children.Add(Text(UiLanguage.T("Дни недели", "Days of the week"), 12, palette.Secondary));
            WrapPanel dayChoicesPanel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            weekdayPicker.Children.Add(dayChoicesPanel);
            string[] dayLabels = { UiLanguage.T("Пн", "Mon"), UiLanguage.T("Вт", "Tue"), UiLanguage.T("Ср", "Wed"), UiLanguage.T("Чт", "Thu"), UiLanguage.T("Пт", "Fri"), UiLanguage.T("Сб", "Sat"), UiLanguage.T("Вс", "Sun") };
            string[] dayNames = { UiLanguage.T("Понедельник", "Monday"), UiLanguage.T("Вторник", "Tuesday"), UiLanguage.T("Среда", "Wednesday"), UiLanguage.T("Четверг", "Thursday"),
                UiLanguage.T("Пятница", "Friday"), UiLanguage.T("Суббота", "Saturday"), UiLanguage.T("Воскресенье", "Sunday") };
            System.Windows.Automation.AutomationProperties.SetName(repeat, repeatLabel.Text);
            bool daysInitialized = repeatMode == "custom_weekdays";
            int initialMask = daysInitialized ? expected.RepeatWeekdays.GetValueOrDefault() : 0;
            var weekdayChoices = new CheckBox[7];
            ControlTemplate dayTemplate = ReminderCheckTemplate(true);
            for (int i = 0; i < weekdayChoices.Length; i++)
            {
                var choice = ReminderToggle("ReminderWeekday" + i, dayLabels[i], (initialMask & (1 << i)) != 0,
                    palette, dayTemplate);
                choice.Tag = palette.AccentText;
                choice.Foreground = palette.Text;
                choice.Background = palette.Surface;
                choice.MinWidth = 55;
                choice.Margin = new Thickness(0, 0, 5, 4);
                choice.ToolTip = dayNames[i];
                System.Windows.Automation.AutomationProperties.SetName(choice, dayNames[i]);
                weekdayChoices[i] = choice;
                dayChoicesPanel.Children.Add(choice);
            }
            scheduledFields.Children.Add(weekdayPicker);
            var hourlyPanel = new StackPanel { Margin = new Thickness(0, 9, 0, 0) };
            var intervalRow = new Grid();
            intervalRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            intervalRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            var intervalPanel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            string intervalName = UiLanguage.T("Интервал", "Interval");
            intervalPanel.Children.Add(label(intervalName));
            var repeatHours = new ComboBox { Name = "ReminderRepeatHours", MinHeight = 35 };
            System.Windows.Automation.AutomationProperties.SetName(repeatHours, intervalName);
            for (int h = 1; h <= 24; h++)
                repeatHours.Items.Add(new ComboBoxItem { Content = h == 1 ? UiLanguage.T("1 час", "1 hour") :
                    h.ToString(CultureInfo.InvariantCulture) + UiLanguage.T(" ч", " h") });
            repeatHours.SelectedIndex = repeatMode == "hourly" ? ReminderStore.HourlyInterval(expected) - 1 : 0;
            intervalPanel.Children.Add(repeatHours);
            intervalRow.Children.Add(intervalPanel);
            ControlTemplate switchTemplate = ReminderCheckTemplate(false);
            var quietEnabled = ReminderToggle("ReminderQuietEnabled", UiLanguage.T("Тихие часы", "Quiet hours"),
                repeatMode == "hourly" && expected.QuietHoursEnabled, palette, switchTemplate);
            quietEnabled.Tag = palette.AccentText;
            Grid.SetColumn(quietEnabled, 1);
            intervalRow.Children.Add(quietEnabled);
            hourlyPanel.Children.Add(intervalRow);
            var quietRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            quietRow.ColumnDefinitions.Add(new ColumnDefinition());
            quietRow.ColumnDefinitions.Add(new ColumnDefinition());
            var startPanel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            var endPanel = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            Grid.SetColumn(endPanel, 1);
            quietRow.Children.Add(startPanel);
            quietRow.Children.Add(endPanel);
            startPanel.Children.Add(label(UiLanguage.T("Начало", "Start")));
            var endLabel = label("");
            endPanel.Children.Add(endLabel);
            var quietFrom = new ComboBox { Name = "ReminderQuietStart", MinHeight = 35 };
            var quietUntil = new ComboBox { Name = "ReminderQuietEnd", MinHeight = 35 };
            System.Windows.Automation.AutomationProperties.SetName(quietFrom, UiLanguage.T("Начало тихих часов", "Start of quiet hours"));
            System.Windows.Automation.AutomationProperties.SetName(quietUntil, UiLanguage.T("Конец тихих часов", "End of quiet hours"));
            startPanel.Children.Add(quietFrom);
            endPanel.Children.Add(quietUntil);
            for (int hour = 0; hour < 24; hour++)
            {
                string clock = hour.ToString("D2", CultureInfo.InvariantCulture) + ":00";
                quietFrom.Items.Add(new ComboBoxItem { Content = clock });
                quietUntil.Items.Add(new ComboBoxItem { Content = clock });
            }
            quietFrom.SelectedIndex = repeatMode == "hourly" ? expected.QuietStartHour ?? 22 : 22;
            quietUntil.SelectedIndex = repeatMode == "hourly" ? expected.QuietEndHour ?? 9 : 9;
            hourlyPanel.Children.Add(quietRow);
            scheduledFields.Children.Add(hourlyPanel);
            var repeatError = new StackPanel();
            scheduledFields.Children.Add(repeatError);
            var rule = label("");
            var preview = label("");
            preview.Name = "ReminderFirstDue";
            preview.Foreground = palette.Accent;
            preview.Margin = rule.Margin = new Thickness(0, 7, 0, 0);
            scheduledFields.Children.Add(rule);
            scheduledFields.Children.Add(preview);
            var active = ReminderToggle("ReminderActive", UiLanguage.T("Активно", "Active"), initiallyActive, palette, switchTemplate);
            active.Tag = palette.AccentText;
            active.Margin = new Thickness(0, 7, 0, 0);
            if (expected != null) scheduledFields.Children.Add(active);
            var saveError = new StackPanel();
            panel.Children.Add(saveError);

            var validation = Text("", 12, palette.Wrong);
            validation.Name = "ReminderValidation";
            validation.TextWrapping = TextWrapping.Wrap;
            validation.Margin = new Thickness(0, 6, 0, 0);
            FrameworkElement errorField = null;
            Action clearError = delegate
            {
                if (errorField != null) System.Windows.Automation.AutomationProperties.SetHelpText(errorField, "");
                if (validation.Parent == dueError)
                {
                    day.ClearValue(Control.BorderBrushProperty);
                    time.SetInputError("");
                }
                if (validation.Parent != null) ((Panel)validation.Parent).Children.Remove(validation);
                errorField = null;
            };
            Action<StackPanel, FrameworkElement, string, bool> showError = delegate(StackPanel host, FrameworkElement field, string text, bool focus)
            {
                clearError();
                errorField = field;
                validation.Text = text;
                host.Children.Add(validation);
                System.Windows.Automation.AutomationProperties.SetHelpText(field, text);
                if (host == dueError)
                {
                    day.BorderBrush = palette.Wrong;
                    time.SetInputError(text);
                }
                if (!focus) return;
                if (field == time) time.FocusInvalidPart();
                else if (!field.Focus()) field.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                validation.Dispatcher.BeginInvoke(new Action(delegate { if (validation.IsVisible) validation.BringIntoView(); }));
            };

            Func<string> currentRepeat = delegate { return (string)((ComboBoxItem)repeat.SelectedItem).Tag; };
            Func<int> dayMask = delegate
            {
                int mask = 0;
                for (int i = 0; i < weekdayChoices.Length; i++)
                    if (weekdayChoices[i].IsChecked == true) mask |= 1 << i;
                return mask;
            };
            Func<string> enteredDate = delegate
            {
                TextBox input = day.Template == null ? null : day.Template.FindName("PART_TextBox", day) as TextBox;
                return pendingInvalidDate ?? (input == null ? day.Text : input.Text);
            };
            Func<bool> dirty = delegate
            {
                if (inboxMode != initialInbox) return true;
                if (inboxMode) return title.Text != (expected == null ? "" : expected.Title);
                DateTime date;
                TimeSpan clock;
                if (!TryReminderDate(enteredDate(), out date) || !time.TryReadTime(out clock) ||
                    date.Date != due.Date || clock != new TimeSpan(due.Hour, due.Minute, 0)) return true;
                if (title.Text != (expected == null ? "" : expected.Title) || currentRepeat() != repeatMode ||
                    (active.IsChecked == true) != initiallyActive) return true;
                if (repeatMode == "custom_weekdays") return dayMask() != initialMask;
                if (repeatMode != "hourly") return false;
                return repeatHours.SelectedIndex + 1 != ReminderStore.HourlyInterval(expected) ||
                    (quietEnabled.IsChecked == true) != expected.QuietHoursEnabled ||
                    (expected.QuietHoursEnabled && (quietFrom.SelectedIndex != expected.QuietStartHour ||
                    quietUntil.SelectedIndex != expected.QuietEndHour));
            };
            var displayCulture = CultureInfo.GetCultureInfo(UiLanguage.T("ru-RU", "en-US"));
            bool showValidation = false;
            Func<bool, ReminderItem> validate = delegate(bool submitting)
            {
                scheduledFields.Visibility = inboxMode ? Visibility.Collapsed : Visibility.Visible;
                scheduledChoice.Background = inboxMode ? palette.Surface : palette.Hover;
                scheduledChoice.Foreground = inboxMode ? palette.Secondary : palette.Accent;
                inboxChoice.Background = inboxMode ? palette.Hover : palette.Surface;
                inboxChoice.Foreground = inboxMode ? palette.Accent : palette.Secondary;
                inboxChoice.IsEnabled = CanEditInboxGate();
                inboxHint.Visibility = inboxMode || !inboxChoice.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                inboxHint.Text = !inboxChoice.IsEnabled ? InboxBlockedMessage() : expected != null && !initialInbox ?
                    (expected.Repeat != "once" ? UiLanguage.T("Повторения и назначенные сроки будут отменены.",
                        "Recurrences and scheduled deadlines will be cancelled.") :
                        UiLanguage.T("Срок и уведомление будут отменены.", "The due date and notification will be cancelled.")) :
                    UiLanguage.T("Дело появится в Inbox без уведомления.", "The task will appear in Inbox without an alert.");
                System.Windows.Automation.AutomationProperties.SetItemStatus(scheduledChoice,inboxMode?"":UiLanguage.T("Выбрано","Selected"));
                System.Windows.Automation.AutomationProperties.SetItemStatus(inboxChoice,inboxMode?UiLanguage.T("Выбрано","Selected"):"");
                if (inboxMode)
                {
                    string titleText = expected == null ? UiLanguage.T("Новое напоминание", "New reminder") : UiLanguage.T("Редактирование", "Edit reminder");
                    dialog.Title = "AppShelf — " + titleText; heading.Text = titleText;
                    status.Visibility = Visibility.Collapsed;
                    clearError(); save.IsEnabled = CanEditInboxGate();
                    if (String.IsNullOrWhiteSpace(title.Text))
                    {
                        if (submitting || showValidation) showError(titleError,title,UiLanguage.T("Введите название.", "Enter a title."),submitting);
                        return null;
                    }
                    if (!save.IsEnabled) return null;
                    if (initialInbox)
                    {
                        var copy = expected.Copy(); copy.Title = title.Text.Trim(); return copy;
                    }
                    return NewInboxItem(id,title.Text,"1024",expected);
                }
                DateTime now = DateTime.Now;
                string mode = currentRepeat();
                bool enabled = active.IsChecked == true;
                bool enabling = expected != null && enabled && (closed ||
                    (!ReminderStore.IsReminderEnabled(expected) && expected.Repeat == "once" && due <= now));
                string caption = expected == null ? UiLanguage.T("Новое напоминание", "New reminder") :
                    enabling ? UiLanguage.T("Назначить новый срок", "Set a new due date") :
                    wholeSeries || expected.Repeat != "once" ? UiLanguage.T("Редактирование серии", "Edit series") :
                    UiLanguage.T("Редактирование", "Edit reminder");
                dialog.Title = "AppShelf — " + caption;
                heading.Text = caption;
                status.Visibility = expected != null && !enabled && expected.Repeat == "once" ?
                    Visibility.Visible : Visibility.Collapsed;
                status.Text = closed ? UiLanguage.T("Завершено", "Completed") : UiLanguage.T("Выключено", "Disabled");
                weekdayPicker.Visibility = mode == "custom_weekdays" ? Visibility.Visible : Visibility.Collapsed;
                hourlyPanel.Visibility = mode == "hourly" ? Visibility.Visible : Visibility.Collapsed;
                quietRow.Visibility = quietEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                endLabel.Text = quietFrom.SelectedIndex > quietUntil.SelectedIndex ?
                    UiLanguage.T("Конец (след. день)", "End (next day)") : UiLanguage.T("Конец", "End");
                if (repeatHours.SelectedIndex >= 0)
                    ((ComboBoxItem)repeat.Items[1]).Content = repeatHours.SelectedIndex == 0 ?
                        UiLanguage.T("Каждый час", "Every hour") :
                        String.Format(UiLanguage.T("Каждые {0} ч", "Every {0} hours"), repeatHours.SelectedIndex + 1);
                DateTime date;
                TimeSpan clock;
                bool validDate = TryReminderDate(enteredDate(), out date);
                bool validTime = submitting ? time.TryGetTime(out clock) : time.TryReadTime(out clock);
                day.Tag = validDate ? displayCulture.TextInfo.ToTitleCase(date.ToString("ddd", displayCulture)) + "," : null;
                if (mode == "custom_weekdays" && !daysInitialized && validDate)
                {
                    daysInitialized = true;
                    weekdayChoices[ReminderStore.WeekdayIndex(date.DayOfWeek)].IsChecked = true;
                }

                var draft = new ReminderEditorDraft {
                    Title = title.Text, Due = date.Date.Add(clock), Active = enabled, Repeat = mode,
                    Weekdays = dayMask(), Hours = repeatHours.SelectedIndex + 1,
                    Quiet = mode == "hourly" && quietEnabled.IsChecked == true,
                    Start = quietFrom.SelectedIndex, End = quietUntil.SelectedIndex
                };
                clearError();
                preview.Visibility = rule.Visibility = Visibility.Collapsed;
                bool needsDate = enabling && (!validDate || !validTime || draft.RequiresNewDue(expected, now));
                save.IsEnabled = !needsDate;
                bool check = showValidation || submitting;
                if (String.IsNullOrWhiteSpace(title.Text) || (title.Text.Trim().Length > 200 &&
                    (expected == null || title.Text != expected.Title)))
                {
                    if (check)
                    {
                        showError(titleError, title, String.IsNullOrWhiteSpace(title.Text) ?
                            UiLanguage.T("Введите название.", "Enter a title.") :
                            UiLanguage.T("В названии допускается до 200 символов.", "The title can have up to 200 characters."), submitting);
                        return null;
                    }
                    // AfterOccurrence validates the entire item, even for a preview.
                    // Keep the schedule visible while the title is being replaced.
                    draft.Title = expected == null ? nameLabel : expected.Title;
                }
                if (!validDate || !validTime)
                {
                    if (check || needsDate)
                        showError(dueError, validDate ? (FrameworkElement)time : day,
                            !validDate ? UiLanguage.T("Введите существующую дату или выберите её в календаре.", "Enter a valid date or use the calendar.") :
                            UiLanguage.T("Введите время от 00:00 до 23:59.", "Enter a time between 00:00 and 23:59."), submitting);
                    return null;
                }
                if (needsDate)
                {
                    showError(dueError, day, UiLanguage.T("Для включения укажите новый срок", "Choose a new due date to enable this reminder"), submitting);
                    return null;
                }
                bool changed = !draft.SameSchedule(expected);
                if (closed && !enabled && changed)
                {
                    if (check) showError(saveError, active, UiLanguage.T("Для нового срока включите напоминание.", "Enable the reminder to set a new due date."), submitting);
                    return null;
                }
                if (changed && draft.Due <= now)
                {
                    bool todayEnded = date.Date == now.Date && now.TimeOfDay >= new TimeSpan(23, 59, 0);
                    if (check || (todayEnded && selectedDate.HasValue))
                        showError(dueError, day, todayEnded ?
                            UiLanguage.T("Сегодня не осталось времени. Выберите другую дату.", "No time remains today. Choose another date.") :
                            UiLanguage.T("Дата и время должны быть в будущем.", "Date and time must be in the future."), submitting);
                    return null;
                }
                if (mode == "custom_weekdays" && draft.Weekdays == 0)
                {
                    if (check) showError(repeatError, weekdayChoices[0], UiLanguage.T("Выберите хотя бы один день недели.", "Select at least one weekday."), submitting);
                    return null;
                }
                if (mode == "hourly" && (draft.Hours < 1 || draft.Hours > 24))
                {
                    if (check) showError(repeatError, repeatHours, UiLanguage.T("Укажите интервал 1–24 часа.", "Choose an interval of 1–24 hours."), submitting);
                    return null;
                }
                if (draft.Quiet && (draft.Start < 0 || draft.End < 0 || draft.Start == draft.End))
                {
                    if (check) showError(repeatError, quietFrom, UiLanguage.T("Начало и конец тихих часов должны различаться.",
                        "Quiet hours must have different start and end times."), submitting);
                    return null;
                }
                try
                {
                    DateTime first;
                    ReminderItem edited;
                    if (initialInbox)
                    {
                        first = draft.Due;
                        if (first <= now || TimeZoneInfo.Local.IsInvalidTime(first)) return null;
                        edited = ScheduleInboxItem(expected,draft.Title,first);
                    }
                    else edited = draft.Build(expected, id, out first);
                    if (mode == "monthly" || mode == "yearly")
                    {
                        int originalDay = edited.RepeatDay ?? draft.Due.Day;
                        rule.Text = mode == "monthly" ?
                            String.Format(UiLanguage.T("Ежемесячно, {0}-го числа", "Monthly on day {0}"), originalDay) :
                            String.Format(UiLanguage.T("Ежегодно, {0:00}.{1:00}", "Yearly on {1:00}/{0:00}"), originalDay, edited.RepeatMonth ?? first.Month);
                        if (originalDay != first.Day)
                            rule.Text += UiLanguage.T(" · в этом месяце ", " · this month ") + first.ToString("d");
                        rule.Visibility = Visibility.Visible;
                    }
                    if (mode != "once" && !changed && draft.Due < now && enabled)
                    {
                        var next = ReminderStore.AfterOccurrence(edited, now);
                        DateTime upcoming;
                        if (ReminderStore.TryParse(next.DueLocal, out upcoming)) first = upcoming.AddSeconds(-upcoming.Second);
                    }
                    if (mode != "once" && first != draft.Due)
                    {
                        preview.Text = (changed ? UiLanguage.T("Первое срабатывание: ", "First occurrence: ") :
                            UiLanguage.T("Ближайшее срабатывание: ", "Next occurrence: ")) +
                            first.ToString(first.Year == now.Year ? "ddd, dd.MM, HH:mm" : "ddd, dd.MM.yyyy, HH:mm", displayCulture);
                        preview.Visibility = Visibility.Visible;
                    }
                    if (!ReminderStore.IsValid(edited))
                    {
                        if (check) showError(repeatError, repeat, UiLanguage.T("Проверьте параметры расписания.", "Check the schedule settings."), submitting);
                        return null;
                    }
                    return edited;
                }
                catch (ArgumentOutOfRangeException)
                {
                    if (check) showError(dueError, day, UiLanguage.T("Следующий срок вне допустимого диапазона. Выберите более раннюю дату.",
                        "Next occurrence is out of range. Choose an earlier date."), submitting);
                }
                catch (InvalidOperationException)
                {
                    if (check) showError(repeatError, repeatHours, UiLanguage.T("Тихие часы исключают все срабатывания. Измените интервал или тихие часы.",
                        "Quiet hours exclude every occurrence. Adjust the interval or quiet hours."), submitting);
                }
                return null;
            };
            bool refreshing = false;
            refresh = delegate
            {
                if (refreshing) return;
                refreshing = true;
                try { validate(false); }
                finally { refreshing = false; }
            };
            scheduledChoice.Click += delegate { inboxMode = false; refresh(); FitReminderEditor(dialog); };
            inboxChoice.Click += delegate { if (CanEditInboxGate()) { inboxMode = true; refresh(); FitReminderEditor(dialog); } };
            repeat.SelectionChanged += delegate { refresh(); };
            repeatHours.SelectionChanged += delegate { refresh(); };
            quietFrom.SelectionChanged += delegate { refresh(); };
            quietUntil.SelectionChanged += delegate { refresh(); };
            foreach (var choice in weekdayChoices)
            {
                choice.Checked += delegate { refresh(); };
                choice.Unchecked += delegate { refresh(); };
            }
            quietEnabled.Checked += delegate { refresh(); };
            quietEnabled.Unchecked += delegate { refresh(); };
            active.Checked += delegate { refresh(); };
            active.Unchecked += delegate { refresh(); };
            title.TextChanged += delegate { refresh(); };
            time.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(delegate { refresh(); }));
            day.SelectedDateChanged += delegate { pendingInvalidDate = null; refresh(); };

            // WPF DatePicker accepts time-only strings or silently strips a time
            // suffix when it commits on focus loss. Preserve rejected input.
            Action<string> retainDate = delegate(string entered)
            {
                pendingInvalidDate = entered;
                showValidation = true;
                day.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (pendingInvalidDate != entered || !dialog.IsLoaded) return;
                    var input = day.Template.FindName("PART_TextBox", day) as TextBox;
                    if (input != null) input.Text = entered;
                    pendingInvalidDate = null;
                    refresh();
                }));
            };
            day.DateValidationError += delegate(object sender, DatePickerDateValidationErrorEventArgs e)
            {
                e.ThrowException = false;
                retainDate(e.Text);
            };
            day.Loaded += delegate
            {
                var input = day.Template.FindName("PART_TextBox", day) as TextBox;
                if (input == null) return;
                input.CaretBrush = palette.Accent;
                input.TextChanged += delegate { refresh(); };
                Action guard = delegate
                {
                    DateTime date;
                    if (String.IsNullOrWhiteSpace(input.Text) || TryReminderDate(input.Text, out date)) return;
                    string entered = input.Text;
                    input.Text = day.SelectedDate.HasValue ? day.SelectedDate.Value.ToString("d") : "";
                    retainDate(entered);
                };
                input.PreviewLostKeyboardFocus += delegate { guard(); };
                input.PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) guard(); };
                refresh();
            };
            bool calendarInputHooked = false;
            day.CalendarOpened += delegate
            {
                if (calendarInputHooked) return;
                System.Windows.Controls.Primitives.Popup popup = day.Template.FindName("PART_Popup", day) as System.Windows.Controls.Primitives.Popup;
                System.Windows.Controls.Calendar calendar = popup == null ? null : popup.Child as System.Windows.Controls.Calendar;
                if (calendar == null) return;
                calendarInputHooked = true;
                Action<DependencyObject> commitCalendarDate = delegate(DependencyObject source)
                {
                    while (source != null && !(source is System.Windows.Controls.Primitives.CalendarDayButton))
                        source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
                    System.Windows.Controls.Primitives.CalendarDayButton cell = source as System.Windows.Controls.Primitives.CalendarDayButton;
                    if (cell == null || cell.IsBlackedOut || !cell.IsEnabled || !(cell.DataContext is DateTime) ||
                        day.SelectedDate != (DateTime)cell.DataContext) return;
                    // Selecting the already selected day does not raise SelectedDateChanged.
                    pendingInvalidDate = null;
                    day.Text = day.SelectedDate.Value.ToString("d", CultureInfo.CurrentCulture);
                };
                calendar.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
                    new RoutedEventHandler(delegate(object sender, RoutedEventArgs e) { commitCalendarDate(e.OriginalSource as DependencyObject); }), true);
                calendar.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                    new MouseButtonEventHandler(delegate(object sender, MouseButtonEventArgs e) { commitCalendarDate(e.OriginalSource as DependencyObject); }), true);
            };
            refresh();
            bool saved = false, saving = false, cancelRequested = false, waitingForSync = false, inboxConversionConfirmed = false;
            var saveRetry = new DispatcherTimer(DispatcherPriority.Background, dialog.Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
            DateTime waitUntil = DateTime.MinValue;
            Action submit = null;
            Action resumeDraft = delegate
            {
                saveRetry.Stop(); waitingForSync = false;
                scroll.IsEnabled = true; save.IsEnabled = true;
                save.Content = UiLanguage.T("Сохранить", "Save");
                cancel.Content = UiLanguage.T("Отмена", "Cancel"); deferredSaveStatus.Visibility=Visibility.Collapsed;
            };
            Action deferSave = delegate
            {
                if (waitingForSync) return;
                waitingForSync = true; waitUntil = DateTime.UtcNow.AddMinutes(2);
                scroll.IsEnabled = false; save.IsEnabled = false;
                save.Content = UiLanguage.T("Ожидание обмена…", "Waiting for sync…");
                cancel.Content=UiLanguage.T("Отменить ожидание","Cancel wait");
                deferredSaveStatus.Text=UiLanguage.T("Черновик сохранён в редакторе. Сохранение продолжится после обмена.",
                    "Draft retained in the editor. Saving will continue after sync.");
                deferredSaveStatus.Visibility=Visibility.Visible;
                saveRetry.Start();
            };
            saveRetry.Tick += delegate
            {
                if (!dialog.IsLoaded || saved || cancelRequested) { saveRetry.Stop(); return; }
                if (Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) == 0)
                {
                    resumeDraft();
                    // Background priority runs after the ordinary dispatcher
                    // reload queued by the exchange. Revalidate target and draft.
                    submit();
                }
                else if (DateTime.UtcNow >= waitUntil)
                {
                    resumeDraft(); inboxConversionConfirmed=false;
                    showError(saveError,save,UiLanguage.T("Обмен ещё не завершён. Черновик сохранён в редакторе; повторите сохранение позже.",
                        "Sync is still running. The draft remains in the editor; retry saving later."),true);
                }
            };
            dialog.Closed += delegate { saveRetry.Stop(); };
            cancel.Click += delegate {
                if(waitingForSync){resumeDraft(); inboxConversionConfirmed=false; return;}
                cancelRequested = true; dialog.Close();
            };
            dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape || day.IsDropDownOpen || repeat.IsDropDownOpen ||
                    repeatHours.IsDropDownOpen || quietFrom.IsDropDownOpen || quietUntil.IsDropDownOpen) return;
                e.Handled = true;
                dialog.Close();
            };
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (saved || cancelRequested) return;
                if (saving) { e.Cancel = true; return; }
                if (dirty() && !ConfirmReminderAction(dialog,
                    UiLanguage.T("Закрыть редактор без сохранения изменений?", "Close the editor and discard your changes?"),
                    UiLanguage.T("Закрыть", "Discard"))) e.Cancel = true;
            };
            submit = delegate
            {
                if (saved || saving || waitingForSync) return;
                showValidation = true;
                if (Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) != 0)
                {
                    // Validate before accepting any deferred intent. The draft
                    // is frozen while waiting; no success is claimed yet.
                    if (validate(true) != null) deferSave();
                    return;
                }
                var edited = validate(true);
                if (edited == null) return;
                saving = true;
                try
                {
                    var current = expected == null ? null : CurrentReminder(expected);
                    if (!_remindersCanSave || _reminderDocument == null ||
                        (expected != null && (current == null ||
                            _reminderDocument.Reminders.FindAll(x => x.ParentId == expected.Id).Count != expectedChildren.Count ||
                            expectedChildren.Exists(x => CurrentReminder(x) == null))))
                    {
                        showError(saveError, save, UiLanguage.T("Напоминание изменилось. Закройте и откройте заново.",
                            "Reminder changed. Close and reopen the editor."), true);
                        return;
                    }
                    // Reload may replace the object graph for an unrelated edit.
                    // CurrentReminder already compared the complete expected state.
                    existing = current;
                    if (Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) != 0) { deferSave(); return; }
                    if (expected != null && ReminderStore.SupportsFirstMerge)
                    {
                        try
                        {
                            bool conflict = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
                            {
                                foreach (var row in store.ReadSyncConflicts())
                                    if (row.SeriesId == expected.Id) return true;
                                return false;
                            });
                            if (conflict)
                            {
                                showError(saveError, save, UiLanguage.T("Сначала разрешите конфликт этого напоминания.",
                                    "Resolve the conflict for this reminder first."), true);
                                return;
                            }
                        }
                        catch (Exception error)
                        {
                            ConfigStore.Log(new IOException(SafeReminderSyncError(error)));
                            showError(saveError, save, UiLanguage.T("Не удалось проверить конфликты обмена. Повторите сохранение.",
                                "Could not check for sync conflicts. Try saving again."), true);
                            return;
                        }
                    }
                    var pending = _reminderDocument.Stage();
                    if (ReminderStore.IsInbox(edited) || initialInbox)
                    {
                        if (!CanMutateInbox())
                        {
                            if(Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)!=0) deferSave();
                            else showError(saveError,save,InboxBlockedMessage(),true);
                            return;
                        }
                        if (ReminderStore.IsInbox(edited) && !initialInbox)
                        {
                            if (expected != null)
                            {
                                if (!EligibleForInbox(expected)) return;
                                if (!inboxConversionConfirmed)
                                {
                                    if (!ConfirmReminderAction(dialog, InboxConversionPrompt(expected), UiLanguage.T("В Inbox", "Move to Inbox"))) return;
                                    inboxConversionConfirmed=true;
                                }
                                var live=CurrentReminder(expected);
                                if (live==null || !SameInboxConversionChildren(expected, expectedChildren))
                                { inboxConversionConfirmed=false; showError(saveError,save,ChangedTaskMessage(),true); return; }
                                existing=live;
                                if(Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)!=0) { deferSave(); return; }
                            }
                            pending = _reminderDocument.Stage();
                            edited.InboxRank = RankForInboxInsertion(pending,null,OrderedInbox(pending).Count);
                        }
                        if (existing == null) pending.Reminders.Add(edited);
                        else
                        {
                            pending.Reminders[pending.Reminders.IndexOf(existing)] = edited;
                            if (ReminderStore.IsInbox(edited) && !initialInbox)
                                RetireConvertedSeriesChildren(pending,existing);
                        }
                        if (!CommitInboxDocument(pending))
                        { inboxConversionConfirmed=false; showError(saveError,save,ChangedTaskMessage(),true); return; }
                        saved = true; dialog.Close(); return;
                    }
                    bool restart = expected != null && edited.Id != expected.Id;
                    if (restart && pending.Reminders.Exists(x => x.Id == edited.Id))
                    {
                        showError(saveError, save, UiLanguage.T("У этого напоминания уже есть новый срок.",
                            "This reminder already has a new due date."), true);
                        return;
                    }
                    if (existing == null) pending.Reminders.Add(edited);
                    else
                    {
                        pending.Reminders[pending.Reminders.IndexOf(existing)] = edited;
                        StageReminderIntent(pending, existing, edited, DateTime.Now);
                    }
                    if (!SaveReminders(pending)) return;
                    saved = true;
                    if (existing == null) _reminderDocument.Reminders.Add(edited);
                    else
                    {
                        PublishChildren(pending, existing.Id);
                        if (restart || !edited.PendingAlert) _dismissedReminderAlertIds.Remove(existing.Id);
                        if (restart) _reminderDocument.Reminders[_reminderDocument.Reminders.IndexOf(existing)] = edited;
                        else existing.ApplyFrom(edited);
                    }
                    RefreshReminderViewsAfterMutation();
                    dialog.Close();
                }
                finally { saving = false; if (!waitingForSync&&!saved) inboxConversionConfirmed=false; }
            };
            save.Click += delegate { submit(); };
            dialog.Loaded += delegate { title.Focus(); title.CaretIndex = title.Text.Length; };
            dialog.ShowDialog();
        }

        private Button ReminderActionIcon(string label, string geometry)
        {
            Button button = ActionButton(label, false);
            button.Content = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(geometry), Stroke = WhiteBrush,
                StrokeThickness = 1.5, Stretch = Stretch.Uniform, Width = 17, Height = 17
            };
            button.Width = button.MinWidth = 34;
            button.Height = button.MinHeight = 34;
            button.Padding = new Thickness(5);
            button.Margin = new Thickness(4, 0, 0, 0);
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            return button;
        }

        private static string ReminderSyncConflictSummary(ReminderSyncPassResult result)
        {
            if (result == null || result.Conflicts == null || result.Conflicts.Count == 0) return "";
            var ids = new StringBuilder();
            int shown = Math.Min(3, result.Conflicts.Count);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0) ids.Append(", ");
                ids.Append(result.Conflicts[i].RecordId);
            }
            string text = UiLanguage.T(" Конфликтов: ", " Conflicts: ") + result.Conflicts.Count +
                UiLanguage.T(". Локальные записи сохранены без изменений", ". Local records were kept unchanged");
            if (shown > 0) text += ": " + ids;
            if (result.Conflicts.Count > shown) text += "…";
            string reason = "";
            switch (result.Conflicts[0].Code)
            {
                case "queued-delete":
                case "queued-occurrence":
                    reason = UiLanguage.T("Удаление с этого ПК приостановлено.", "Deletion from this PC is on hold.");
                    break;
                case "schedule":
                    reason = UiLanguage.T("Изменено расписание, локальные исключения сохранены.", "Schedule changed; local exclusions were preserved.");
                    break;
                case "delete":
                    reason = UiLanguage.T("Удалённая серия содержит локальные срабатывания.", "The remote series has local occurrence actions.");
                    break;
                case "occurrence":
                    reason = UiLanguage.T("Конфликт с локальным отдельным срабатыванием.", "Conflict with a local occurrence.");
                    break;
            }
            if (reason.Length != 0) text += " " + reason;
            return text + ".";
        }

        private void RefreshReminderConflicts()
        {
            if (_reminderSyncConflicts == null) return;
            IList<SqliteReminderStore.ReminderSyncConflictDisplay> rows;
            try
            {
                int pending = -1;
                rows = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) {
                    pending = store.PendingChangeCount();
                    return store.ReadSyncConflicts(true);
                });
                RenderSyncHealth(pending);
            }
            catch (Exception error)
            {
                ConfigStore.Log(new IOException(SafeReminderSyncError(error)));
                rows = new List<SqliteReminderStore.ReminderSyncConflictDisplay>();
                RefreshSyncHealth();
                if (_reminderSyncStatus != null)
                    _reminderSyncStatus.Text = UiLanguage.T("Не удалось проверить очередь и конфликты", "Could not check queue and conflicts");
            }
            int historical=0; foreach(var row in rows) if(row.HistoricalVariants!=null||row.Kind=="diagnostic") historical++;
            if(historical>0)
            {
                var ordered=new List<SqliteReminderStore.ReminderSyncConflictDisplay>(rows);
                ordered.Sort(delegate(SqliteReminderStore.ReminderSyncConflictDisplay a,SqliteReminderStore.ReminderSyncConflictDisplay b) {
                    int title=StringComparer.CurrentCultureIgnoreCase.Compare(a.Title??"",b.Title??"");
                    if(title!=0) return title;
                    int date=StringComparer.Ordinal.Compare(a.Original??"",b.Original??"");
                    return date!=0?date:StringComparer.Ordinal.Compare(a.RecordId,b.RecordId);
                });
                rows=ordered.AsReadOnly();
            }
            _reminderSyncConflictRows = rows;
            _reminderSyncConflicts.Text = rows.Count == 0 ? "" : historical>0
                ? String.Format(UiLanguage.T("Срабатываний требуют проверки: {0}. Остальные записи синхронизируются.",
                    "Occurrences needing review: {0}. Other records keep syncing."),rows.Count)
                : String.Format(UiLanguage.T(
                    "Конфликты действий: {0}. Напоминания не изменены, остальные записи синхронизируются.",
                    "Action conflicts: {0}. Reminders are unchanged; other records keep syncing."), rows.Count);
            if(_reminderSyncResolve!=null) _reminderSyncResolve.Content=historical>0
                ?UiLanguage.T("Подробнее","Review details"):UiLanguage.T("Разрешить конфликты","Resolve conflicts");
            RefreshReminderConflictButton();
        }

        private void RefreshReminderConflictButton()
        {
            if (_refreshSyncCommands != null) _refreshSyncCommands();
            if (_reminderSyncResolve != null)
                _reminderSyncResolve.IsEnabled = _reminderSyncConflictRows != null &&
                    _reminderSyncConflictRows.Count != 0 &&
                    Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) == 0;
        }

        private void ReleaseReminderSyncBusy()
        {
            Interlocked.Exchange(ref _reminderSyncBusy, 0);
            Action refresh=delegate { RefreshReminderConflictButton(); if (_reminderView == ReminderView.Inbox) RenderReminderList(); };
            if (Dispatcher.CheckAccess()) refresh();
            else Dispatcher.BeginInvoke(refresh);
        }

        private void ShowReminderConflictWindow(Window owner)
        {
            if (_reminderSyncConflictRows == null || _reminderSyncConflictRows.Count == 0) return;
            CreateReminderConflictWindow(owner,CloudDarkTheme()).Show();
        }

        private Window CreateReminderConflictWindow(Window owner,bool dark)
        {
            var palette=new CloudPalette(dark);
            Window dialog=new Window {
                Title=UiLanguage.T("Конфликт синхронизации","Sync conflict"),Owner=owner??this,
                Width=Math.Min(500,SystemParameters.WorkArea.Width), MinWidth=Math.Min(320,SystemParameters.WorkArea.Width),
                MinHeight=230,MaxHeight=Math.Max(250,SystemParameters.WorkArea.Height-30),
                SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Background=palette.Back,Foreground=palette.Text,FontFamily=new FontFamily("Segoe UI"),UseLayoutRounding=true
            };
            FluentUi.PrepareWindow(dialog,dark,false); FluentUi.StyleReminderInputs(dialog,dark);
            // PrepareWindow installs the common dark defaults. This dialog
            // supplies its own two-theme palette, including the actual HWND
            // background behind text, so apply it AFTER those defaults.
            dialog.Background=palette.Back; dialog.Foreground=palette.Text;
            var root=new DockPanel {Margin=new Thickness(16)};
            dialog.Content=root;
            var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom); root.Children.Add(footer);
            var status=Text("",12,palette.Secondary); status.TextWrapping=TextWrapping.Wrap;
            status.Visibility=Visibility.Collapsed; footer.Children.Add(status);
            var buttons=new WrapPanel(); footer.Children.Add(buttons);
            var apply=ActionButton(UiLanguage.T("Применить","Apply"),true);
            apply.Background=apply.BorderBrush=palette.Accent; apply.Foreground=palette.AccentText;
            apply.Margin=new Thickness(0,4,8,0); apply.MinHeight=36; apply.MinWidth=112; apply.IsEnabled=false;
            var later=ActionButton(UiLanguage.T("Решить позже","Decide later"),false);
            later.Background=palette.Surface; later.BorderBrush=palette.Line; later.Foreground=palette.Text;
            later.Margin=new Thickness(0,4,0,0); later.MinHeight=36; later.MinWidth=112;
            buttons.Children.Add(apply); buttons.Children.Add(later); later.Click+=delegate { dialog.Close(); };
            var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            FluentUi.StyleSettingsScroll(scroll); root.Children.Add(scroll);
            var body=new StackPanel(); scroll.Content=body;
            var heading=Text(UiLanguage.T("Выберите вариант","Choose a version"),16,palette.Text);
            heading.FontWeight=FontWeights.SemiBold; body.Children.Add(heading);
            var list=new ComboBox{Margin=new Thickness(0,6,0,0),MinHeight=34};
            System.Windows.Automation.AutomationProperties.SetName(list,UiLanguage.T("Напоминания с конфликтами","Reminders with conflicts"));
            body.Children.Add(list);
            var name=Text("",18,palette.Text); name.FontWeight=FontWeights.SemiBold; name.TextWrapping=TextWrapping.Wrap;
            name.Margin=new Thickness(0,8,0,2); body.Children.Add(name);
            var help=Text("",12,palette.Secondary); help.TextWrapping=TextWrapping.Wrap;
            help.Margin=new Thickness(0,0,0,7); body.Children.Add(help);
            var choices=new StackPanel(); body.Children.Add(choices);
            string radioGroup="reminder-conflict-"+Guid.NewGuid().ToString("N");
            RadioButton local=null,cloud=null;
            string historicalChoice=null;
            SqliteReminderStore.ReminderSyncConflictDisplay selected=null;
            bool appliedInProgress=false;
            Action enable=delegate {
                apply.IsEnabled=!appliedInProgress&&selected!=null&&
                    (historicalChoice!=null||local!=null&&local.IsEnabled&&local.IsChecked==true||cloud!=null&&cloud.IsEnabled&&cloud.IsChecked==true);
            };
            Func<bool,IList<ReminderConflictText.ChoiceField>,RadioButton> buildChoice=delegate(bool mine,IList<ReminderConflictText.ChoiceField> fields)
            {
                string unavailable=mine?selected.LocalChoiceUnavailable:selected.RemoteChoiceUnavailable;

                string label=mine?UiLanguage.T("На этом устройстве","On this device"):UiLanguage.T("В облаке","In the cloud");
                var card=new Border{BorderThickness=new Thickness(1),BorderBrush=palette.Line,Background=palette.Surface,
                    CornerRadius=new CornerRadius(7),Padding=new Thickness(10,7,10,7),Margin=new Thickness(0,0,0,7)};
                var content=new StackPanel(); card.Child=content; choices.Children.Add(card);
                var radio=new RadioButton{Content=label,GroupName=radioGroup,Foreground=palette.Text,FontWeight=FontWeights.SemiBold,
                    FontSize=14,MinHeight=26,VerticalContentAlignment=VerticalAlignment.Center,IsEnabled=unavailable==null};
                System.Windows.Automation.AutomationProperties.SetAutomationId(radio,mine?"reminder-conflict-local":"reminder-conflict-cloud");
                content.Children.Add(radio);
                foreach(var field in fields)
                {
                    var line=new TextBlock{Margin=new Thickness(22,2,0,0),TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=palette.Text};
                    line.Inlines.Add(new System.Windows.Documents.Run(field.Label+": "){Foreground=palette.Secondary});
                    bool differs=!String.Equals(field.Local,field.Cloud,StringComparison.Ordinal);
                    line.Inlines.Add(new System.Windows.Documents.Run(mine?field.Local:field.Cloud){
                        Foreground=differs?palette.Accent:palette.Text,FontWeight=differs?FontWeights.SemiBold:FontWeights.Normal});
                    content.Children.Add(line);
                }
                if(unavailable!=null)
                {
                    string reason=ReminderConflictText.Unavailable(unavailable);
                    var note=Text(reason,12,palette.Wrong); note.Margin=new Thickness(22,4,0,0); note.TextWrapping=TextWrapping.Wrap;
                    content.Children.Add(note); System.Windows.Automation.AutomationProperties.SetHelpText(radio,reason);
                }
                radio.Checked+=delegate { card.BorderBrush=palette.Accent; card.Background=palette.Hover; enable(); };
                radio.Unchecked+=delegate { card.BorderBrush=palette.Line; card.Background=palette.Surface; enable(); };
                card.MouseLeftButtonUp+=delegate { if(radio.IsEnabled&&!appliedInProgress) radio.IsChecked=true; };
                return radio;
            };
            Action<SqliteReminderStore.HistoricalVariant,int> buildHistorical=delegate(SqliteReminderStore.HistoricalVariant variant,int index)
            {
                var card=new Border{BorderThickness=new Thickness(1),BorderBrush=palette.Line,Background=palette.Surface,
                    CornerRadius=new CornerRadius(7),Padding=new Thickness(10,7,10,7),Margin=new Thickness(0,0,0,7)};
                var content=new StackPanel(); card.Child=content; choices.Children.Add(card);
                string label=selected.HistoricalVariants.Count==1&&selected.LocalCounter==0
                    ?UiLanguage.T("Подтвердить известное действие","Confirm known action"):
                    variant.Accepted?UiLanguage.T("Сохранить принятое состояние","Keep accepted state"):
                    UiLanguage.T("Вариант из облака ","Cloud version ")+index.ToString(CultureInfo.InvariantCulture);
                var radio=new RadioButton {Content=label,GroupName=radioGroup,Foreground=palette.Text,FontWeight=FontWeights.SemiBold,
                    FontSize=14,MinHeight=26,VerticalContentAlignment=VerticalAlignment.Center};
                System.Windows.Automation.AutomationProperties.SetAutomationId(radio,"reminder-historical-choice-"+index.ToString(CultureInfo.InvariantCulture));
                content.Children.Add(radio);
                var line=Text(ReminderConflictText.Action(variant.State,variant.Effective),13,palette.Text);
                line.Margin=new Thickness(22,2,0,0); line.TextWrapping=TextWrapping.Wrap; content.Children.Add(line);
                if(variant.State=="moved"||variant.State=="snoozed")
                {
                    var note=Text(UiLanguage.T("Сохранить отдельным делом","Save as a separate reminder"),12,palette.Secondary);
                    note.Margin=new Thickness(22,2,0,0); note.TextWrapping=TextWrapping.Wrap; content.Children.Add(note);
                }
                radio.Checked+=delegate { historicalChoice=variant.ObjectName; card.BorderBrush=palette.Accent; card.Background=palette.Hover; enable(); };
                radio.Unchecked+=delegate { if(historicalChoice==variant.ObjectName) historicalChoice=null; card.BorderBrush=palette.Line; card.Background=palette.Surface; enable(); };
                card.MouseLeftButtonUp+=delegate { if(!appliedInProgress) radio.IsChecked=true; };
            };
            var details=new Expander{Header=UiLanguage.T("Подробнее","More details"),IsExpanded=false,Foreground=palette.Secondary,
                Margin=new Thickness(0,2,0,0)};
            System.Windows.Automation.AutomationProperties.SetAutomationId(details,"reminder-conflict-details");
            var technical=Text("",12,palette.Secondary); technical.TextWrapping=TextWrapping.Wrap;
            technical.Margin=new Thickness(6,4,0,0); details.Content=technical; body.Children.Add(details);
            Action update=delegate {
                var item=list.SelectedItem as ComboBoxItem;
                selected=item==null?null:item.Tag as SqliteReminderStore.ReminderSyncConflictDisplay;
                local=cloud=null; historicalChoice=null; choices.Children.Clear(); details.IsExpanded=false;
                if(selected==null) { name.Text=help.Text=technical.Text=""; enable(); return; }
                bool diagnostic=selected.Kind=="diagnostic";
                heading.Text=diagnostic?UiLanguage.T("Причина частичного обмена","Why exchange is partial"):UiLanguage.T("Выберите вариант","Choose a version");
                dialog.Title=diagnostic||selected.HistoricalVariants!=null
                    ?UiLanguage.T("Проверка обмена","Exchange review"):UiLanguage.T("Конфликт синхронизации","Sync conflict");
                name.Text=ReminderConflictText.Title(selected.Title);
                help.Text=(selected.Kind=="series"&&selected.SeriesKind!="queued-occurrence"?"":ReminderConflictText.Slot(selected.Original)+"\n")+
                    ReminderConflictText.Explanation(selected);
                if(selected.OpenOccurrences>0&&selected.Kind=="series") help.Text+="\n"+
                    UiLanguage.T("Открытых срабатываний: ","Open occurrences: ")+selected.OpenOccurrences;
                if(selected.Kind=="diagnostic")
                {
                    var actual=Text(UiLanguage.T("Известное действие: ","Known action: ")+ReminderConflictText.Action(selected.RemoteState,selected.RemoteEffective),
                        13,palette.Text); actual.TextWrapping=TextWrapping.Wrap; actual.Margin=new Thickness(0,3,0,8); choices.Children.Add(actual);
                }
                else if(selected.HistoricalVariants!=null)
                {
                    int index=0; foreach(var variant in selected.HistoricalVariants) buildHistorical(variant,index++);
                }
                else
                {
                    var fields=ReminderConflictText.ChoiceFields(selected);
                    local=buildChoice(true,fields); cloud=buildChoice(false,fields);
                }
                technical.Text=ReminderConflictText.TechnicalDetails(selected); enable();
            };
            list.SelectionChanged+=delegate { update(); };
            Action populate=delegate {
                list.Items.Clear();
                int index=0;
                foreach(var row in _reminderSyncConflictRows)
                {
                    string full=ReminderConflictText.Title(row.Title);
                    var elements=new StringInfo(full);
                    string compact=elements.LengthInTextElements>32?elements.SubstringByTextElements(0,31)+"…":full;
                    if(row.HistoricalVariants!=null||row.Kind=="diagnostic") compact+=" · "+ReminderConflictText.Slot(row.Original);
                    var item=new ComboBoxItem{Content=(++index).ToString()+". "+compact,Tag=row,ToolTip=full};
                    System.Windows.Automation.AutomationProperties.SetName(item,full);
                    list.Items.Add(item);
                }
                list.Visibility=list.Items.Count>1?Visibility.Visible:Visibility.Collapsed;
                if(list.Items.Count>0) list.SelectedIndex=0;
                else update();
            };
            populate();
            apply.Click+=delegate {
                if(appliedInProgress||selected==null) return;
                bool keep=local!=null&&local.IsEnabled&&local.IsChecked==true;
                if(selected.HistoricalVariants!=null?historicalChoice==null:
                    !keep&&(cloud==null||!cloud.IsEnabled||cloud.IsChecked!=true)) return;
                if(Interlocked.CompareExchange(ref _reminderSyncBusy,0,0)!=0)
                {
                    status.Text=UiLanguage.T("Обмен ещё выполняется. Повторите после завершения.","Sync is still running. Retry after it finishes.");
                    status.Visibility=Visibility.Visible; return;
                }
                appliedInProgress=true; list.IsEnabled=choices.IsEnabled=false; enable();
                status.Text=UiLanguage.T("Применение выбранного варианта…","Applying the chosen version…");
                status.Visibility=Visibility.Visible;
                ResolveReminderConflict(selected,keep,delegate(string message) {
                    if(!dialog.IsLoaded) return;
                    appliedInProgress=false; list.IsEnabled=choices.IsEnabled=true;
                    status.Text=message; status.Visibility=Visibility.Visible;
                    RefreshReminderConflicts();
                    if(_reminderSyncConflictRows.Count==0) dialog.Close(); else populate();
                },historicalChoice);
            };
            return dialog;
        }

        private void ResolveReminderConflict(SqliteReminderStore.ReminderSyncConflictDisplay row,
            bool keepLocal, Action<string> done,string historicalChoice=null)
        {
            if (row == null) return;
            if (Interlocked.CompareExchange(ref _reminderSyncBusy, 1, 0) != 0) return;
            RefreshReminderConflictButton();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    ReminderSyncHealth.Begin(ReminderSyncTrigger.Resolve);
                    ReminderSyncSettings settings = ReminderSyncSettings.Load();
                    if (settings == null || !settings.IsConfigured)
                        throw new InvalidOperationException(UiLanguage.T("Сначала подключите облако.", "Connect a cloud first."));
                    var writer = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) { return store; });
                    var client = new ReminderSyncClient(writer, settings.CreateStore(), delegate(Func<SqliteReminderStore, object> op)
                    {
                        object applied = ReminderStore.WithSyncWriter(op);
                        if (applied is ReminderSyncApplyResult) ReloadRemindersAfterCloudSync();
                        return applied;
                    });
                    var result = row.Kind=="series"
                        ? client.ResolveSeriesConflict(row.RecordId, keepLocal, row.RemoteObject,row)
                        : client.ResolveConflict(row.RecordId, keepLocal, row.RemoteObject,row,historicalChoice);
                    string text;
                    if (result.Status == "resolved")
                        text = (historicalChoice!=null
                            ?UiLanguage.T("Выбранный вариант сохранён; текущее расписание не изменено. ","Chosen version saved; current schedule unchanged. ")
                            :row.Kind=="series"&&row.SeriesKind=="delete"&&keepLocal
                            ? UiLanguage.T("Выбранный вариант восстановлен как новое напоминание и отправлен. ",
                                "The chosen version was restored as a new reminder and uploaded. ")
                            : keepLocal
                                ? UiLanguage.T("Ваш вариант сохранён и отправлен. ", "Your variant is saved and uploaded. ")
                                : UiLanguage.T("Принят облачный вариант. ", "The cloud variant is applied. ")) +
                            UiLanguage.T("Получено: ", "Received: ") + (result.Pass == null ? 0 : result.Pass.Applied) +
                            UiLanguage.T(", отправлено: ", ", uploaded: ") + (result.Pass == null ? 0 : result.Pass.Uploaded) + ".";
                    else if (result.Status == "unsupported")
                        text = UiLanguage.T("Проверьте актуальную версию после обмена и повторите выбор.",
                            "Check the current version after synchronization and retry your choice.");
                    else
                        text = UiLanguage.T("Запись изменилась. Показан актуальный конфликт.",
                            "The record changed. The current conflict is shown.");
                    ReminderSyncHealth.Record(result.Pass, null);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetReminderSyncStatus(text, result.Status == "resolved");
                        done(text);
                    }));
                }
                catch (Exception error)
                {
                    ReminderSyncHealth.Record(null, error);
                    ConfigStore.Log(new IOException(SafeReminderSyncError(error)));
                    string text = UiLanguage.T("Не удалось разрешить конфликт: ", "Cannot resolve the conflict: ") +
                        SafeReminderSyncError(error);
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        SetReminderSyncStatus(text, false);
                        done(text);
                    }));
                }
                finally { ReleaseReminderSyncBusy(); }
            });
        }

        private void StartReminderSyncTimer()
        {
            if (_reminderSyncTimer != null) return;
            _reminderSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _reminderSyncTimer.Tick += delegate
            {
                StartReminderExchange(ReminderSyncTrigger.Periodic);
                _reminderSyncTimer.Interval = TimeSpan.FromMinutes(IsActive || (_remindersWindow != null && _remindersWindow.IsActive) ? 1 : 15);
            };
            _reminderSyncDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _reminderSyncDebounce.Tick += delegate
            {
                _reminderSyncDebounce.Stop();
                StartReminderExchange(_queuedExchange);
            };
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += ReminderSyncNetworkChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged += ReminderSyncPowerChanged;
            Activated += delegate { _reminderSyncTimer.Interval = TimeSpan.FromMinutes(1); ScheduleReminderExchange(ReminderSyncTrigger.Activate); };
            _reminderSyncTimer.Start();
            _reminderSyncInitialTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _reminderSyncInitialTimer.Tick += delegate
            {
                _reminderSyncInitialTimer.Stop();
                _reminderSyncInitialTimer = null;
                StartReminderExchange(ReminderSyncTrigger.Startup);
            };
            _reminderSyncInitialTimer.Start();
        }

        // Network I/O must not hold the profile lock that local UI writes need.
        // Individual database operations still validate the active profile.

        private ReminderSyncPassResult RunConnectedReminderSync(IReminderSyncObjectStore objects, bool transition)
        {
            var writer = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) { return store; });
            var client = new ReminderSyncClient(writer, objects, delegate(Func<SqliteReminderStore,object> op)
            {
                object result = ReminderStore.WithSyncWriter(op);
                if (result is ReminderSyncApplyResult) ReloadRemindersAfterCloudSync();
                return result;
            });
            if (transition) client.PrepareSnapshotTransition(ReminderSyncBackupPath(),true);
            return client.Synchronize();
        }

        internal static string ReminderPassMessage(ReminderSyncPassResult pass)
        {
            var details = new ReminderExchange();
            details.Finish(pass, null);
            var text = details.Summary() + UiLanguage.T(". Применено: ", ". Applied: ") + pass.Applied +
                UiLanguage.T(", отправлено: ", ", uploaded: ") + pass.Uploaded + ".";
            if (pass.PendingCount > 0)
                text += UiLanguage.T(" В очереди: ", " Pending: ") + pass.PendingCount + ".";
            if (pass.SkippedOccurrences > 0)
                text += UiLanguage.T(" Срабатываний требуют проверки: ", " Occurrences needing review: ") + pass.SkippedOccurrences + ".";
            if (pass.ConflictCount > 0) text += UiLanguage.T(" Конфликтов: ", " Conflicts: ") + pass.ConflictCount + ".";
            return text;
        }

        private void StartReminderExchange(ReminderSyncTrigger reason)
        {
            bool manual = reason == ReminderSyncTrigger.Manual;
            if (_remindersShuttingDown) return;
            if (_exchangeSchedule.Suppress(reason))
            {
                if (_exchangeSchedule.Remaining() > 0 && (reason == ReminderSyncTrigger.Local || reason == ReminderSyncTrigger.Retry))
                    ScheduleReminderExchange(reason);
                return;
            }
            if (Interlocked.CompareExchange(ref _reminderSyncBusy, manual ? 1 : ReminderExchangeLocalWritesAllowed, 0) != 0)
            {
                if (reason == ReminderSyncTrigger.Local || reason == ReminderSyncTrigger.Network ||
                    reason == ReminderSyncTrigger.Continue || reason == ReminderSyncTrigger.Retry)
                    ScheduleReminderExchange(reason);
                return;
            }
            RefreshReminderConflictButton();
            // Consume only signals already present. Edits during the exchange
            // schedule a separate pass, including after a lost upload receipt.
            if (_reminderSyncDebounce != null) _reminderSyncDebounce.Stop();
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool started = false;
                try
                {
                    if (!manual && ReminderSyncHealth.Read().Paused) return;
                    var settings = ReminderSyncSettings.Load();
                    if (settings == null || !settings.IsConfigured ||
                        !ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) { return store.HasSyncBinding(); }))
                    {
                        if (manual) SetReminderSyncStatus(UiLanguage.T("Сначала подключите облако.", "Connect a cloud first."), false);
                        return;
                    }
                    if (!manual && !ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) {
                        return store.SnapshotReadyForAutomaticSync();
                    })) return;
                    bool transition = manual && !ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) {
                        return store.SnapshotEnabled();
                    });
                    // Validate the saved URL and decrypt credentials locally before
                    // requesting migration consent. No network request is made here.
                    var objects = settings.CreateStore();
                    if (transition)
                    {
                        bool confirmed = false;
                        Dispatcher.Invoke(new Action(delegate {
                            confirmed = ConfirmReminderAction(_remindersWindow,UiLanguage.T(
                                "Перейти на обмен снимками? Сначала проверьте резервные копии обоих устройств и облака. Остановите старый обмен на всех устройствах и обновите приложения. AppShelf дополнительно сохранит локальную копию. Старые облачные файлы останутся на месте.",
                                "Switch to snapshots? First verify backups of both devices and the cloud. Stop legacy sync everywhere and update both apps. AppShelf will also save a local backup. Old cloud files will remain in place."),
                                UiLanguage.T("Перейти","Switch"));
                        }));
                        if (!confirmed) return;
                    }
                    // A manual snapshot transition remains exclusive. A normal
                    // manual pass has the same local-write policy as automatic sync.
                    if (!transition) Interlocked.Exchange(ref _reminderSyncBusy, ReminderExchangeLocalWritesAllowed);
                    ReminderSyncHealth.Begin(reason);
                    started = true;
                    SetReminderSyncStatus(UiLanguage.T("Выполняется обмен…", "Synchronizing…"), true);
                    var result = RunConnectedReminderSync(objects,transition);
                    ReminderSyncHealth.Record(result, null);
                    ReloadRemindersAfterCloudSync();
                    bool complete = !result.MorePending && result.PendingCount <= 0 &&
                        result.ConflictCount == 0 && result.SkippedOccurrences == 0;
                    SetReminderSyncStatus(ReminderPassMessage(result), complete);
                    Dispatcher.BeginInvoke(new Action(delegate {
                        _exchangeSchedule.Completed(complete);
                        if (result.MorePending) ScheduleReminderExchange(ReminderSyncTrigger.Continue);
                    }));
                }
                catch (Exception error)
                {
                    if (!started) ReminderSyncHealth.Begin(reason);
                    ReminderSyncHealth.Record(null, error);
                    string failure = SafeReminderSyncError(error);
                    ConfigStore.Log(new IOException(failure));
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        RefreshSyncHealth();
                        if (_reminderSyncStatus != null && !ReminderSyncHealth.Read().LastFailed)
                            SetReminderSyncStatus(UiLanguage.T("Синхронизация не выполнена: ", "Synchronization failed: ") + failure, false);
                    }));
                    if (ShouldRetryReminderSync(error))
                        Dispatcher.BeginInvoke(new Action(delegate {
                            _exchangeSchedule.Failed();
                            if (!ReminderSyncHealth.Read().Paused)
                                ScheduleReminderExchange(ReminderSyncTrigger.Retry);
                        }));
                }
                finally { ReleaseReminderSyncBusy(); }
            });
        }

        private void ReloadRemindersAfterCloudSync()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                RefreshReminderConflicts();
                string warning;
                bool safe;
                ReminderDocument loaded = ReminderStore.ReadPersisted(out warning, out safe);
                if (!safe || loaded == null) return;
                _reminderDocument = loaded;
                _remindersCanSave = true;
                RefreshReminderViewsAfterMutation();
            }));
        }

        internal static bool ShouldRetryReminderSync(Exception error)
        {
            if (error is ReminderMigrationReadException || ReminderCloudHistoryException.Is(error)) return false;
            var http = error as ReminderWebDavException;
            return error is IOException && (http == null || (http.Status != 401 && http.Status != 403));
        }

        internal static string SafeReminderSyncError(Exception error)
        {
            if (error is ReminderMigrationReadException)
                return UiLanguage.T("Не удалось прочитать прежние данные облака за три попытки. Повторите синхронизацию вручную.",
                    "Could not read the previous cloud data after three attempts. Retry sync manually.");
            if (error is YandexOAuthException) return YandexOAuthMessage(error);
            if (ReminderCloudHistoryException.Is(error))
                return UiLanguage.T("Обмен остановлен: данные облака неполные или не соответствуют сохранённым изменениям. Повторите синхронизацию после проверки состояния обмена.",
                    "Sync was stopped: cloud data is incomplete or does not match saved changes. Check sync status and try again.") +
                    " (" + ReminderCloudHistoryException.Code + ")";
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var web = current as System.Net.WebException;
                if (current is TimeoutException || (web != null && web.Status == System.Net.WebExceptionStatus.Timeout))
                    return UiLanguage.T("Превышено время ожидания", "Request timed out");
            }
            string message = error.Message ?? "";
            var match = System.Text.RegularExpressions.Regex.Match(message, @"HTTP (\d{3})");
            if (match.Success)
            {
                string code = match.Groups[1].Value;
                if (code == "401") return UiLanguage.T("Неверный пароль или токен", "Invalid password or token") + " (HTTP 401)";
                if (code == "403") return UiLanguage.T("Доступ запрещён", "Access denied") + " (HTTP 403)";
                if (code == "404") return UiLanguage.T("Папка не найдена", "Folder not found") + " (HTTP 404)";
                return UiLanguage.T("Ошибка облачного сервера", "Cloud server error") + " (HTTP " + code + ")";
            }
            if (message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                return UiLanguage.T("Превышено время ожидания", "Request timed out");
            if (error is InvalidDataException)
                return UiLanguage.T("Проверьте адрес и формат данных облака", "Check the cloud address and data format");
            if (error is IOException || error is System.Net.WebException)
                return UiLanguage.T("Сетевая ошибка или сервер недоступен", "Network error or server unavailable");
            return UiLanguage.T("Не удалось выполнить операцию синхронизации", "Could not complete the sync operation");
        }

        private void SetReminderSyncStatus(string text, bool success)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_reminderSyncStatus == null) return;
                RefreshSyncHealth();
                _reminderSyncStatus.Text = text;
                _reminderSyncStatus.Foreground = success ? WhiteBrush : new SolidColorBrush(Color.FromRgb(240, 148, 148));
            }));
        }

        private static string ReminderSyncBackupPath()
        {
            string folder = Path.Combine(ConfigStore.DirectoryPath, "reminders-sync");
            Directory.CreateDirectory(folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string path = Path.Combine(folder, "before-first-sync-" + stamp + ".sqlite");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(folder, "before-first-sync-" + stamp + "-" + n + ".sqlite");
            return path;
        }

        internal static ReminderSyncSettings ReadReminderSyncForm(int provider, string folder, string login,
            string password, ReminderSyncSettings existing, YandexOAuthGrant oauth)
        {
            string providerId = provider == 2 ? "yandex" : "webdav";
            string url = (folder ?? "").Trim();
            if (provider == 0)
            {
                try { url = ReminderMailFolder.ToAddress(folder, existing != null && existing.Provider == "webdav" ? existing.FolderUrl : null); }
                catch (Exception error)
                {
                    if (!(error is InvalidDataException || error is UriFormatException)) throw;
                    throw new InvalidDataException(UiLanguage.T("Укажите имя папки Mail.ru, например AppShelf.",
                        "Enter a Mail.ru folder name, for example AppShelf."));
                }
            }
            string user = providerId == "yandex" ? "yandex" : (login ?? "").Trim();
            if (String.IsNullOrWhiteSpace(url)) throw new InvalidDataException(UiLanguage.T("Укажите адрес папки в облаке.", "Enter the cloud folder URL."));
            var settings = new ReminderSyncSettings { Version = 1, Provider = providerId, FolderUrl = url, Username = user };
            if (!String.IsNullOrEmpty(password)) settings.ProtectedPassword = ReminderSyncSecret.Protect(password);
            else if (provider == 2 && oauth != null)
            {
                settings.ProtectedPassword = oauth.ProtectedToken;
                settings.YandexPublicClient = oauth.ClientId;
                settings.YandexAccessExpiresUtc = oauth.ExpiresUtc;
            }
            else if (existing != null && existing.Provider == providerId &&
                existing.FolderUrl == url && existing.Username == user)
            {
                settings.ProtectedPassword = existing.ProtectedPassword;
                settings.YandexPublicClient = existing.YandexPublicClient;
                settings.YandexAccessExpiresUtc = existing.YandexAccessExpiresUtc;
            }
            if (String.IsNullOrWhiteSpace(settings.ProtectedPassword))
                throw new InvalidDataException(providerId == "yandex"
                    ? UiLanguage.T("Войдите через браузер или введите OAuth-токен Яндекс Диска.",
                        "Sign in through the browser or enter a Yandex Disk OAuth token.")
                    : UiLanguage.T("Укажите пароль приложения WebDAV.", "Enter the WebDAV app password."));
            settings.CreateStore(); // Validate URL/login/secret before saving.
            return settings;
        }

        // Keep sync controls out of the Save/Cancel draft. These commands apply
        // immediately, using the existing per-profile opt-ins and connection.
        private Action _refreshSyncCommands;
        partial void AddWorkoutSyncControls(Window owner, StackPanel card, ref Action refresh);

        private static TextBlock SyncCaption(string text)
        {
            TextBlock label = Text(text, 12, MutedBrush);
            label.TextWrapping = TextWrapping.Wrap;
            label.Margin = new Thickness(0, 0, 0, 5);
            return label;
        }

        private static StackPanel SyncCard(StackPanel host, string tag, string caption, out Expander section)
        {
            var card = new StackPanel { Margin = new Thickness(10, 4, 10, 4) };
            section = SettingsDisclosure(caption, card, false);
            section.Margin = new Thickness(0);
            section.Foreground = WhiteBrush;
            host.Children.Add(new Border { Tag = tag, Background = TileBrush, BorderBrush = StrokeBrush,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4), Margin = new Thickness(0, 6, 0, 2), Child = section });
            return card;
        }

        private static Button SyncButton(string id, string label)
        {
            var b = ActionButton(label, false);
            b.Tag = id;
            b.HorizontalAlignment = HorizontalAlignment.Left;
            return b;
        }

        // Do not display credentials, query strings, account/folder prefixes,
        // personal host names or opaque identifiers in the settings summary.
        private static string SyncFolderSummary(ReminderSyncSettings config)
        {
            string provider = config.Provider == "yandex" ? UiLanguage.T("Яндекс Диск", "Yandex Disk") :
                ReminderMailFolder.IsAddress(config.FolderUrl)
                    ? UiLanguage.T("Облако Mail.ru", "Mail.ru Cloud") : "WebDAV";
            string leaf = "";
            Uri uri;
            if (Uri.TryCreate(config.FolderUrl, UriKind.Absolute, out uri) &&
                (uri.Scheme == "https" || uri.Scheme == "disk"))
            {
                string path = uri.AbsolutePath.TrimEnd('/');
                leaf = Uri.UnescapeDataString(path.Substring(path.LastIndexOf('/') + 1));
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(leaf, @"\A[\p{L}\p{Nd} _.-]{1,32}\z") ||
                String.Equals(leaf, config.Username, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(leaf, config.ProtectedPassword, StringComparison.Ordinal) ||
                System.Text.RegularExpressions.Regex.IsMatch(leaf, @"[A-Za-z0-9_-]{20}") ||
                leaf.Trim(' ', '.').Length == 0)
                leaf = "•••";
            return provider + UiLanguage.T(" · папка …/", " · folder …/") + leaf;
        }

        private StackPanel SyncSettings(Window owner)
        {
            var panel = new StackPanel { Tag = "Synchronization" };
            TextBlock account = SyncCaption("");
            account.Tag = "SyncAccount";
            account.Foreground = WhiteBrush;
            panel.Children.Add(account);
            TextBlock boundary = SyncCaption("");
            boundary.Tag = "SyncBoundary";
            panel.Children.Add(boundary);
            Button manage = SyncButton("SyncManage", UiLanguage.T("Настроить облако…", "Cloud connection…"));
            panel.Children.Add(manage);
            var immediate = SyncCaption(UiLanguage.T("Настройки обмена применяются сразу, отдельно от кнопки «Сохранить».",
                "Sync changes apply immediately, independently of Save."));
            panel.Children.Add(immediate);
            System.Windows.Automation.AutomationProperties.SetHelpText(manage, immediate.Text);
            Expander remindersSection, journalSection;
            var reminder = SyncCard(panel, "ReminderSyncCard", UiLanguage.T("Напоминания", "Reminders"), out remindersSection);
            var automatic = new CheckBox {
                Content = UiLanguage.T("Автосинхронизация", "Automatic reminder sync"),
                Tag = "ReminderSyncAuto", Foreground = WhiteBrush, Margin = new Thickness(0, 1, 0, 5)
            };
            reminder.Children.Add(automatic);
            var mode = SyncCaption("");
            mode.Tag = "ReminderSyncMode";
            reminder.Children.Add(mode);
            var health = SyncCaption("");
            health.Tag = "ReminderSyncHealth";
            var status = SyncCaption("");
            status.FontWeight = FontWeights.SemiBold;
            status.FontSize = 14;
            status.Tag = "ReminderSyncStatus";
            reminder.Children.Add(status);
            reminder.Children.Add(health);
            var conflicts = SyncCaption("");
            reminder.Children.Add(conflicts);
            var actions = new WrapPanel();
            Button now = ActionButton(UiLanguage.T("Синхронизировать", "Sync now"), true);
            now.Tag = "ReminderSyncNow";
            Button resolve = SyncButton("ReminderSyncResolve", UiLanguage.T("Разрешить конфликты", "Resolve conflicts"));
            System.Windows.Automation.AutomationProperties.SetName(now,
                UiLanguage.T("Синхронизировать напоминания", "Sync reminders now"));
            actions.Children.Add(now);
            actions.Children.Add(resolve);
            reminder.Children.Add(actions);
            Expander diagnosticsSection;
            var diagnostics = SyncCard(panel, "ReminderDiagnostics", UiLanguage.T("Диагностика напоминаний",
                "Reminder diagnostics"), out diagnosticsSection);
            var errors = SyncCaption("");
            errors.Margin = new Thickness(0, 2, 0, 8);
            // Existing profiles can have a pre-journal error history even when disconnected.
            var legacyErrors = SyncCaption("");
            var legacyDisclosure = SettingsDisclosure(UiLanguage.T("Последние ошибки", "Recent errors"), legacyErrors, false);
            panel.Children.Add(legacyDisclosure);
            diagnostics.Children.Add(errors);
            diagnostics.Children.Add(Text(UiLanguage.T("Журнал операций", "Exchange history"), 14, WhiteBrush));
            var exchangeHistory = new StackPanel();
            diagnostics.Children.Add(exchangeHistory);
            var export = new WrapPanel { Margin = new Thickness(0, 10, 0, 2) };
            var copyReport = SyncButton("ReminderSyncReport", UiLanguage.T("Копировать отчёт", "Copy report"));
            var saveReport = SyncButton("ReminderSyncSaveReport", UiLanguage.T("Сохранить в файл…", "Save to file…"));
            var exportStatus = SyncCaption(UiLanguage.T("В отчёте нет данных учётной записи и текстов напоминаний.",
                "The report excludes account details and reminder text."));
            copyReport.Click += delegate
            {
                try
                {
                    Clipboard.SetText(ReminderSyncHealth.Read().Report());
                    exportStatus.Text = UiLanguage.T("Обезличенный отчёт скопирован", "Redacted report copied");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                { exportStatus.Text = UiLanguage.T("Буфер занят. Повторите попытку.", "Clipboard busy. Try again."); }
            };
            saveReport.Click += delegate
            {
                var dialog = new Microsoft.Win32.SaveFileDialog {
                    FileName = "AppShelf-sync-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
                    DefaultExt = ".txt", OverwritePrompt = true, Filter = "Text (*.txt)|*.txt"
                };
                if (dialog.ShowDialog(owner) != true) return;
                try
                {
                    ReminderSyncHealth.Read().SaveReport(dialog.FileName);
                    exportStatus.Text = UiLanguage.T("Обезличенный отчёт сохранён", "Redacted report saved");
                }
                catch (Exception)
                { exportStatus.Text = UiLanguage.T("Не удалось сохранить отчёт.", "Cannot save report."); }
            };
            export.Children.Add(copyReport);
            export.Children.Add(saveReport);
            diagnostics.Children.Add(export);
            diagnostics.Children.Add(exportStatus);
            var journal = SyncCard(panel, "WorkoutSyncCard", UiLanguage.T("Дневник тренировок", "Workout Journal"), out journalSection);
            Action refreshJournal = null;
            AddWorkoutSyncControls(owner, journal, ref refreshJournal);

            bool bound = false;
            bool? displayedBinding = null;
            Action commands = delegate
            {
                bool idle = Interlocked.CompareExchange(ref _reminderSyncBusy, 0, 0) == 0;
                manage.IsEnabled = idle;
                now.IsEnabled = idle && bound;
                resolve.Visibility = bound && _reminderSyncConflictRows.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
                automatic.IsEnabled = bound;
                mode.Text = !bound ? UiLanguage.T("Нет подтверждённого подключения.", "No confirmed connection.") :
                    automatic.IsChecked == true ? UiLanguage.T("Автосинхронизация включена.", "Automatic sync is on.") :
                    UiLanguage.T("Автосинхронизация на паузе. Синхронизация вручную доступна.",
                        "Automatic sync is paused. You can still sync manually.");
            };
            Action refresh = delegate
            {
                // Inspect only when this section is actually displayed. No secrets
                // are decrypted, no preview is built and no transfer is scheduled.
                var config = ReminderSyncSettings.Load();
                bool configured = config != null && config.IsConfigured &&
                    (config.Provider == "webdav" || config.Provider == "yandex");
                bound = false;
                if (configured)
                {
                    try { bound = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store) { return store.HasSyncBinding(); }); }
                    catch (Exception) { /* Unavailable legacy store: do not claim a live connection. */ }
                }
                manage.Content = bound ? UiLanguage.T("Управление облаком…", "Manage cloud…") :
                    UiLanguage.T("Настроить облако…", "Cloud connection…");
                manage.Background = bound ? TileBrush : AccentBrush;
                manage.Foreground = bound ? WhiteBrush : BackgroundBrush;
                manage.BorderBrush = bound ? StrokeBrush : AccentBrush;
                // Preserve manual expansion across navigation and cancelled setup.
                if (displayedBinding != bound)
                {
                    remindersSection.IsExpanded = journalSection.IsExpanded = bound;
                    displayedBinding = bound;
                }
                account.Text = configured ? SyncFolderSummary(config) : UiLanguage.T("Облако не подключено", "No cloud connected");
                boundary.Text = bound ? UiLanguage.T("Одно облако, два независимых режима обмена.",
                    "One cloud, with separate sync controls.") : UiLanguage.T(
                    "Для первого подключения нужен предварительный просмотр и подтверждение объединения напоминаний. Обмен дневником включается отдельно.",
                    "First preview and confirm the reminder merge to connect a cloud. Journal sync is a separate choice.");
                automatic.IsChecked = bound && !ReminderSyncHealth.Read().Paused;
                _reminderSyncStatus = status;
                _reminderSyncHealthText = health;
                _reminderSyncErrors = errors;
                _exchangeHistory = exchangeHistory;
                var savedHealth = ReminderSyncHealth.Read();
                legacyDisclosure.Visibility = !bound && savedHealth.Errors != null && savedHealth.Errors.Length != 0 ?
                    Visibility.Visible : Visibility.Collapsed;
                legacyErrors.Text = savedHealth.Errors == null ? "" : String.Join("\n", savedHealth.Errors);
                _reminderSyncConflicts = conflicts;
                _reminderSyncResolve = resolve;
                _refreshSyncCommands = commands;
                if (bound) RefreshReminderConflicts();
                else { RefreshSyncHealth(); conflicts.Text = ""; resolve.IsEnabled = false; }
                commands();
                if (refreshJournal != null) refreshJournal();
            };
            panel.IsVisibleChanged += delegate { if (panel.IsVisible) refresh(); };
            owner.Closed += delegate
            {
                if (_refreshSyncCommands != commands) return;
                _refreshSyncCommands = null;
                _reminderSyncStatus = null;
                _reminderSyncHealthText = null;
                _reminderSyncErrors = null;
                _exchangeHistory = null;
                _reminderSyncConflicts = null;
                _reminderSyncResolve = null;
            };
            automatic.Click += delegate
            {
                if (!bound) return;
                try
                {
                    ReminderSyncHealth.Pause(automatic.IsChecked != true);
                    if (automatic.IsChecked == true) ScheduleReminderExchange(ReminderSyncTrigger.Enable);
                    else if (_reminderSyncDebounce != null) _reminderSyncDebounce.Stop();
                }
                catch (Exception)
                {
                    automatic.IsChecked = !ReminderSyncHealth.Read().Paused;
                    SetReminderSyncStatus(UiLanguage.T("Не удалось сохранить режим обмена.", "Cannot save sync mode."), false);
                }
                commands();
            };
            resolve.Click += delegate { ShowReminderConflictWindow(owner); };
            now.Click += delegate { SyncRemindersNow(); };
            manage.Click += delegate
            {
                ShowCloudConnection(owner);
                status.Text = "";
                refresh();
            };
            return panel;
        }

        private void SyncRemindersNow()
        {
            StartReminderExchange(ReminderSyncTrigger.Manual);
        }

        private static string YandexOAuthMessage(Exception error)
        {
            var oauth = error as YandexOAuthException;
            if (oauth == null)
                return UiLanguage.T("Не удалось войти в Яндекс.", "Could not sign in to Yandex.");
            switch (oauth.Issue)
            {
                case YandexOAuthIssue.ClientId:
                    return UiLanguage.T("Укажите публичный Client ID приложения Яндекса.", "Enter the Yandex app's public Client ID.");
                case YandexOAuthIssue.Port:
                    return UiLanguage.T("Локальный порт недоступен. Закройте другие окна входа и попробуйте снова.",
                        "The local port is unavailable. Close other sign-in windows and try again.");
                case YandexOAuthIssue.Browser:
                    return UiLanguage.T("Не удалось открыть браузер по умолчанию.", "Could not open your default browser.");
                case YandexOAuthIssue.Expired:
                    return UiLanguage.T("Срок действия входа истёк. Войдите в Яндекс снова.",
                        "The sign-in expired. Sign in to Yandex again.");
                case YandexOAuthIssue.Code:
                    return UiLanguage.T("Введите одноразовый код из браузера.", "Enter the one-time code from the browser.");
                case YandexOAuthIssue.Denied:
                    return UiLanguage.T("Доступ в браузере не подтверждён.", "Access was not authorized in the browser.");
                default:
                    return UiLanguage.T("Яндекс не выдал доступ. Проверьте Client ID, адрес возврата и права или войдите снова.",
                        "Yandex did not issue access. Check the Client ID, redirect address and permissions, or sign in again.");
            }
        }

        // The injected operations are used by the Windows UI regression. The
        // real entry always supplies a browser and the fixed HTTPS endpoint.
        internal YandexOAuthGrant ShowYandexSignIn(Window owner, string publicClientId, Action<Uri> open,
            Func<string, CancellationToken, byte[]> post)
        {
            bool dark = !(owner.Background == Brushes.White);
            var palette = new CloudPalette(dark);
            Window dialog = NewCloudWindow(owner, UiLanguage.T("Вход на Яндекс Диск", "Yandex Disk sign-in"), 370, dark);
            dialog.Tag = "YandexLogin";
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            dialog.Content = scroll;
            var body = new StackPanel { Margin = new Thickness(18) };
            scroll.Content = body;
            body.Children.Add(palette.Label(UiLanguage.T(
                "AppShelf откроет Яндекс в вашем браузере. Пароль Яндекса в AppShelf не вводится.",
                "AppShelf opens Yandex in your browser. You do not enter your Yandex password in AppShelf."), 12, palette.Secondary));
            var developer = new StackPanel();
            developer.Children.Add(palette.Label(UiLanguage.T("Публичный Client ID приложения", "Public app Client ID"), 12, palette.Secondary));
            var id = new TextBox { Text = publicClientId ?? "", MaxLength = 80, Tag = "YandexClientId",
                MinHeight = 30, Margin = new Thickness(0, 2, 0, 8) };
            palette.StyleInput(id, UiLanguage.T("Публичный Client ID приложения", "Public app Client ID"));
            developer.Children.Add(id);
            var setup = palette.Button("YandexRegistration", UiLanguage.T("Где взять Client ID", "Where to find the Client ID"), false, true);
            setup.Click += delegate
            {
                try { open(new Uri("https://yandex.ru/dev/id/doc/ru/register-auth")); }
                catch (Exception error) { /* Only a fixed link leaves this dialog. */ id.ToolTip = YandexOAuthMessage(error); }
            };
            developer.Children.Add(setup);
            bool builtIn = !String.IsNullOrWhiteSpace(publicClientId) &&
                String.Equals(publicClientId, RegisteredYandexClientId, StringComparison.Ordinal);
            bool builtInLoopback = builtIn && RegisteredYandexLoopbackRegistered;
            var codeMode = new CheckBox { IsChecked = !builtInLoopback, Tag = "YandexCodeMode", Foreground = palette.Text,
                Content = UiLanguage.T("Ввести код из браузера вместо автоматического возврата",
                    "Enter a browser code instead of returning automatically"),
                Margin = new Thickness(0, 10, 0, 5) };
            body.Children.Add(codeMode);
            var redirect = palette.Label("", 12, palette.Secondary);
            developer.Children.Add(redirect);
            if (builtIn)
                body.Children.Add(new Expander { Tag = "YandexDeveloperOptions", Header = UiLanguage.T(
                    "Параметры для разработчика", "Developer options"), Foreground = palette.Secondary,
                    Content = developer, Margin = new Thickness(0, 2, 0, 5) });
            else body.Children.Add(developer);
            var codeInput = new PasswordBox { Tag = "YandexOneTimeCode", MaxLength = 1024, MinHeight = 30,
                Margin = new Thickness(0, 3, 0, 6), Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(codeInput,
                UiLanguage.T("Одноразовый код из браузера", "One-time code from the browser"));
            palette.StyleInput(codeInput, UiLanguage.T("Одноразовый код из браузера", "One-time code from the browser"));
            body.Children.Add(codeInput);
            var status = palette.Label("", 12, palette.Secondary);
            status.Tag = "YandexSignInStatus";
            body.Children.Add(status);
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            body.Children.Add(actions);
            var start = palette.Button("YandexStart", UiLanguage.T("Открыть браузер", "Open browser"), true);
            start.Margin = new Thickness(0, 0, 6, 6);
            actions.Children.Add(start);
            var redeem = palette.Button("YandexRedeem", UiLanguage.T("Подтвердить код", "Confirm code"), true);
            redeem.Margin = new Thickness(0, 0, 6, 6);
            actions.Children.Add(redeem);
            var cancel = palette.Button("YandexCancel", UiLanguage.T("Отмена", "Cancel"), false);
            cancel.Margin = new Thickness(0, 0, 6, 6);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.Close(); };
            actions.Children.Add(cancel);

            var cancellation = new CancellationTokenSource();
            bool working = false, closed = false;
            YandexOAuthAttempt screenAttempt = null;
            YandexOAuthGrant grant = null;
            Action refresh = delegate
            {
                bool currentBuiltIn = String.Equals(id.Text.Trim(), RegisteredYandexClientId, StringComparison.Ordinal);
                bool codeAvailable = !currentBuiltIn || RegisteredYandexCodeRegistered;
                codeMode.Visibility = codeAvailable ? Visibility.Visible : Visibility.Collapsed;
                if (!codeAvailable) codeMode.IsChecked = false;
                bool screen = codeMode.IsChecked == true;
                redirect.Text = UiLanguage.T("Адрес возврата в регистрации: ", "Registered redirect address: ") +
                    (screen ? YandexOAuthAttempt.ScreenRedirect : YandexOAuthAttempt.LoopbackRedirect);
                codeInput.Visibility = redeem.Visibility = screen && screenAttempt != null ? Visibility.Visible : Visibility.Collapsed;
                id.IsEnabled = codeMode.IsEnabled = start.IsEnabled = setup.IsEnabled = !working;
                codeInput.IsEnabled = redeem.IsEnabled = !working;
            };
            codeMode.Click += delegate { screenAttempt = null; codeInput.Clear(); status.Text = ""; refresh(); };
            id.TextChanged += delegate { screenAttempt = null; codeInput.Clear(); status.Text = ""; refresh(); };
            Action<Func<YandexOAuthGrant>> background = delegate(Func<YandexOAuthGrant> operation)
            {
                working = true;
                refresh();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    YandexOAuthGrant result = null;
                    Exception failure = null;
                    try { result = operation(); }
                    catch (Exception error) { failure = error; }
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        working = false;
                        if (closed) { cancellation.Dispose(); return; }
                        if (result != null) { grant = result; dialog.DialogResult = true; return; }
                        status.Text = YandexOAuthMessage(failure);
                        screenAttempt = null;
                        codeInput.Clear();
                        refresh();
                    }));
                });
            };
            start.Click += delegate
            {
                try
                {
                    bool typedCode = codeMode.IsChecked == true;
                    var attempt = new YandexOAuthAttempt(id.Text, typedCode);
                    if (typedCode)
                    {
                        open(attempt.AuthorizationUri);
                        screenAttempt = attempt;
                        codeInput.Clear();
                        status.Text = UiLanguage.T("Скопируйте одноразовый код со страницы Яндекса и введите его здесь.",
                            "Copy the one-time code shown on the Yandex page and enter it here.");
                        refresh();
                        codeInput.Focus();
                    }
                    else
                    {
                        status.Text = UiLanguage.T("Подтвердите доступ в браузере. Ожидаем возврат в AppShelf…",
                            "Approve access in your browser. Waiting to return to AppShelf…");
                        background(delegate { return attempt.SignInLoopback(open, cancellation.Token, post); });
                    }
                }
                catch (Exception error) { status.Text = YandexOAuthMessage(error); }
            };
            redeem.Click += delegate
            {
                var attempt = screenAttempt;
                if (attempt == null || working) return;
                string code = codeInput.Password;
                if (String.IsNullOrWhiteSpace(code))
                {
                    status.Text = YandexOAuthMessage(new YandexOAuthException(YandexOAuthIssue.Code));
                    return;
                }
                codeInput.Clear();
                status.Text = UiLanguage.T("Проверяем код…", "Checking the code…");
                background(delegate { return attempt.Redeem(code, cancellation.Token, post); });
            };
            dialog.Closed += delegate { closed = true; cancellation.Cancel(); codeInput.Clear(); screenAttempt = null; };
            refresh();
            if (builtIn)
                dialog.Loaded += delegate { start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            dialog.ShowDialog();
            if (!working) cancellation.Dispose();
            return grant;
        }

        private enum CloudMode { Setup, Preview, Manage, Folder, Credentials }
        private const int MailCloud = 0, WebDavCloud = 1, DiskCloud = 2;
        // Public identifier from AppShelf's app registration. Never use or
        // store a Client secret in a desktop binary.
        private static readonly string RegisteredYandexClientId = "f1a3012caaaa403ebb81f439ebcdc9e7";
        // The public app metadata confirms the exact loopback callback.
        // Do not offer an unregistered screen-code redirect for this Client ID.
        private static readonly bool RegisteredYandexLoopbackRegistered = true;
        private static readonly bool RegisteredYandexCodeRegistered = false;

        private static int CloudProviderIndex(ReminderSyncSettings settings)
        {
            if (settings == null) return MailCloud;
            if (settings.Provider == "yandex") return DiskCloud;
            return ReminderMailFolder.IsAddress(settings.FolderUrl) ? MailCloud : WebDavCloud;
        }

        private static string CloudProviderName(int provider)
        {
            return provider == MailCloud ? UiLanguage.T("Облако Mail.ru", "Mail.ru Cloud") :
                provider == DiskCloud ? UiLanguage.T("Яндекс Диск", "Yandex Disk") : "WebDAV";
        }

        private static string CloudFolderDisplay(int provider, ReminderSyncSettings settings)
        {
            if (settings == null) return "";
            string folder = settings.FolderUrl ?? "";
            if (provider == MailCloud) return ReminderMailFolder.Display(folder);
            if (provider == DiskCloud && folder.StartsWith("disk:/", StringComparison.Ordinal)) return folder.Substring(6);
            return folder;
        }

        internal static string YandexFolderPath(string input)
        {
            string path = (input ?? "").Trim();
            if (path.StartsWith("disk:/", StringComparison.Ordinal)) path = path.Substring(6);
            if (path.Length == 0 || path.Length > 1024)
                throw new InvalidDataException(UiLanguage.T("Укажите имя папки на Диске.", "Enter a folder name on Disk."));
            foreach (string part in path.Split('/'))
            {
                if (String.IsNullOrWhiteSpace(part) || part.Trim() == "." || part.Trim() == ".." ||
                    part.IndexOfAny(new[] { ':', '\\', '<', '>', '"', '*', '|', '\r', '\n', '\t' }) >= 0)
                    throw new InvalidDataException(UiLanguage.T("Укажите имя или относительный путь папки на Диске.",
                        "Enter a folder name or relative path on Disk."));
                foreach (char c in part) if (Char.IsControl(c)) throw new InvalidDataException();
            }
            return "disk:/" + path;
        }

        internal static ReminderSyncSettings ChangeCloudFolderDraft(ReminderSyncSettings saved, string input)
        {
            int provider = CloudProviderIndex(saved);
            string next = provider == MailCloud ? ReminderMailFolder.ToAddress(input, saved.FolderUrl) :
                provider == DiskCloud ? YandexFolderPath(input) : (input ?? "").Trim();
            if (provider == WebDavCloud)
            {
                Uri oldUri, newUri;
                // Do not send an established password to a different host or
                // transfer consent to another account from a folder editor.
                if (!Uri.TryCreate(saved.FolderUrl, UriKind.Absolute, out oldUri) ||
                    !Uri.TryCreate(next, UriKind.Absolute, out newUri) ||
                    newUri.Scheme != Uri.UriSchemeHttps || oldUri.Scheme != newUri.Scheme ||
                    !String.Equals(oldUri.IdnHost, newUri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                    oldUri.Port != newUri.Port || ReminderMailFolder.IsAddress(next) ||
                    newUri.UserInfo.Length != 0 || newUri.Query.Length != 0 || newUri.Fragment.Length != 0)
                    throw new InvalidDataException(UiLanguage.T("При смене сервера сначала отключите старое облако, затем подключите новое.",
                        "To change the server, disconnect this cloud first, then connect the new one."));
            }
            return new ReminderSyncSettings { Version = saved.Version, Provider = saved.Provider,
                FolderUrl = next, Username = saved.Username, ProtectedPassword = saved.ProtectedPassword,
                YandexPublicClient = saved.YandexPublicClient, YandexAccessExpiresUtc = saved.YandexAccessExpiresUtc };
        }

        private static bool SameCloudSettings(ReminderSyncSettings left, ReminderSyncSettings right)
        {
            if (left == null || right == null) return left == right;
            return left.Version == right.Version && left.Provider == right.Provider &&
                left.FolderUrl == right.FolderUrl && left.Username == right.Username &&
                left.ProtectedPassword == right.ProtectedPassword && left.YandexPublicClient == right.YandexPublicClient &&
                left.YandexAccessExpiresUtc == right.YandexAccessExpiresUtc;
        }

        private static IReminderSyncObjectStore CloudConnectionStore(ReminderSyncSettings config)
        {
            return config.CreateStore(); // Cloud UI transport boundary.
        }

        internal static void CheckCloudReadOnly(IReminderSyncObjectStore target)
        {
            // WebDAV issues PROPFIND and Yandex issues GET. No object content
            // (including the space marker) is read, and nothing is written.
            target.ListNames();
        }

        internal static void CheckCloudIdentity(IReminderSyncObjectStore target, string binding)
        {
            // Used only on explicit Save of an existing connection, never from
            // the "Check connection" action. A different or missing marker
            // cannot inherit this profile's opt-ins or queue.
            new ReminderSyncSpaceStore(target).RequireBound(binding);
        }

        private static bool CloudDarkTheme()
        {
            if (SystemParameters.HighContrast) return false;
            try
            {
                object value = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 0);
                return !(value is int) || (int)value == 0;
            }
            catch (Exception) { return true; }
        }

        internal sealed class CloudPalette
        {
            internal readonly Brush Back, Surface, Input, Text, Secondary, Line, Accent, AccentText, Hover, Wrong;
            internal CloudPalette(bool dark)
            {
                bool contrast = SystemParameters.HighContrast;
                Back = contrast ? SystemColors.WindowBrush : dark ? BackgroundBrush : Brushes.White;
                Surface = contrast ? SystemColors.WindowBrush : dark ? TileBrush : CloudColor("#F0F4FA");
                Input = contrast ? SystemColors.WindowBrush : dark ? CloudColor("#172338") : Brushes.White;
                Text = contrast ? SystemColors.WindowTextBrush : dark ? WhiteBrush : CloudColor("#19273A");
                Secondary = contrast ? SystemColors.WindowTextBrush : dark ? MutedBrush : CloudColor("#44566F");
                Line = contrast ? SystemColors.WindowTextBrush : dark ? StrokeBrush : CloudColor("#A6B5C9");
                Accent = contrast ? SystemColors.HighlightBrush : dark ? CloudColor("#92C4FF") : CloudColor("#1254B0");
                AccentText = contrast ? SystemColors.HighlightTextBrush : dark ? CloudColor("#132238") : Brushes.White;
                Hover = contrast ? SystemColors.WindowBrush : dark ? CloudColor("#314665") : CloudColor("#DCE9FE");
                Wrong = contrast ? SystemColors.WindowTextBrush : dark ? CloudColor("#FFB0AD") : CloudColor("#9B221B");
            }

            private static Brush CloudColor(string value)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
                b.Freeze();
                return b;
            }

            internal TextBlock Label(string value, double size, Brush foreground)
            {
                return new TextBlock { Text = value, FontSize = size, Foreground = foreground,
                    TextWrapping = TextWrapping.Wrap };
            }

            private FrameworkElementFactory Frame()
            {
                var frame = new FrameworkElementFactory(typeof(Border));
                frame.Name = "CloudFrame";
                frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                foreach (var property in new[] { Border.BackgroundProperty, Border.BorderBrushProperty,
                    Border.BorderThicknessProperty, Border.PaddingProperty })
                    frame.SetBinding(property, new System.Windows.Data.Binding(property.Name) {
                        RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                return frame;
            }

            internal Button Button(string tag, string caption, bool primary, bool link = false)
            {
                var frame = Frame();
                var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
                presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                frame.AppendChild(presenter);
                var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
                var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                if (!primary) hover.Setters.Add(new Setter(Border.BackgroundProperty, Hover, "CloudFrame"));
                hover.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "CloudFrame"));
                template.Triggers.Add(hover);
                var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
                focus.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? Text : Accent, "CloudFrame"));
                focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "CloudFrame"));
                template.Triggers.Add(focus);
                var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55, "CloudFrame"));
                template.Triggers.Add(disabled);
                var button = new Button { Tag = tag, Content = caption, Template = template,
                    Background = primary ? Accent : link ? Brushes.Transparent : Surface,
                    Foreground = primary ? AccentText : link ? Accent : Text,
                    BorderBrush = primary ? Accent : link ? Brushes.Transparent : Line,
                    BorderThickness = new Thickness(1), MinHeight = link ? 29 : 34,
                    Padding = link ? new Thickness(5, 3, 5, 3) : new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 4), FontSize = 12.5, Cursor = Cursors.Hand };
                System.Windows.Automation.AutomationProperties.SetName(button, caption);
                return button;
            }

            internal void StyleInput(Control input, string name)
            {
                var frame = Frame();
                var box = new FrameworkElementFactory(typeof(ScrollViewer));
                box.Name = "PART_ContentHost";
                box.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                box.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
                frame.AppendChild(box);
                var template = new ControlTemplate(input.GetType()) { VisualTree = frame };
                var focus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
                focus.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "CloudFrame"));
                focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "CloudFrame"));
                template.Triggers.Add(focus);
                input.Template = template;
                input.Background = Input; input.Foreground = Text; input.BorderBrush = Line;
                input.BorderThickness = new Thickness(1); input.MinHeight = 32;
                input.FontSize = 13; input.Padding = new Thickness(8, 5, 8, 5);
                input.VerticalContentAlignment = VerticalAlignment.Center;
                if (input is TextBox) ((TextBox)input).CaretBrush = Text;
                if (input is PasswordBox) ((PasswordBox)input).CaretBrush = Text;
                System.Windows.Automation.AutomationProperties.SetName(input, name);
            }

            internal Border Card(UIElement child)
            {
                return new Border { Child = child, Background = Surface, BorderBrush = Line,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10), Margin = new Thickness(0, 4, 0, 8) };
            }
        }

        private static Window NewCloudWindow(Window owner, string caption, double height, bool dark)
        {
            var palette = new CloudPalette(dark);
            double maximumHeight = Math.Max(285, SystemParameters.WorkArea.Height - 20);
            var window = new Window { Title = "AppShelf — " + caption, Owner = owner, Width = 520,
                MinWidth = 370, Height = Math.Min(height, maximumHeight), MinHeight = 284,
                MaxHeight = maximumHeight, ShowInTaskbar = false, UseLayoutRounding = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            FluentUi.PrepareWindow(window, dark, false);
            window.Background = palette.Back;
            window.Foreground = palette.Text;
            return window;
        }

        // Icons are display-only and never downloaded at runtime. Unlicensed
        // provider marks fall back to the same neutral protocol/cloud artwork.
        private static ImageSource _cloudDiskMark;
        private static FrameworkElement CloudProviderIcon(int provider, CloudPalette palette)
        {
            if (provider == DiskCloud)
            {
                if (_cloudDiskMark == null)
                {
                    using (var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("AppShelf.YandexDisk.png"))
                    {
                        if (resource != null)
                        {
                            var image = new System.Windows.Media.Imaging.BitmapImage();
                            image.BeginInit();
                            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            image.StreamSource = resource;
                            image.EndInit();
                            image.Freeze();
                            _cloudDiskMark = image;
                        }
                    }
                }
                if (_cloudDiskMark != null) return new Image { Tag = "CloudOfficialYandexMark", Source = _cloudDiskMark,
                    Width = 24, Height = 24, Stretch = Stretch.Uniform, Focusable = false, IsHitTestVisible = false };
            }
            string data = provider == WebDavCloud
                ? "M 3,4 L 21,4 21,10 3,10 Z M 3,14 L 21,14 21,20 3,20 Z M 6,7 L 7,7 M 6,17 L 7,17"
                : "M 6,19 C 2,19 1,12 6,11 C 7,3 18,3 19,11 C 25,12 24,19 20,19 Z";
            return new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Stroke = palette.Accent,
                StrokeThickness = 1.6, Width = 24, Height = 24, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Focusable = false, IsHitTestVisible = false };
        }

        private void ShowCloudConnection(Window owner)
        {
            ShowCloudConnectionDialog(owner, CloudDarkTheme());
        }

        private void ShowCloudConnectionDialog(Window owner, bool dark)
        {
            if (_reminderSyncWindow != null) { _reminderSyncWindow.Activate(); return; }
            string profile = ConfigStore.DirectoryPath;
            string bound = null;
            bool canMerge = ReminderStore.SupportsFirstMerge;
            if (canMerge)
            {
                try { bound = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore s) { return s.ReadSyncBinding(); }); }
                catch (Exception error)
                {
                    ConfigStore.Log(new IOException(SafeReminderSyncError(error)));
                    canMerge = false;
                }
            }
            ReminderSyncSettings persisted = ReminderSyncSettings.Load();
            ReminderSyncSettings saved = persisted;
            if (saved != null && (!saved.IsConfigured || (saved.Provider != "yandex" && saved.Provider != "webdav")))
                saved = null;

            var palette = new CloudPalette(dark);
            var dialog = NewCloudWindow(owner, bound == null
                ? UiLanguage.T("Подключение облака", "Cloud connection") : UiLanguage.T("Управление облаком", "Manage cloud"), 468, dark);
            _reminderSyncWindow = dialog;
            dialog.Tag = "CloudConnection";
            var root = new DockPanel { Margin = new Thickness(16) };
            dialog.Content = root;
            var heading = palette.Label("", 21, palette.Text);
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 8);
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);
            var footer = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            root.Children.Add(scroll);
            var body = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            scroll.Content = body;
            var status = palette.Label("", 12, palette.Secondary);
            status.Tag = "CloudStatus";
            status.Margin = new Thickness(0, 7, 0, 1);
            System.Windows.Automation.AutomationProperties.SetHelpText(status, UiLanguage.T("Состояние операции", "Operation status"));
            CloudMode mode = bound == null ? CloudMode.Setup : CloudMode.Manage;
            int provider = CloudProviderIndex(saved);
            string[] folders = new string[3], users = new string[3];
            if (saved != null)
            {
                folders[provider] = CloudFolderDisplay(provider, saved);
                users[provider] = saved.Username;
            }
            YandexOAuthGrant oauth = null;
            PasswordBox password = null;
            ReminderSyncSettings candidate = null;
            ReminderSyncFirstPreview plan = null;
            bool busy = false, closed = false, advanced = false;
            Action render = null;

            Action<string, bool> report = delegate(string message, bool error)
            {
                status.Text = message;
                status.Foreground = error ? palette.Wrong : palette.Secondary;
            };
            Func<Button, RoutedEventHandler, Button> wire = delegate(Button button, RoutedEventHandler handler)
            {
                button.Click += handler;
                return button;
            };
            Func<SqliteReminderStore, bool> stillCurrent = delegate(SqliteReminderStore s)
            {
                return profile == ConfigStore.DirectoryPath && s.ReadSyncBinding() == bound &&
                    SameCloudSettings(ReminderSyncSettings.Load(), persisted);
            };
            Action<Func<object>, Action<object>, string> run = delegate(Func<object> operation, Action<object> done, string failed)
            {
                if (busy || Interlocked.CompareExchange(ref _reminderSyncBusy, 1, 0) != 0)
                {
                    report(UiLanguage.T("Обмен уже выполняется. Попробуйте чуть позже.", "Sync is already running. Try again shortly."), true);
                    return;
                }
                busy = true;
                body.IsEnabled = footer.IsEnabled = false;
                report(UiLanguage.T("Выполняется…", "Working…"), false);
                RefreshReminderConflictButton();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    object result = null; Exception issue = null;
                    try { result = operation(); }
                    catch (Exception ex) { issue = ex; }
                    finally { Interlocked.Exchange(ref _reminderSyncBusy, 0); }
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        busy = false;
                        if (closed) return;
                        body.IsEnabled = footer.IsEnabled = true;
                        RefreshReminderConflictButton();
                        if (issue != null)
                        {
                            // No raw server response/link/credential should reach UI or logs.
                            string safe = SafeReminderSyncError(issue);
                            ConfigStore.Log(new IOException(safe));
                            report(failed + safe, true);
                        }
                        else done(result);
                    }));
                });
            };
            Action<ReminderSyncSettings> check = delegate(ReminderSyncSettings configured)
            {
                run(delegate { CheckCloudReadOnly(CloudConnectionStore(configured)); return null; },
                    delegate { report(UiLanguage.T("Папка доступна для чтения. Обмен не запускался.",
                        "The folder is readable. No sync ran."), false); },
                    UiLanguage.T("Проверка не удалась: ", "Check failed: "));
            };
            Func<ReminderSyncSettings> readDraft = delegate
            {
                if (mode == CloudMode.Folder) return ChangeCloudFolderDraft(saved, folders[provider]);
                string folder = mode == CloudMode.Credentials || (mode == CloudMode.Setup && saved != null &&
                    CloudProviderIndex(saved) == provider && provider == DiskCloud &&
                    folders[provider] == CloudFolderDisplay(provider, saved))
                    ? saved.FolderUrl : provider == DiskCloud ? YandexFolderPath(folders[provider]) : folders[provider];
                string user = mode == CloudMode.Credentials ? saved.Username : users[provider];
                if (provider == MailCloud && (String.IsNullOrWhiteSpace(user) || user.IndexOf('@') < 1) &&
                    (saved == null || saved.Username != user))
                    throw new InvalidDataException(UiLanguage.T("Укажите адрес почты Mail.", "Enter your Mail email address."));
                if (mode == CloudMode.Credentials && oauth == null && (password == null || password.Password.Length == 0))
                    throw new InvalidDataException(UiLanguage.T("Укажите новые данные для входа.", "Enter new sign-in credentials."));
                if (mode == CloudMode.Credentials && provider == MailCloud) folder = CloudFolderDisplay(provider, saved);
                return ReadReminderSyncForm(provider, folder, user, password == null ? null : password.Password,
                    saved != null && CloudProviderIndex(saved) == provider ? saved : null, oauth);
            };
            Action<Action<ReminderSyncSettings>> withDraft = delegate(Action<ReminderSyncSettings> action)
            {
                ReminderSyncSettings current;
                try { current = readDraft(); }
                catch (Exception ex)
                {
                    report(ex is YandexOAuthException ? YandexOAuthMessage(ex) :
                        ex is InvalidDataException && ex.Message != new InvalidDataException().Message
                            ? ex.Message : SafeReminderSyncError(ex), true);
                    return;
                }
                action(current);
            };
            Action<CloudMode> switchMode = delegate(CloudMode next)
            {
                if (password != null) password.Clear();
                password = null; oauth = null; advanced = false;
                candidate = null; plan = null; mode = next;
                if (next == CloudMode.Manage || next == CloudMode.Folder || next == CloudMode.Credentials)
                {
                    provider = CloudProviderIndex(saved);
                    folders[provider] = CloudFolderDisplay(provider, saved);
                    users[provider] = saved == null ? "" : saved.Username;
                }
                report("", false);
                render();
            };

            Func<string, string, string, Action<string>, StackPanel> field = delegate(string tag, string label, string value, Action<string> changed)
            {
                var group = new StackPanel { Margin = new Thickness(0, 3, 0, 6) };
                var caption = palette.Label(label, 12, palette.Secondary);
                caption.Margin = new Thickness(0, 0, 0, 3);
                group.Children.Add(caption);
                var input = new TextBox { Tag = tag, MaxLength = 2048, Text = value ?? "" };
                palette.StyleInput(input, label);
                System.Windows.Automation.AutomationProperties.SetLabeledBy(input, caption);
                input.TextChanged += delegate { changed(input.Text); report("", false); };
                group.Children.Add(input);
                return group;
            };
            Action<StackPanel, string, string> secretField = delegate(StackPanel parent, string tag, string label)
            {
                var caption = palette.Label(label, 12, palette.Secondary);
                caption.Margin = new Thickness(0, 3, 0, 3);
                parent.Children.Add(caption);
                password = new PasswordBox { Tag = tag, MaxLength = 2048, Margin = new Thickness(0, 0, 0, 4) };
                palette.StyleInput(password, label);
                System.Windows.Automation.AutomationProperties.SetLabeledBy(password, caption);
                password.PasswordChanged += delegate { report("", false); };
                parent.Children.Add(password);
            };
            Func<string> folderLabel = delegate
            {
                return provider == WebDavCloud ? UiLanguage.T("Адрес папки (HTTPS)", "Folder address (HTTPS)") :
                    UiLanguage.T("Имя папки", "Folder name");
            };
            Action<StackPanel> authFields = delegate(StackPanel parent)
            {
                if (provider == DiskCloud)
                {
                    string knownId = saved != null && saved.Provider == "yandex" ? saved.YandexPublicClient : null;
                    if (String.IsNullOrWhiteSpace(knownId)) knownId = RegisteredYandexClientId;
                    var signIn = palette.Button("CloudYandexSignIn", UiLanguage.T("Войти через Яндекс", "Sign in with Yandex"), false);
                    signIn.HorizontalAlignment = HorizontalAlignment.Left;
                    signIn.Click += delegate
                    {
                        var grant = ShowYandexSignIn(dialog, knownId, YandexOAuthAttempt.OpenBrowser, YandexOAuthAttempt.PostToken);
                        if (grant == null)
                        {
                            report(UiLanguage.T("Вход отменён. Прежние настройки не изменены.",
                                "Sign-in cancelled. Previous settings are unchanged."), false);
                            return;
                        }
                        if (password != null) password.Clear();
                        password = null; advanced = false; oauth = grant;
                        report("", false);
                        render();
                    };
                    parent.Children.Add(signIn);
                    if (oauth != null)
                        parent.Children.Add(palette.Label(UiLanguage.T("Вход выполнен. Обмен ещё не подключён.",
                            "Signed in. Sync is not connected yet."), 12, palette.Secondary));
                    else if (saved != null && saved.Provider == "yandex" && saved.IsConfigured && mode == CloudMode.Setup)
                        parent.Children.Add(palette.Label(UiLanguage.T("Есть сохранённый вход для прежней папки.",
                            "Saved sign-in is available for the existing folder."), 12, palette.Secondary));
                    var legacy = palette.Button("CloudYandexLegacy", advanced ?
                        UiLanguage.T("Скрыть дополнительные настройки", "Hide advanced options") :
                        UiLanguage.T("Дополнительные настройки", "Advanced options"), false, true);
                    legacy.HorizontalAlignment = HorizontalAlignment.Left;
                    legacy.Click += delegate
                    {
                        if (password != null) password.Clear();
                        password = null; advanced = !advanced; render();
                    };
                    parent.Children.Add(legacy);
                    if (advanced) secretField(parent, "CloudLegacyYandexToken", UiLanguage.T("Токен старого подключения (необязательно)",
                        "Legacy connection token (optional)"));
                    return;
                }
                secretField(parent, "CloudAppPassword", UiLanguage.T("Пароль приложения", "App password"));
                if (provider == MailCloud)
                {
                    var help = palette.Button("CloudMailPassword", UiLanguage.T("Создать пароль приложения", "Create an app password"), false, true);
                    help.HorizontalAlignment = HorizontalAlignment.Left;
                    help.Click += delegate
                    {
                        try { YandexOAuthAttempt.OpenBrowser(new Uri(ReminderMailFolder.AppPasswordPage)); }
                        catch (Exception) { report(UiLanguage.T("Не удалось открыть страницу Mail в браузере.",
                            "Could not open the Mail page in your browser."), true); }
                    };
                    parent.Children.Add(help);
                }
            };

            render = delegate
            {
                if (status.Parent is Panel) ((Panel)status.Parent).Children.Remove(status);
                body.Children.Clear(); footer.Children.Clear();
                scroll.ScrollToTop();
                string caption = mode == CloudMode.Manage ? UiLanguage.T("Управление облаком", "Manage cloud") :
                    mode == CloudMode.Folder ? UiLanguage.T("Изменить папку", "Change folder") :
                    mode == CloudMode.Credentials ? UiLanguage.T("Настройки подключения", "Connection settings") :
                    mode == CloudMode.Preview ? UiLanguage.T("Предварительный просмотр", "Preview") :
                    UiLanguage.T("Подключение облака", "Cloud connection");
                dialog.Title = "AppShelf — " + caption;
                heading.Text = caption;

                if (mode == CloudMode.Setup)
                {
                    var choices = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1,
                        Margin = new Thickness(0, 0, 0, 3) };
                    body.Children.Add(choices);
                    for (int i = 0; i < 3; i++)
                    {
                        int current = i;
                        string name = CloudProviderName(i);
                        var tab = palette.Button("CloudProvider" + i, name, false);
                        tab.Padding = new Thickness(4, 5, 4, 5); tab.MinHeight = 68;
                        tab.BorderBrush = i == provider ? palette.Accent : palette.Line;
                        tab.BorderThickness = new Thickness(i == provider ? 2 : 1);
                        var face = new StackPanel();
                        face.Children.Add(CloudProviderIcon(i, palette));
                        var label = palette.Label(name, 12, palette.Text);
                        label.TextAlignment = TextAlignment.Center; label.Margin = new Thickness(0, 4, 0, 0);
                        face.Children.Add(label);
                        tab.Content = face;
                        System.Windows.Automation.AutomationProperties.SetItemStatus(tab, i == provider
                            ? UiLanguage.T("Выбрано", "Selected") : "");
                        tab.Click += delegate
                        {
                            if (provider == current) return;
                            if (password != null) password.Clear();
                            password = null; oauth = null; advanced = false; provider = current;
                            report("", false); render();
                            foreach (Button button in ((System.Windows.Controls.Primitives.UniformGrid)body.Children[0]).Children)
                                if (Object.Equals(button.Tag, "CloudProvider" + provider)) { button.Focus(); break; }
                        };
                        choices.Children.Add(tab);
                    }
                    if (provider == MailCloud)
                    {
                        var row = new Grid();
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                        var login = field("CloudLogin", UiLanguage.T("Почта Mail", "Mail email"), users[provider],
                            delegate(string value) { users[provider] = value; });
                        login.Margin = new Thickness(0, 3, 7, 6);
                        var directory = field("CloudFolder", folderLabel(), folders[provider],
                            delegate(string value) { folders[provider] = value; });
                        Grid.SetColumn(directory, 1);
                        row.Children.Add(login); row.Children.Add(directory);
                        body.Children.Add(row);
                    }
                    else if (provider == WebDavCloud)
                    {
                        body.Children.Add(field("CloudFolder", folderLabel(), folders[provider],
                            delegate(string value) { folders[provider] = value; }));
                        body.Children.Add(field("CloudLogin", UiLanguage.T("Имя пользователя", "Username"), users[provider],
                            delegate(string value) { users[provider] = value; }));
                    }
                    authFields(body);
                    if (provider == DiskCloud && (oauth != null || advanced || (saved != null && saved.Provider == "yandex")))
                        body.Children.Add(field("CloudFolder", folderLabel(), folders[provider],
                            delegate(string value) { folders[provider] = value; }));
                    else if (provider == DiskCloud)
                        body.Children.Add(palette.Label(UiLanguage.T("После входа укажите существующую папку на Диске.",
                            "After signing in, enter an existing folder on Disk."), 12, palette.Secondary));

                    bool ready = provider != DiskCloud || oauth != null || advanced || (saved != null && saved.Provider == "yandex");
                    var test = wire(palette.Button("CloudCheck", UiLanguage.T("Проверить подключение", "Check connection"), false),
                        delegate { withDraft(check); });
                    var next = wire(palette.Button("CloudContinue", UiLanguage.T("Продолжить", "Continue"), true),
                        delegate
                        {
                            withDraft(delegate(ReminderSyncSettings draft)
                            {
                                run(delegate
                                {
                                    // Preview is allowed only by Continue. No draft is
                                    // persisted and no cloud object is written yet.
                                    return ReminderStore.WithSyncWriter(delegate(SqliteReminderStore s)
                                    {
                                        if (!stillCurrent(s) || bound != null) throw new IOException("Cloud connection changed.");
                                        return new ReminderSyncClient(s, CloudConnectionStore(draft)).PrepareFirstSync(ReminderSyncBackupPath());
                                    });
                                }, delegate(object value)
                                {
                                    candidate = draft; plan = (ReminderSyncFirstPreview)value;
                                    if (password != null) password.Clear();
                                    password = null; mode = CloudMode.Preview; report("", false); render();
                                }, UiLanguage.T("Не удалось подготовить просмотр: ", "Could not prepare preview: "));
                            });
                        });
                    test.IsEnabled = ready;
                    next.IsEnabled = ready && canMerge;
                    if (!canMerge)
                    {
                        var storage = palette.Label(UiLanguage.T(
                            "Для объединения нужна база SQLite. AppShelf подготавливает её при обычном запуске. Перезапустите приложение; здесь пока можно проверить папку.",
                            "Merging requires the SQLite database. AppShelf prepares it at startup. Restart the app; you can still check the folder here."),
                            12, palette.Secondary);
                        storage.Tag = "CloudStorageUnavailable";
                        body.Children.Add(storage);
                    }
                    footer.Children.Add(test); footer.Children.Add(next);
                }
                else if (mode == CloudMode.Preview)
                {
                    var details = palette.Label(
                        UiLanguage.T("Добавится на ПК: ", "Added locally: ") + plan.LocalAdditions +
                        UiLanguage.T(" · Отправится в облако: ", " · Uploaded: ") + plan.RemoteAdditions +
                        UiLanguage.T("\nСовпадает: ", "\nMatching: ") + plan.Matching +
                        UiLanguage.T(" · Удалений в облаке: ", " · Remote deletions: ") + plan.RemoteDeletions +
                        UiLanguage.T(" · Конфликтов: ", " · Conflicts: ") + plan.Conflicts.Count + "." +
                        UiLanguage.T("\nПроверенная копия базы создана.", "\nA verified database backup was created.") +
                        (plan.RemoteOccurrences != 0 ? UiLanguage.T("\nБудут учтены переносы, пропуски и отметки о выполнении.",
                            "\nMoves, skips and completions will be included.") : ""), 14, palette.Text);
                    details.Tag = "CloudPreview";
                    body.Children.Add(palette.Card(details));
                    body.Children.Add(palette.Label(plan.CanProceed ? UiLanguage.T(
                        "Изменения начнутся только после подтверждения. Дневник подключается отдельно.",
                        "Nothing syncs until you confirm. Connect the journal separately.") : UiLanguage.T(
                        "Объединение заблокировано. Проверьте конфликтующие записи вручную.",
                        "Merge is blocked. Review the conflicting records manually."), 12,
                        plan.CanProceed ? palette.Secondary : palette.Wrong));
                    var confirm = wire(palette.Button("CloudConfirm", UiLanguage.T("Подключить и объединить", "Connect and merge"), true),
                        delegate
                        {
                            ReminderSyncSettings draft = candidate;
                            var prepared = plan;
                            run(delegate
                            {
                                // Save only after explicit confirmation. SQLite still
                                // rechecks the preview. Restore the previous profile
                                // on failure instead of silently keeping the draft.
                                string warning = null;
                                string space = ReminderStore.WithSyncWriter(delegate(SqliteReminderStore s)
                                {
                                    if (!stillCurrent(s) || bound != null) throw new IOException("Cloud connection changed.");
                                    if (File.Exists(ReminderSyncSettings.FilePath) &&
                                        (persisted == null || !persisted.IsConfigured))
                                        throw new IOException("Existing cloud settings cannot be safely replaced.");
                                    var client = new ReminderSyncClient(s, CloudConnectionStore(draft));
                                    draft.Save();
                                    try { client.ConfirmFirstSync(prepared); }
                                    catch
                                    {
                                        if (!s.HasSyncBinding())
                                        {
                                            if (persisted != null && persisted.IsConfigured) persisted.Save();
                                            else ReminderSyncSettings.RemoveSettingsFile();
                                        }
                                        throw;
                                    }
                                    string identity = s.ReadSyncBinding();
                                    try
                                    {
                                        ReminderSyncHealth.Begin(ReminderSyncTrigger.First);
                                        var pass = client.Synchronize();
                                        ReminderSyncHealth.Record(pass, null);
                                        if (pass.ConflictCount > 0) warning = ReminderSyncConflictSummary(pass);
                                    }
                                    catch (Exception ex)
                                    {
                                        ReminderSyncHealth.Record(null, ex); warning = SafeReminderSyncError(ex);
                                    }
                                    return identity;
                                });
                                return Tuple.Create(space, warning);
                            }, delegate(object value)
                            {
                                var result = (Tuple<string, string>)value;
                                bound = result.Item1; persisted = saved = draft;
                                switchMode(CloudMode.Manage);
                                ReloadRemindersAfterCloudSync();
                                report(result.Item2 == null ? UiLanguage.T("Облако подключено. Резервная копия сохранена.",
                                    "Cloud connected. The backup was saved.") :
                                    UiLanguage.T("Облако подключено, обмен не завершён: ", "Connected, sync incomplete: ") + result.Item2,
                                    result.Item2 != null);
                            }, UiLanguage.T("Объединение не выполнено: ", "Merge failed: "));
                        });
                    confirm.IsEnabled = plan.CanProceed;
                    footer.Children.Add(wire(palette.Button("CloudBack", UiLanguage.T("Назад", "Back"), false),
                        delegate { switchMode(CloudMode.Setup); }));
                    footer.Children.Add(confirm);
                }
                else if (mode == CloudMode.Manage)
                {
                    if (saved != null)
                    {
                        var account = new StackPanel();
                        var title = palette.Label(CloudProviderName(provider), 15, palette.Text);
                        title.FontWeight = FontWeights.SemiBold;
                        var iconAndLabel = new StackPanel { Orientation = Orientation.Horizontal };
                        var icon = CloudProviderIcon(provider, palette);
                        icon.Margin = new Thickness(0, 0, 9, 0);
                        iconAndLabel.Children.Add(icon); iconAndLabel.Children.Add(title);
                        account.Children.Add(iconAndLabel);
                        var name = palette.Label(provider == DiskCloud ?
                            (saved.YandexAccessExpiresUtc > 0 ? UiLanguage.T("Аккаунт Яндекса · вход через браузер", "Yandex account · browser sign-in") :
                                UiLanguage.T("Аккаунт Яндекса · прежний вход", "Yandex account · legacy sign-in")) :
                            saved.Username, 13, palette.Text);
                        name.Tag = "CloudAccountName"; account.Children.Add(name);
                        string state = saved.YandexAccessExpiresUtc > 0 && saved.YandexAccessExpiresUtc <= DateTime.UtcNow.Ticks
                            ? UiLanguage.T("Срок входа истёк. Войдите снова в настройках подключения.",
                                "Sign-in expired. Sign in again in connection settings.")
                            : UiLanguage.T("Подключено · доступ можно проверить отдельно", "Connected · access can be checked separately");
                        account.Children.Add(palette.Label(state, 12, palette.Secondary));
                        body.Children.Add(palette.Card(account));

                        var path = new DockPanel();
                        var edit = wire(palette.Button("CloudEditFolder", UiLanguage.T("Изменить", "Change"), false),
                            delegate { switchMode(CloudMode.Folder); });
                        DockPanel.SetDock(edit, Dock.Right); path.Children.Add(edit);
                        var current = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
                        current.Children.Add(palette.Label(UiLanguage.T("Папка", "Folder"), 12, palette.Secondary));
                        string displayFolder = CloudFolderDisplay(provider, saved);
                        if (provider == WebDavCloud)
                        {
                            Uri parsed;
                            displayFolder = Uri.TryCreate(displayFolder, UriKind.Absolute, out parsed) && parsed.Scheme == "https"
                                && parsed.UserInfo.Length == 0
                                ? parsed.GetLeftPart(UriPartial.Path) : UiLanguage.T("Адрес скрыт", "Address hidden");
                        }
                        var pathText = palette.Label(displayFolder, 13, palette.Text);
                        pathText.Tag = "CloudSavedFolder"; current.Children.Add(pathText);
                        path.Children.Add(current);
                        body.Children.Add(palette.Card(path));
                        var settings = wire(palette.Button("CloudEditCredentials", UiLanguage.T("Настройки подключения", "Connection settings"), false, true),
                            delegate { switchMode(CloudMode.Credentials); });
                        settings.HorizontalAlignment = HorizontalAlignment.Left;
                        body.Children.Add(settings);
                        var test = wire(palette.Button("CloudCheck", UiLanguage.T("Проверить подключение", "Check connection"), false),
                            delegate { check(saved); });
                        test.HorizontalAlignment = HorizontalAlignment.Left;
                        body.Children.Add(test);
                    }
                    else body.Children.Add(palette.Label(UiLanguage.T("Облако привязано, но сохранённые данные для входа недоступны.",
                        "A cloud is bound, but saved credentials are unavailable."), 13, palette.Wrong));
                    var disconnect = wire(palette.Button("CloudDisconnect", UiLanguage.T("Отключить облако", "Disconnect cloud"), false),
                        delegate
                        {
                            if (!ConfirmReminderAction(dialog, UiLanguage.T(
                                "Остановить обмен напоминаниями и дневником и удалить сохранённый вход? Записи на ПК и в облаке останутся.",
                                "Stop reminder and journal sync and forget the saved sign-in? Local and cloud entries will remain."),
                                UiLanguage.T("Отключить", "Disconnect"))) return;
                            run(delegate
                            {
                                return ReminderStore.WithSyncWriter(delegate(SqliteReminderStore s)
                                {
                                    if (!stillCurrent(s)) throw new IOException("Cloud connection changed.");
                                    return s.DisconnectSync(bound, delegate
                                    {
                                        ReminderSyncHealth.ResetConnection();
                                        ReminderSyncSettings.RemoveSettingsFile();
                                    });
                                });
                            }, delegate(object value)
                            {
                                if (!(bool)value)
                                {
                                    report(UiLanguage.T("Сначала отправьте накопленные изменения.", "Sync pending changes first."), true);
                                    return;
                                }
                                persisted = saved = null; bound = null;
                                Array.Clear(folders, 0, folders.Length); Array.Clear(users, 0, users.Length);
                                provider = MailCloud; switchMode(CloudMode.Setup);
                                report(UiLanguage.T("Облако отключено. Записи остались на ПК и в облаке.",
                                    "Cloud disconnected. Local and cloud entries were kept."), false);
                            }, UiLanguage.T("Отключение не выполнено: ", "Disconnect failed: "));
                        });
                    disconnect.Foreground = palette.Wrong;
                    footer.Children.Add(disconnect);
                }
                else
                {
                    if (mode == CloudMode.Folder)
                    {
                        body.Children.Add(field("CloudFolder", folderLabel(), folders[provider],
                            delegate(string value) { folders[provider] = value; }));
                        body.Children.Add(palette.Label(UiLanguage.T(
                            "Новая папка должна уже содержать это же облачное пространство. Данные не переносятся. Для другого облака отключите старое и подключите новое.",
                            "The new folder must already contain the same cloud space. Data is not moved. For a different cloud, disconnect and reconnect."), 12, palette.Secondary));
                    }
                    else
                    {
                        body.Children.Add(palette.Label(CloudProviderName(provider) +
                            (provider == DiskCloud ? "" : " · " + saved.Username), 13, palette.Text));
                        authFields(body);
                    }
                    var verify = wire(palette.Button("CloudCheck", UiLanguage.T("Проверить подключение", "Check connection"), false),
                        delegate { withDraft(check); });
                    footer.Children.Add(verify);
                    footer.Children.Add(wire(palette.Button("CloudSave", UiLanguage.T("Сохранить", "Save"), true), delegate
                    {
                        withDraft(delegate(ReminderSyncSettings draft)
                        {
                            bool moved = mode == CloudMode.Folder && draft.FolderUrl != saved.FolderUrl;
                            run(delegate
                            {
                                CheckCloudIdentity(CloudConnectionStore(draft), bound);
                                return ReminderStore.WithSyncWriter<object>(delegate(SqliteReminderStore s)
                                {
                                    if (!stillCurrent(s)) throw new IOException("Cloud connection changed.");
                                    if (moved) ReminderSyncHealth.Pause(true);
                                    if (!SameCloudSettings(draft, saved)) draft.Save();
                                    return null;
                                });
                            }, delegate
                            {
                                persisted = saved = draft; switchMode(CloudMode.Manage);
                                report(moved ? UiLanguage.T("Папка сохранена. Автосинхронизация на паузе. Для дневника подтвердите подключение отдельно.",
                                    "Folder saved. Automatic sync is paused. Confirm the journal connection separately.") :
                                    UiLanguage.T("Настройки сохранены. Обмен не запускался.",
                                        "Settings saved. No sync ran."), false);
                            }, UiLanguage.T("Не удалось сохранить. Проверьте привязку папки: ",
                                "Could not save. Check the folder binding: "));
                        });
                    }));
                    footer.Children.Add(wire(palette.Button("CloudCancelEdit", UiLanguage.T("Отмена", "Cancel"), false),
                        delegate { switchMode(CloudMode.Manage); }));
                }
                body.Children.Add(status);
                var close = wire(palette.Button("CloudClose", UiLanguage.T("Закрыть", "Close"), false),
                    delegate { dialog.Close(); });
                footer.Children.Add(close);
            };
            dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape && !busy) { e.Handled = true; dialog.Close(); }
            };
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (busy && !_remindersShuttingDown) e.Cancel = true;
            };
            dialog.Closed += delegate
            {
                closed = true;
                if (password != null) password.Clear();
                candidate = null; plan = null; oauth = null;
                _reminderSyncWindow = null;
            };
            render();
            dialog.ShowDialog();
        }
    }
}
