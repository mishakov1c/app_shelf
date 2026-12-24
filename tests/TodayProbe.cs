using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AppShelf;

// Compiled into the same isolated WPF test host as the existing editor tests.
public static partial class IndependentAudit
{
    private static readonly DateTime TodayDate = new DateTime(2026, 12, 23);
    public static TimeZoneInfo TestZone = TimeZoneInfo.Local;

    private static void TodayCases()
    {
        Case("REM-001 A-T1 / R-T1 shared Android fixture and dayEnded", TodayProjection);
        Case("REM-001 A-T2 eight action columns and series operations", TodayActions);
        Case("REM-001 A-T3 / R-T2 snooze boundaries and quiet hours", TodayIntervals);
        Case("REM-001 A-T3 / R-T3 exact quiet move and collisions", TodayExactMove);
        Case("REM-001 beta2 move today, tomorrow and later from both entry points", TodayMoveDates);
        Case("REM-001 beta2 move collision, stale and invalid input", TodayMoveConflict);
        Case("REM-001 A-T4 / R-T5 equal deadlines, stale batch and selected day", TodayBatch);
        Case("REM-001 A-T4 / R-T5 past dayEnded batch and no partial skip", TodayPastBatch);
        Case("REM-001 A-T5 / R-T4 24 and 25 exceptions, migration and cursor pruning", TodayCapacity);
        Case("REM-001 A-T6 / R-T6 read-only clock changes and empty state", TodayClock);
        Case("REM-001 empty overdue block 0→1→0 in Today, Week list and Week grid", OverdueBlockVisibility);
        Case("REM-001 A-T6 DST gap, menu, scroll and midnight guards", TodayRefresh);
        Case("REM-001 Q-T5 / R-T6 restore future intent only", TodayRestore);
        Case("REM-001 UI-T1-T6 real WPF Today and popup", TodayImages);
    }

    private static void WithTodayWindow(Action<MainWindow> test, string language = null)
    {
        DateTime previous = Now;
        MainWindow owner = null;
        try
        {
            Now = TodayDate.AddHours(10);
            owner = Open(language ?? UiLanguage.Russian);
            test(owner);
        }
        finally { modal = null; if (owner != null) owner.Close(); Drain(); Now = previous; }
    }

    private static Window OpenToday(MainWindow owner)
    {
        ReminderStore.Save(Live(owner));
        Call(owner, "ShowRemindersWindow"); Drain();
        return (Window)Get(owner, "_remindersWindow");
    }

    private static ReminderItem ExceptionRow(ReminderItem parent, DateTime original, DateTime effective,
        bool expired = false)
    {
        var row = Item(ReminderStore.OccurrenceId(parent, original), !expired, "once", effective);
        row.Title = parent.Title;
        row.ParentId = parent.Id;
        row.OccurrenceRepeat = parent.Repeat;
        row.OriginalDueLocal = ReminderStore.ToValue(original);
        row.Snoozed = row.MovedByUser = true;
        row.TaskCompleted = false;
        if (expired)
        {
            row.TaskSkipped = true;
            row.SkipReason = "dayEnded";
        }
        return row;
    }

    private static List<MainWindow.PlanSlot> OpenTodaySlots(ReminderDocument doc)
    {
        return MainWindow.BuildReminderPlan(doc, Now.Date, null, Now).TodaySlots();
    }

    private static void TodayProjection()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            DateTime day = Now.Date, yesterday = day.AddDays(-1);
            var past = Item("01", false, "once", yesterday.AddHours(18));
            past.TaskCompleted = false; past.TaskSkipped = true; past.SkipReason = "dayEnded";
            var daily = Item("02", true, "daily", day.AddHours(9));
            daily.SyncAnchorLocal = ReminderStore.ToValue(yesterday.AddHours(9));
            var moved = ExceptionRow(daily, yesterday.AddHours(9), yesterday.AddHours(19), true);
            var delivered = Item("03", false, "once", Now);
            delivered.TaskCompleted = false; delivered.OnceDeliveryConsumed = true;
            var disabled = ReminderStore.WithReminderEnabled(Item("04", true, "once", Now), false);
            var terminal = Item("05", false, "once", Now); terminal.TaskCompleted = true;
            var tomorrow = Item("06", true, "once", Now.AddDays(1));
            var noon = Item("11", true, "daily", day.AddHours(12));
            var ordinary = Item(ReminderStore.OccurrenceId(noon, yesterday.AddHours(12)), false, "once", yesterday.AddHours(12));
            ordinary.ParentId = noon.Id; ordinary.OccurrenceRepeat = "daily";
            ordinary.TaskCompleted = false; ordinary.OriginalDueLocal = ordinary.DueLocal;
            doc.Reminders.AddRange(new[] { noon, ordinary, terminal, tomorrow, delivered, daily, moved, past, disabled });
            for (int n = 10; n >= 7; n--)
            {
                var tie = Item(n.ToString("00", CultureInfo.InvariantCulture), true, "once", day.AddHours(11));
                tie.Title = ((char)('A' + 10 - n)).ToString();
                tie.Favorite = n == 10;
                doc.Reminders.Add(tie);
            }
            Assert(doc.Reminders.All(ReminderStore.IsValid), "Invalid shared fixture");
            var slots = OpenTodaySlots(doc);
            Assert(String.Join(",", slots.Select(x => x.SeriesId)) == "01,02,02,03,07,08,09,10,11" &&
                String.Join(",", slots.Select(x => x.Due.ToString("dd-HH:mm", CultureInfo.InvariantCulture))) ==
                    "22-18:00,22-19:00,23-09:00,23-10:00,23-11:00,23-11:00,23-11:00,23-11:00,23-12:00" &&
                slots.Count(x => x.IsLateAt(Now)) == 4 && slots.Count(x => !x.IsLateAt(Now)) == 5,
                "Projection differs from paired PocketHub 4 + 5 fixture");
            var selected = slots[1];
            Assert(!selected.Skipped && selected.Overdue && selected.Expected.Id == moved.Id &&
                !moved.Active && !moved.PendingAlert && ReminderSlotAction.Project(moved, daily, yesterday.AddHours(9)) == null,
                "Projection rearmed or exported a technical dayEnded marker");
            Assert((bool)Call(owner, "ApplyReminderTaskActionsCore", new[] { selected.Expected },
                "complete", DateTime.MinValue, true, selected, false) &&
                !(bool)Call(owner, "ApplyReminderTaskActionsCore", new[] { selected.Expected },
                    "complete", DateTime.MinValue, true, selected, false), "Completion or replay guard failed");
            Assert(moved.TaskCompleted == true && !moved.Active && !moved.PendingAlert &&
                !OpenTodaySlots(doc).Any(x => x.Expected.Id == moved.Id) &&
                daily.DueLocal == ReminderStore.ToValue(day.AddHours(9)), "Wrong child or parent was closed");
            Call(owner, "CheckDueReminders"); Drain();
            var visible = (HashSet<string>)Get(owner, "_openReminderAlertIds");
            var pending = (List<string>)Get(owner, "_pendingReminderIds");
            Assert(!pending.Any() && visible.SetEquals(new[] { ReminderStore.OccurrenceId(daily, day.AddHours(9)) }) &&
                !past.PendingAlert && !moved.PendingAlert && !delivered.PendingAlert,
                "An old technical marker or delivered row replayed");
        });
    }

    private static void TodayActions()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var day = Now.Date;
            var root = Item("repeat", true, "daily", day.AddHours(15));
            root.SyncAnchorLocal = ReminderStore.ToValue(day.AddDays(-3).AddHours(15));
            var moved = ExceptionRow(root, day.AddDays(-1).AddHours(15), day.AddHours(17));
            var late = ExceptionRow(root, day.AddDays(-2).AddHours(15), day.AddHours(8));
            var old = ExceptionRow(root, day.AddDays(-3).AddHours(15), day.AddDays(-1).AddHours(8), true);
            var due = Item("repeat-due", true, "daily", Now);
            var once = Item("once", true, "once", Now.AddHours(1));
            var fired = Item("fired", false, "once", Now);
            fired.TaskCompleted = false; fired.OnceDeliveryConsumed = true;
            var past = Item("past", false, "once", Now.AddDays(-1));
            past.TaskSkipped = true; past.SkipReason = "dayEnded"; past.TaskCompleted = false;
            var doc = Live(owner);
            doc.Reminders.AddRange(new[] { once, fired, past, root, due, moved, late, old });
            Window list = OpenToday(owner);
            var slots = OpenTodaySlots(doc);
            Assert(slots.Count == 8 && Controls<CheckBox>(list).Count == 8, "Missing one of the eight action columns");
            foreach (var slot in slots)
            {
                var item = slot.Expected;
                bool series = item.Repeat != "once" || item.ParentId != null;
                string id = item.Repeat == "once" ? item.Id : ReminderStore.OccurrenceId(item, slot.Due);
                var menu = SelectedDayPlanMenu(list, id);
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                Assert(PlanMenuItem(menu, "move-today") == null &&
                    menu.Items.OfType<MenuItem>().Count(x => Convert.ToString(x.Header).StartsWith("Перенести")) == 1 &&
                    Object.Equals(PlanMenuItem(menu, "move").Header, "Перенести…"), "Expected one Move command for " + id);
                foreach (string action in new[] { "complete", "snooze", "move", "skip", "details",
                    series ? "edit-series" : "edit", "disable", "delete" })
                {
                    var entry = PlanMenuItem(menu, action);
                    Assert(entry != null && entry.IsEnabled && entry.Visibility == Visibility.Visible,
                        "Missing " + action + " for " + id);
                }
                Assert(PlanMenuItem(menu, "favorite") == null, "Legacy favorite action is still exposed");
                var bulk = PlanMenuItem(menu, "skip-day");
                Assert((bulk != null && bulk.Visibility == Visibility.Visible) == (item.Id == root.Id || item.Id == late.Id),
                    "Wrong scope for skip through end of day: " + id);
            }
            PlanCommand(list, fired.Title, "complete");
            Assert(fired.TaskCompleted == true && !HasTitle(list, fired.Title), "Delivered one-off not completed");
            Assert(!root.Favorite && !moved.Favorite, "Completing a task unexpectedly altered the legacy favorite flags");
            string before = File.ReadAllText(ReminderStore.FilePath);
            modal = delegate(Window dialog) { Click(Button(dialog, "Отмена")); };
            PlanCommand(list, root.Title, "delete");
            Assert(File.ReadAllText(ReminderStore.FilePath) == before && doc.Reminders.Count == 8,
                "Canceled whole-series removal wrote state");
            modal = delegate(Window dialog)
            {
                Assert(Controls<TextBlock>(dialog).Any(t => t.Text.Contains(root.Title) &&
                    t.Text.Contains("всех устройствах")), "Deletion does not explain scope");
                Click(Button(dialog, "Удалить"));
            };
            PlanCommand(list, root.Title, "delete");
            Assert(doc.Reminders.Count == 4 && !doc.Reminders.Any(x => x.Id == root.Id || x.ParentId == root.Id) &&
                doc.Reminders.Contains(due), "Parent deletion left exceptions or removed unrelated reminders");
        });
    }

    private static void TodayIntervals()
    {
        var d = TodayDate;
        DateTime morning = d.AddHours(9), future = d.AddHours(11), midnight = d.AddDays(1), result;
        var quiet = Item("quiet", true, "hourly", morning);
        quiet.RepeatHours = 1; quiet.QuietHoursEnabled = true; quiet.QuietStartHour = 12; quiet.QuietEndHour = 14;
        Assert(MainWindow.TryReminderSnoozeTime(future, 30, morning, null, future.AddHours(1), out result) &&
            result == future.AddMinutes(30) &&
            !MainWindow.TryReminderSnoozeTime(future, 31, morning, null, future.AddHours(1), out result) &&
            MainWindow.TryReminderSnoozeTime(future, 30, d.AddHours(13).AddMinutes(20).AddSeconds(58), null, null, out result) &&
            result == d.AddHours(13).AddMinutes(50), "Wrong future / overdue baseline or 30 minute guard");
        Assert(MainWindow.TryReminderSnoozeTime(midnight.AddMinutes(-30).AddSeconds(48), 5, morning, null, null, out result) &&
            result == midnight.AddMinutes(-25) &&
            !MainWindow.TryReminderSnoozeTime(midnight.AddMinutes(-29), 5, morning, null, null, out result) &&
            !MainWindow.TryReminderSnoozeTime(midnight.AddMinutes(-30), 30, morning, null, null, out result),
            "Incorrect minute truncation or midnight guard");
        Assert(MainWindow.TryReminderSnoozeTime(future.AddMinutes(45), 30, morning, quiet, d.AddHours(14).AddMinutes(45), out result) &&
            result == d.AddHours(14).AddMinutes(15) &&
            !MainWindow.TryReminderSnoozeTime(future.AddMinutes(45), 30, morning, quiet, d.AddHours(14).AddMinutes(44), out result),
            "Quiet adjustment must precede next-slot guard");
        quiet.QuietStartHour = 22; quiet.QuietEndHour = 9;
        Assert(!MainWindow.TryReminderSnoozeTime(d.AddHours(21).AddMinutes(45), 30, morning, quiet, null, out result),
            "Quiet adjustment crossed midnight");
        var last = d.AddHours(23).AddMinutes(45);
        Assert(MainWindow.ReminderEditorInitialDue(last, null) == midnight.AddMinutes(15) &&
            MainWindow.ReminderEditorInitialDue(last, d) == midnight.AddMinutes(-1) &&
            MainWindow.ReminderEditorInitialDue(last, midnight) == midnight.AddHours(9), "Calendar entry was conflated with Today");
    }

    private static Action<Window> ConfirmCrossingMove(DateTime target, string crossed)
    {
        return delegate(Window dialog)
        {
            if (dialog.Title.EndsWith(UiLanguage.T("Подтверждение", "Confirmation")))
            {
                Assert(Controls<TextBlock>(dialog).Any(t => t.Text.Contains(crossed)), "Crossing warning lost next time");
                Click(Button(dialog, UiLanguage.T("Перенести", "Reschedule")));
            }
            else SetMove(dialog, target);
        };
    }

    private static void TodayExactMove()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var start = Now.AddHours(1);
            var series = Item("quiet-series", true, "hourly", start);
            series.QuietHoursEnabled = true; series.QuietStartHour = 12; series.QuietEndHour = 14;
            series.RepeatHours = 1;
            var doc = Live(owner);
            doc.Reminders.Add(series);
            var list = OpenToday(owner);
            string id = ReminderStore.OccurrenceId(series, start);
            string before = File.ReadAllText(ReminderStore.FilePath);
            int confirmations = 0;
            DateTime exact = Now.Date.AddHours(12).AddMinutes(15);
            bool accept = false;
            modal = delegate(Window dialog)
            {
                if (dialog.Title.EndsWith("Подтверждение"))
                {
                    confirmations++;
                    Assert(Controls<TextBlock>(dialog).Any(t => t.Text.Contains("12:15") &&
                        t.Text.IndexOf("тих", StringComparison.OrdinalIgnoreCase) >= 0),
                        "Quiet warning lost chosen time or reason");
                    Click(Button(dialog, accept ? "Перенести" : "Отмена"));
                }
                else
                {
                    Controls<ReminderTimePicker>(dialog).Single().SetTime(exact.TimeOfDay);
                    Drain(); Click(Button(dialog, "Перенести"));
                }
            };
            PlanCommand(list, series.Title + " · 11:00", "move");
            Assert(confirmations == 1 && File.ReadAllText(ReminderStore.FilePath) == before &&
                doc.Reminders.Count == 1, "Cancel changed the quiet move");
            accept = true;
            PlanCommand(list, series.Title + " · 11:00", "move");
            var child = doc.Reminders.Single(x => x.Id == id);
            Assert(confirmations == 2 && child.Active && child.MovedByUser &&
                child.DueLocal == ReminderStore.ToValue(exact), "Confirmed quiet time was shifted");
            Now = exact;
            Call(owner, "CheckDueReminders"); Drain();
            Assert(((HashSet<string>)Get(owner, "_openReminderAlertIds")).SetEquals(new[] { id }) && !child.Active &&
                series.DueLocal == ReminderStore.ToValue(Now.Date.AddHours(14)), "Exact quiet move did not fire independently");
            var later = OpenTodaySlots(doc).Single(x => x.Due == Now.Date.AddHours(15));
            Assert((bool)Call(owner, "ApplyReminderTaskActionsCore", new[] { later.Expected }, "complete",
                    DateTime.MinValue, true, later, false) &&
                ((HashSet<string>)Get(owner, "_openReminderAlertIds")).SetEquals(new[] { id }) &&
                Get(owner, "_reminderAlertWindow") != null, "Early completion removed another visible alert");
        });
    }

    private static void TodayMoveDates()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            foreach (bool late in new[] { true, false })
                foreach (int offset in new[] { 0, 1, 43 })
                {
                    var item = Item((late ? "late" : "upcoming") + offset, !late, "once", Now.AddHours(late ? -2 : 2));
                    item.TaskCompleted = false;
                    item.OnceDeliveryConsumed = late;
                    doc.Reminders.Add(item);
                }
            var list = OpenToday(owner);
            list.Width = 680; Drain();
            foreach (var item in doc.Reminders.ToArray())
            {
                bool late = item.Id.StartsWith("late");
                int offset = int.Parse(item.Id.Substring(late ? 4 : 8));
                var target = Now.Date.AddDays(offset).AddHours(16).AddMinutes(37);
                string original = item.DueLocal;
                var others = doc.Reminders.Where(x => x != item).Select(x => x.Copy()).ToArray();
                modal = delegate(Window picker)
                {
                    var day = Controls<DatePicker>(picker).Single();
                    Assert(day.SelectedDate == Now.Date && day.IsVisible, "Move did not start on today");
                    if (offset == 1) day.SelectedDate = target.Date;
                    if (offset == 43)
                        ((TextBox)day.Template.FindName("PART_TextBox", day)).Text = target.ToString("d");
                    var time = Controls<ReminderTimePicker>(picker).Single();
                    Controls<TextBox>(time).Single(x => x.Name == "ReminderHours").Text = "16";
                    Controls<TextBox>(time).Single(x => x.Name == "ReminderMinutes").Text = "37";
                    Click(Button(picker, "Перенести"));
                };
                if (late == (offset == 1)) Click(PlanControl<Button>(list, "move-today-button", item.Title));
                else PlanCommand(list, item.Title, "move", "Перенести…");
                Assert(item.DueLocal == ReminderStore.ToValue(target) && item.MovedByUser && item.Active &&
                    item.OriginalDueLocal == original && doc.Reminders.Count == 6 &&
                    others.All(x => x.SameState(doc.Reminders.Single(y => y.Id == x.Id))),
                    "Incorrect move or another slot changed: " + item.Id);
            }
        });
    }

    private static void TodayMoveConflict()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            var first = Now.AddHours(1);
            var series = Item("meeting", true, "hourly", first);
            series.RepeatHours = 1;
            doc.Reminders.Add(series);
            var list = OpenToday(owner);
            string before = File.ReadAllText(ReminderStore.FilePath);
            string task = series.Title + " · 11:00";
            modal = delegate(Window picker)
            {
                var input = Controls<DatePicker>(picker).Single();
                var box = (TextBox)input.Template.FindName("PART_TextBox", input);
                var time = Controls<ReminderTimePicker>(picker).Single();
                time.SetTime(Now.AddMinutes(10).TimeOfDay);
                box.Text = "11:30";
                Click(Button(picker, "Перенести"));
                Assert(picker.IsVisible, "Time-only date accepted");
                box.Text = Now.ToString("d");
                Controls<TextBox>(time).Single(x => x.Name == "ReminderHours").Text = "24";
                Click(Button(picker, "Перенести"));
                Assert(picker.IsVisible, "Invalid time accepted");
                Click(Button(picker, "Отмена"));
            };
            PlanCommand(list, task, "move");
            bool stale = true;
            int warnings = 0;
            modal = delegate(Window dialog)
            {
                if (dialog.Title.EndsWith("Подтверждение"))
                {
                    warnings++;
                    Assert(Controls<TextBlock>(dialog).Any(x => x.Text.Contains("Пересечение") && x.Text.Contains("12:00")),
                        "Missing exact collision warning");
                    if (stale) series.Favorite = true;
                    Click(Button(dialog, "Перенести"));
                }
                else SetMove(dialog, first.AddHours(1));
            };
            PlanCommand(list, task, "move");
            Assert(warnings == 1 && series.Favorite && doc.Reminders.Count == 1 &&
                File.ReadAllText(ReminderStore.FilePath) == before, "Stale confirmation wrote to storage");
            series.Favorite = false;
            stale = false;
            PlanCommand(list, task, "move");
            var id = ReminderStore.OccurrenceId(series, first);
            Assert(warnings == 2 && doc.Reminders.Count == 2 && doc.Reminders.Single(x => x.Id == id).DueLocal ==
                ReminderStore.ToValue(first.AddHours(1)) && OpenTodaySlots(doc).Count(x => x.Due == first.AddHours(1)) == 2 &&
                series.Repeat == "hourly" && series.RepeatHours == 1, "Collision merged slots or changed the schedule");
        });
    }

    private static void TodayBatch()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            var d = Now.Date;
            var series = Item("colliding", true, "daily", d.AddHours(11));
            series.SyncAnchorLocal = ReminderStore.ToValue(d.AddDays(-3).AddHours(11));
            var earlier = ExceptionRow(series, d.AddDays(-3).AddHours(11), d.AddHours(9));
            var selected = ExceptionRow(series, d.AddDays(-2).AddHours(11), d.AddHours(11));
            var later = ExceptionRow(series, d.AddDays(-1).AddHours(11), d.AddHours(12));
            var other = Item("unrelated", true, "daily", d.AddHours(11)); other.Title = series.Title;
            doc.Reminders.AddRange(new[] { series, earlier, later, other, selected });
            var list = OpenToday(owner);
            var slots = OpenTodaySlots(doc);
            Assert(slots.Count == 5 && slots[1].Expected.Id == selected.Id && slots[2].Expected.Id == series.Id,
                "Coincident occurrences lost canonical series/original order");
            var choice = slots[1];
            object[] args = { choice, 30, Now, DateTime.MinValue };
            Assert((bool)Call(owner, "TryPlanSnoozeTarget", args) && (DateTime)args[3] == d.AddHours(11).AddMinutes(30),
                "Equal-time target incorrectly blocked snooze");
            args[1] = 31;
            Assert(!(bool)Call(owner, "TryPlanSnoozeTarget", args), "Moved sibling did not bound snooze");
            var stale = Call(owner, "PrepareSelectedDaySkip", choice, Now);
            Assert(stale != null, "No selected-day batch for collisions");
            var original = later.DueLocal;
            later.DueLocal = ReminderStore.ToValue(d.AddDays(1).AddHours(12));
            Assert(!(bool)Call(owner, "ApplySelectedDaySkip", stale, Now) && !selected.TaskSkipped &&
                !later.TaskSkipped && series.DueLocal == ReminderStore.ToValue(d.AddHours(11)),
                "Stale batch committed a changed set");
            later.DueLocal = original;
            var command = SelectedDayCommand(SelectedDayPlanMenu(list, selected.Id));
            bool confirmed = false;
            modal = delegate(Window dialog)
            {
                Assert(Controls<TextBlock>(dialog).Any(t => t.Text.Contains("23 декабря") &&
                    t.Text.Contains("11:00") && t.Text.EndsWith("3.")), "Missing batch date and count");
                confirmed = true;
                Click(Button(dialog, "Пропустить"));
            };
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(confirmed && selected.TaskSkipped && later.TaskSkipped && !earlier.TaskSkipped &&
                doc.Reminders.Count(x => x.TaskSkipped && x.ParentId == series.Id) == 3 &&
                series.DueLocal == ReminderStore.ToValue(d.AddDays(1).AddHours(11)) &&
                other.DueLocal == ReminderStore.ToValue(d.AddHours(11)) && OpenTodaySlots(doc).Count == 2,
                "Skipped earlier, next-day or unrelated target; or lost an independent coincident slot");
        });
    }

    private static void TodayPastBatch()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            var today = Now.Date.AddHours(11);
            var yesterday = today.AddDays(-1);
            var root = Item("past-batch", true, "daily", today);
            root.SyncAnchorLocal = ReminderStore.ToValue(today.AddDays(-4));
            var earlier = ExceptionRow(root, today.AddDays(-4), yesterday.AddHours(-1), true);
            var first = ExceptionRow(root, today.AddDays(-3), yesterday, true);
            var same = ExceptionRow(root, today.AddDays(-2), yesterday, true);
            var later = ExceptionRow(root, today.AddDays(-1), yesterday.AddHours(1), true);
            doc.Reminders.AddRange(new[] { root, earlier, first, same, later });
            ReminderStore.Save(doc);
            var slot = OpenTodaySlots(doc).Single(x => x.Expected.Id == first.Id);
            var batch = Call(owner, "PrepareSelectedDaySkip", slot, Now);
            Assert(batch != null, "Yesterday's exceptions cannot form a selected-day batch");
            var before = File.ReadAllText(ReminderStore.FilePath);
            later.SkipReason = "manual";
            Assert(!(bool)Call(owner, "ApplySelectedDaySkip", batch, Now) &&
                first.SkipReason == "dayEnded" && same.SkipReason == "dayEnded" &&
                File.ReadAllText(ReminderStore.FilePath) == before, "A reduced batch was partially committed");
            later.SkipReason = "dayEnded";
            batch = Call(owner, "PrepareSelectedDaySkip", slot, Now);
            Assert((bool)Call(owner, "ApplySelectedDaySkip", batch, Now) && first.SkipReason == "manual" &&
                same.SkipReason == "manual" && later.SkipReason == "manual" && earlier.SkipReason == "dayEnded" &&
                OpenTodaySlots(doc).Select(x => x.Expected.Id).SequenceEqual(new[] { earlier.Id, root.Id }) &&
                root.DueLocal == ReminderStore.ToValue(today), "Yesterday's batch consumed today or missed a coincident target");
        });
    }

    private static void TodayCapacity()
    {
        var monday = new DateTime(2032, 4, 12, 11, 0, 0);
        var series = Item("capacity", true, "daily", monday);
        var peer = new ReminderDocument();
        var remote = series.Copy(); peer.Reminders.Add(remote);
        for (int i = 1; i <= 25; ++i)
        {
            var original = monday.AddDays(i);
            ReminderItem changed;
            var moved = MainWindow.DetachFutureSlot(series, original, "reschedule", original.AddHours(3), out changed);
            Assert(moved != null && changed.ExcludedSlots.Length == i &&
                changed.DueLocal == ReminderStore.ToValue(monday), "Local future slot " + i + " lost");
            moved.MovedByUser = true;
            series = changed;
            var wire = ReminderSlotAction.Project(moved, series, original);
            var action = ReminderSlotAction.Decode(new ReminderSyncEnvelope { RecordId = moved.Id, Payload = wire.Encode() });
            Assert(action != null && action.Install(peer, remote, null) &&
                action.Install(peer, remote, peer.Reminders.Single(x => x.Id == moved.Id)) &&
                remote.ExcludedSlots.SequenceEqual(series.ExcludedSlots) && peer.Reminders.Count == i + 1,
                "Incoming future slot " + i + " was dropped or duplicated");
        }
        ReminderStore.Save(peer);
        string db = Path.Combine(Artifacts, "today-25.sqlite");
        SqliteReminderStore.CreateFromJson(ReminderStore.FilePath, db);
        string warning; bool writable;
        var migrated = new SqliteReminderStore(db).Load(out warning, out writable);
        Assert(writable && warning == null && migrated.Reminders.Count == 26 &&
            migrated.Reminders.Single(x => x.Id == series.Id).ExcludedSlots.SequenceEqual(series.ExcludedSlots),
            "SQLite migration truncated the 25th exception");
        var next = ReminderStore.AfterOccurrence(series, monday);
        Assert(next.ExcludedSlots == null && next.DueLocal == ReminderStore.ToValue(monday.AddDays(26)),
            "Cursor pruning replayed detached slots or skipped a live slot");
        var untouched = Item("thursday", true, "daily", monday);
        ReminderItem after;
        var shifted = MainWindow.DetachFutureSlot(untouched, monday.AddDays(3), "reschedule",
            monday.AddDays(4).AddHours(3), out after);
        var doc = new ReminderDocument(); doc.Reminders.AddRange(new[] { after, shifted });
        var week = MainWindow.BuildReminderPlan(doc, monday.Date, monday.Date, monday);
        Assert(week.Days[3].Slots.Count == 0 && week.Days[4].Slots.Select(x => x.Due.Hour).SequenceEqual(new[] { 11, 14 }) &&
            after.DueLocal == untouched.DueLocal, "Thursday move consumed the independent Friday plan");
    }

    private static void TodayClock()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            var item = Item("clock", true, "once", Now.AddMinutes(1));
            var next = Item("next", true, "once", Now.AddDays(1)); next.Favorite = true;
            doc.Reminders.AddRange(new[] { item, next });
            var list = OpenToday(owner);
            string before = File.ReadAllText(ReminderStore.FilePath);
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(owner, false);
            Now = Now.AddMinutes(1);
            Call(owner, "ProcessReminderTick"); Drain();
            Assert(AutomationProperties.GetName(PlanControl<Button>(list, "overdue")).EndsWith("1") && HasTitle(list, item.Title),
                "Tick with writes disabled lost due-now state");
            Now = Now.Date.AddDays(1);
            Call(owner, "ProcessReminderTick"); Drain();
            Assert(HasTitle(list, next.Title) && HasTitle(list, item.Title) &&
                PlanControl<TextBlock>(list, "today-count").Text.Contains("2"), "Midnight did not reproject read-only Today");
            Now = TodayDate.AddHours(10);
            Call(owner, "ProcessReminderTick"); Drain();
            Assert(!HasTitle(list, next.Title) && AutomationProperties.GetName(PlanControl<Button>(list, "upcoming")).EndsWith("1") &&
                File.ReadAllText(ReminderStore.FilePath) == before, "Clock reversal required a write or left stale rows");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(owner, true);
            Call(owner, "UpdateReminderList"); Drain();
            Mark(PlanControl<CheckBox>(list, "check", item.Title));
            Assert(HasTitle(list, "На сегодня дел нет") && Controls<CheckBox>(list).Count == 0 &&
                next.Active && next.Favorite, "Favorite for tomorrow hid empty state");
            next.Favorite = false;
            Call(owner, "UpdateReminderList"); Drain();
            Assert(HasTitle(list, "На сегодня дел нет"), "Empty state depends on favorites");
        });
    }

    private static void OverdueBlockVisibility()
    {
        foreach (string mode in new[] { "today", "week-list", "week-grid" })
        {
            string currentMode = mode;
            WithTodayWindow(delegate(MainWindow owner)
            {
                var doc = Live(owner);
                var due = Item("overdue-transition", true, "once", Now.AddMinutes(1));
                due.Title = "Проверить просрочку";
                var later = Item("future-keep", true, "once", Now.AddHours(2));
                later.Title = "Купить молоко";
                doc.Reminders.AddRange(new[] { due, later });
                var list = OpenToday(owner);
                typeof(MainWindow).GetField("_reminderListDark", Private).SetValue(owner, true);
                Click(Button(list, "Сегодня"));
                list.Width = 1024; list.Height = 700;
                if (currentMode != "today")
                {
                    Click(Button(list, "Неделя"));
                    if (currentMode == "week-grid") Click(PlanControl<Button>(list, "mode-grid"));
                }
                Drain(); list.UpdateLayout();
                Func<List<Button>> overdueHeaders = () => Controls<Button>(list).FindAll(x =>
                    AutomationProperties.GetAutomationId(x) == "plan-overdue");
                Action<int,int> verify = delegate(int overdue, int total)
                {
                    var headings = overdueHeaders();
                    Assert(headings.Count == (overdue == 0 ? 0 : 1),
                        currentMode + ": empty or duplicated overdue block, count " + overdue);
                    Assert(!Controls<TextBlock>(list).Any(x => x.Text == "Просроченные") || overdue == 1,
                        currentMode + ": lingering empty overdue label");
                    if (overdue != 0)
                        Assert(headings.Single().IsVisible && AutomationProperties.GetName(headings.Single()) == "Просроченные · 1",
                            currentMode + ": due-now overdue count/visibility incorrect");
                    Assert(Controls<CheckBox>(list).Count == total &&
                        HasTitle(list, later.Title) && !HasTitle(list, "На сегодня дел нет"),
                        currentMode + ": block visibility hid remaining open work or exposed false empty state");
                    if (currentMode == "today")
                    {
                        Assert(PlanControl<TextBlock>(list,"today-count").Text.EndsWith(total.ToString()) &&
                            AutomationProperties.GetName(PlanControl<Button>(list,"upcoming")).EndsWith((total-overdue).ToString()),
                            "Today total or upcoming count changed with the block");
                    }
                    else
                    {
                        var day = PlanControl<Button>(list,"day-20261223");
                        Assert(AutomationProperties.GetName(day).Contains(" · " + (total-overdue) + " · Сегодня"),
                            currentMode + ": day count incorrectly includes the overdue item");
                    }
                };
                string path = Environment.GetEnvironmentVariable("APPSHELF_TODAY_IMAGES") ?? Artifacts;
                Directory.CreateDirectory(path);
                Action<string> capture = delegate(string transition)
                {
                    var content = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                    Picture(content, list.Background, path, "overdue-" + currentMode + "-" + transition);
                };
                verify(0, 2);
                string unchanged = File.ReadAllText(ReminderStore.FilePath);
                capture("before");
                typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(owner, false);
                Now = Now.AddMinutes(1);
                Call(owner, "ProcessReminderTick"); Drain();
                verify(1, 2);
                Assert(File.ReadAllText(ReminderStore.FilePath) == unchanged,
                    currentMode + ": merely becoming overdue required a write");
                capture("due");
                typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(owner, true);
                Call(owner, "UpdateReminderList"); Drain();
                Mark(PlanControl<CheckBox>(list, "check", due.Title));
                verify(0, 1);
                Assert(due.TaskCompleted == true && later.Active && !ReminderStore.IsTaskClosed(later),
                    currentMode + ": completion of the last overdue item altered the future item");
                capture("after");
                foreach (string suffix in new[] { "before", "due", "after" })
                    Assert(new FileInfo(Path.Combine(path, "overdue-" + currentMode + "-" + suffix + ".png")).Length > 1024,
                        "Missing real WPF transition screenshot " + currentMode + " " + suffix);
            });
        }
    }

    private static void TodayRefresh()
    {
        // Freeze only the zone input to the WPF host. No runner clock settings are changed.
        var gap = new DateTime(2026, 3, 8, 1, 50, 0);
        DateTime target;
        try
        {
            TestZone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
            Assert(!MainWindow.TryReminderSnoozeTime(gap, 15, gap, null, null, out target),
                "Snooze created a nonexistent local time in the DST gap");
            TestZone = TimeZoneInfo.Utc;
            Assert(MainWindow.TryReminderSnoozeTime(gap, 15, gap, null, null, out target) &&
                target == gap.AddMinutes(15), "Snooze reused the previous zone");
        }
        finally { TestZone = TimeZoneInfo.Local; }

        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            for (int n = 0; n < 24; n++)
                doc.Reminders.Add(Item("scroll-" + n, true, "once", Now.AddHours(1).AddMinutes(n)));
            var last = doc.Reminders.Last();
            Window list = OpenToday(owner);
            list.Height = list.MinHeight; Drain();
            var menu = OpenPlanMenu(list, last.Title);
            var scroll = (ScrollViewer)Get(owner, "_reminderScroll");
            Assert(scroll.VerticalOffset > 0 && menu.IsOpen, "Last slot did not scroll into view");
            Now = Now.AddMinutes(1);
            Call(owner, "ProcessReminderTick"); Drain();
            var more = PlanControl<Button>(list, "more", last.Title);
            var rect = more.TransformToAncestor(scroll).TransformBounds(new Rect(more.RenderSize));
            Assert(!menu.IsOpen && scroll.VerticalOffset > 0 && rect.Top >= -1 && rect.Bottom <= scroll.ActualHeight + 1,
                "A stale popup survived a tick or the selected slot scrolled away");
            if (list.IsActive)
                Assert(more.IsKeyboardFocusWithin || Object.ReferenceEquals(System.Windows.Input.FocusManager.GetFocusedElement(list), more),
                    "Open-menu tick lost focus on the stable occurrence");
            else Console.WriteLine("Keyboard focus check unavailable on inactive Windows desktop");

            // Exercise only the projection here, without delivering 24 overdue alerts.
            Now = TodayDate.AddHours(23).AddMinutes(31);
            Call(owner, "UpdateReminderList"); Drain();
            var late = SelectedDayPlanMenu(list, last.Id);
            Assert(PlanMenuItem(late, "snooze") == null && PlanMenuItem(late, "move-today") == null &&
                PlanMenuItem(late, "move") != null, "At 23:31 only exact moves should remain");
            Now = TodayDate.AddHours(23).AddMinutes(59);
            Call(owner, "UpdateReminderList"); Drain();
            late = SelectedDayPlanMenu(list, last.Id);
            Assert(PlanMenuItem(late, "move-today") == null && PlanMenuItem(late, "move") != null,
                "Unified move unavailable in the last minute");
            modal = delegate(Window picker)
            {
                Assert(Controls<DatePicker>(picker).Single().SelectedDate == Now.Date, "Silent midnight rollover");
                Click(Button(picker, "Перенести"));
                Assert(picker.IsVisible, "Accepted elapsed last minute");
                SetMove(picker, Now.Date.AddDays(1).AddMinutes(7));
            };
            Click(PlanControl<Button>(list, "move-today-button", last.Title));
            Assert(last.DueLocal == ReminderStore.ToValue(Now.Date.AddDays(1).AddMinutes(7)), "Midnight move failed");
        });
    }

    private static void TodayRestore()
    {
        DateTime now = TodayDate.AddHours(10);
        var root = Item("restore", true, "daily", now.AddHours(-1));
        root.SyncAnchorLocal = ReminderStore.ToValue(now.AddDays(-4).AddHours(-1));
        var moved = ExceptionRow(root, now.AddDays(-4).AddHours(-1), now.AddHours(3));
        var postponed = ExceptionRow(root, now.AddDays(-3).AddHours(-1), now.AddHours(5));
        postponed.MovedByUser = false;
        var ended = ExceptionRow(root, now.AddDays(-2).AddHours(-1), now.AddDays(-1), true);
        var terminal = ExceptionRow(root, now.AddDays(-1).AddHours(-1), now.AddHours(6));
        terminal.TaskCompleted = true; terminal.Active = false;
        var pending = new ReminderDocument();
        var disabled = ReminderStore.WithReminderEnabled(root, false);
        pending.Reminders.AddRange(new[] { disabled, moved, postponed, ended, terminal });
        ReminderStore.ApplySeriesIntent(pending, root, disabled, now);
        Assert(!pending.Reminders.Any(x => x.Active || x.PendingAlert) &&
            MainWindow.BuildReminderPlan(pending, now.Date, null, now).TodaySlots().Count == 0 &&
            pending.Reminders.All(ReminderStore.IsValid), "Disabled child scheduled or visible");
        var active = ReminderStore.WithReminderEnabled(disabled, true);
        pending.Reminders[0] = active;
        ReminderStore.ApplySeriesIntent(pending, disabled, active, now);
        Assert(active.DueLocal == ReminderStore.ToValue(now.AddDays(1).AddHours(-1)) &&
            pending.Reminders[1].Active && pending.Reminders[2].Active && !pending.Reminders[3].Active &&
            pending.Reminders[4].SameState(terminal) && pending.Reminders.All(ReminderStore.IsValid) &&
            MainWindow.BuildReminderPlan(pending, now.Date, null, now).TodaySlots().Select(x => x.Expected.Id)
                .SequenceEqual(new[] { moved.Id, postponed.Id }), "Restore revived expired or lost future explicit actions");

        WithTodayWindow(delegate(MainWindow owner)
        {
            DateTime elapsed = Now.Date.AddHours(9);
            var doc = Live(owner);
            var daily = Item("off-yesterday", true, "daily", elapsed.AddDays(-1));
            doc.Reminders.Add(daily);
            ReminderStore.Save(doc);
            Now = elapsed.AddDays(-1).AddHours(-1);
            Call(owner, "ChangeReminderEnabled", daily.Copy(), false);
            Assert(!daily.Active && daily.ExplicitlyActive == false && doc.Reminders.Count == 1,
                "Disabling before the first deadline changed the occurrence set");
            Now = elapsed.AddHours(1);
            var stale = daily.Copy();
            Call(owner, "ChangeReminderEnabled", stale, true);
            Call(owner, "ChangeReminderEnabled", stale, true);
            Call(owner, "CheckDueReminders"); Drain();
            string warning; bool safe;
            var saved = ReminderStore.Load(out warning, out safe);
            string id = ReminderStore.OccurrenceId(daily, elapsed);
            var skip = doc.Reminders.Single(x => x.ParentId == daily.Id);
            var action = ReminderSlotAction.Project(skip, daily, elapsed);
            Assert(safe && warning == null && saved.Reminders.Count == 2 && doc.Reminders.Count == 2 &&
                saved.Reminders.Single(x => x.Id == id).SameState(skip) &&
                daily.Active && daily.DueLocal == ReminderStore.ToValue(elapsed.AddDays(1)) &&
                daily.SyncAnchorLocal == ReminderStore.ToValue(elapsed.AddDays(-1)) &&
                skip.Id == id && skip.TaskSkipped && skip.SkipReason == "manual" && !skip.PendingAlert &&
                skip.OriginalDueLocal == ReminderStore.ToValue(elapsed) && action != null &&
                action.State == "skipped" && action.Id == id && action.Original == skip.OriginalDueLocal &&
                OpenTodaySlots(doc).Count == 0 && Get(owner, "_reminderAlertWindow") == null,
                "Reactivation must export one skipped elapsed slot for Android without materializing old days");
        });
    }

    private static void MoveImage(Window list, string task, string path, string name, bool shortcut)
    {
        modal = delegate(Window picker)
        {
            Assert(Controls<DatePicker>(picker).Single().SelectedDate == Now.Date &&
                Controls<ReminderTimePicker>(picker).Single().IsVisible, "Missing inline schedule");
            picker.UpdateLayout();
            var content = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)picker.Content);
            Picture(content, picker.Background, path, name);
            if (shortcut)
            {
                picker.Width = 340; Drain(); picker.UpdateLayout();
                Picture(content, picker.Background, path, name + "-narrow");
            }
            Click(Button(picker, UiLanguage.T("Отмена", "Cancel")));
        };
        if (shortcut) Click(PlanControl<Button>(list, "move-today-button", task));
        else PlanCommand(list, task, "move", UiLanguage.T("Перенести…", "Move…"));
    }

    private static void TodayImages()
    {
        var thread = System.Threading.Thread.CurrentThread;
        CultureInfo previous = thread.CurrentCulture;
        try
        {
            thread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            WithTodayWindow(delegate(MainWindow owner)
            {
                var daily = Item("exercise", true, "daily", Now.Date.AddHours(15));
                daily.Title = "Exercise";
                Live(owner).Reminders.Add(daily);
                var list = OpenToday(owner);
                string path = Environment.GetEnvironmentVariable("APPSHELF_TODAY_IMAGES") ?? Artifacts;
                Directory.CreateDirectory(path);
                var menu = OpenPlanMenu(list, daily.Title);
                try { PictureReminderPopup(list, menu, path, "today-en-menu"); }
                finally { menu.IsOpen = false; Drain(); }
                MoveImage(list, daily.Title, path, "today-en-move", false);
            }, UiLanguage.English);
            thread.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            TodayRussianImages();
        }
        finally { thread.CurrentCulture = previous; }
    }

    private static void TodayRussianImages()
    {
        WithTodayWindow(delegate(MainWindow owner)
        {
            var doc = Live(owner);
            var d = Now.Date;
            var call = Item("phone", false, "once", d.AddDays(-1).AddHours(17));
            call.TaskCompleted = false; call.TaskSkipped = true; call.SkipReason = "dayEnded"; call.Title = "Позвонить в сервис";
            var book = Item("book", false, "once", d.AddHours(8)); book.TaskCompleted = false; book.Title = "Книга 10 мин";
            var daily = Item("exercise", true, "daily", d.AddHours(15)); daily.Title = "Зарядка";
            var tea = Item("tea", true, "once", d.AddHours(15).AddMinutes(30)); tea.Title = "Чай";
            tea.Snoozed = true; tea.OriginalDueLocal = ReminderStore.ToValue(d.AddHours(12));
            var milk = Item("milk", true, "once", d.AddHours(18)); milk.Title = "Купить молоко";
            var moved = Item("second-book", true, "once", d.AddHours(19)); moved.Title = book.Title;
            moved.Snoozed = moved.MovedByUser = true;
            moved.OriginalDueLocal = ReminderStore.ToValue(d.AddDays(-1).AddHours(18));
            doc.Reminders.AddRange(new[] { moved, call, daily, milk, tea, book });
            var list = OpenToday(owner);
            var theme = typeof(MainWindow).GetField("_reminderListDark", Private);
            theme.SetValue(owner, true);
            Click(Button(list, "Сегодня"));
            list.Width = 680; list.Height = 530; Drain(); list.UpdateLayout();
            Assert(Controls<CheckBox>(list).Count == 6 && PlanControl<TextBlock>(list, "today-count").Text.Contains("6") &&
                AutomationProperties.GetName(PlanControl<Button>(list, "overdue")) == "Просроченные · 2" &&
                AutomationProperties.GetName(PlanControl<Button>(list, "upcoming")) == "Предстоящие · 4",
                "Today WPF headings do not match rows");
            string path = Environment.GetEnvironmentVariable("APPSHELF_TODAY_IMAGES") ?? Artifacts;
            Directory.CreateDirectory(path);
            var content = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
            string dark = list.Background.ToString();
            Picture(content, list.Background, path, "today-plan");
            var menu = OpenPlanMenu(list, daily.Title);
            try { PictureReminderPopup(list, menu, path, "today-menu"); }
            finally { menu.IsOpen = false; Drain(); }
            MoveImage(list, daily.Title, path, "today-move", true);
            list.Width = list.MinWidth; list.Height = list.MinHeight; Drain(); list.UpdateLayout();
            CheckPlanShortcuts(list, daily.Title, true);
            Picture(content, list.Background, path, "today-narrow");
            theme.SetValue(owner, false);
            list.Width = 680; list.Height = 530;
            Click(Button(list, "Сегодня")); list.UpdateLayout();
            Assert(list.Background.ToString() != dark && Controls<CheckBox>(list).Count == 6,
                "Light palette did not apply or changed the visible targets");
            Picture(content, list.Background, path, "today-light");
            menu = OpenPlanMenu(list, daily.Title);
            try { PictureReminderPopup(list, menu, path, "today-light-menu"); }
            finally { menu.IsOpen = false; Drain(); }
            MoveImage(list, daily.Title, path, "today-light-move", false);
            foreach (string name in new[] { "today-plan", "today-menu", "today-narrow", "today-light", "today-light-menu",
                "today-move", "today-move-narrow", "today-light-move", "today-en-menu", "today-en-move" })
                Assert(new FileInfo(Path.Combine(path, name + ".png")).Length > 1024, "Missing WPF screenshot: " + name);
        });
    }
}
