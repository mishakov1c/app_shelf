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

// Actual WPF controls from the same isolated audit harness and frozen clock.
// Only its test copy instruments the delivery sound call; no new product hook.
public static partial class IndependentAudit
{
    public static int AlertSignals;

    private static Border AlertCard(Window alert, string id)
    {
        return Controls<Border>(alert).Single(x => Object.Equals(x.Tag, id) &&
            AutomationProperties.GetAutomationId(x) == "reminder-alert-occurrence");
    }

    private static string AlertDeadline(Border card)
    {
        return Controls<TextBlock>(card).Single(x =>
            AutomationProperties.GetAutomationId(x) == "reminder-alert-deadline").Text;
    }

    private static void AlertNames(Border card, string title)
    {
        Assert(Controls<TextBlock>(card).Any(x => x.Text == title), "Alert title was not refreshed");
        var tips = Controls<Button>(card).Select(x => x.ToolTip as string)
            .Where(x => x != null && x.StartsWith("Отложить только «", StringComparison.Ordinal)).ToArray();
        Assert(tips.Length > 0 && tips.All(x => x.StartsWith("Отложить только «" + title + "»", StringComparison.Ordinal)),
            "Quick snooze tooltip disagrees with current reminder title");
    }

    private static ContextMenu AlertMenu(Border card)
    {
        var button = Controls<Button>(card).Single(x => Object.Equals(x.Content, "Ещё…"));
        button.BringIntoView(); Drain();
        Click(button);
        Assert(button.ContextMenu != null && button.ContextMenu.IsOpen, "Actual alert More menu did not open");
        return button.ContextMenu;
    }

    private static void InvokeAlertItem(ContextMenu menu, MenuItem item)
    {
        Assert(item != null && item.IsEnabled, "Expected alert action is unavailable");
        menu.IsOpen = false;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
    }

    private static void AssertExactAlertRoute(MainWindow w, string id, string other)
    {
        Window list = (Window)Get(w, "_remindersWindow");
        Assert(list != null && list.IsVisible, "Known alert ID did not open Today");
        list.UpdateLayout(); Drain();
        var rows = Controls<Border>(list).Where(x => AutomationProperties.GetAutomationId(x) == "plan-task-row").ToArray();
        var target = rows.Single(x => Object.Equals(x.Tag, id));
        var neighbor = rows.Single(x => Object.Equals(x.Tag, other));
        Assert(target.Focusable && target.BorderThickness.Left == 1 && neighbor.BorderThickness.Left == 0,
            "Exact ID must highlight only the selected occurrence, not same-title neighbor");
        ScrollViewer viewport = (ScrollViewer)Get(w, "_reminderScroll");
        Rect area = target.TransformToAncestor(viewport).TransformBounds(new Rect(target.RenderSize));
        Assert(area.Top >= -2 && area.Bottom <= viewport.ActualHeight + 2,
            "Exact target was not brought into the viewport");
    }

    private static void NotificationAuditPopup()
    {
        DateTime previousClock = Now;
        MainWindow w = null;
        Now = new DateTime(2026, 12, 26, 10, 3, 0);
        try
        {
            w = Open(UiLanguage.Russian);
            DateTime initial = Now.AddHours(-1), effective = Now;
            var series = Item("notification-audit", true, "hourly", effective);
            series.Title = "Проверить почту";
            series.SyncAnchorLocal = ReminderStore.ToValue(initial);
            string movedId = ReminderStore.OccurrenceId(series, initial);
            string normalId = ReminderStore.OccurrenceId(series, effective);
            var moved = Item(movedId, true, "once", effective);
            moved.ParentId = series.Id;
            moved.OccurrenceRepeat = series.Repeat;
            moved.ScheduleEpoch = series.ScheduleEpoch;
            moved.OriginalDueLocal = ReminderStore.ToValue(initial);
            moved.Title = series.Title;
            moved.TaskCompleted = false;
            moved.MovedByUser = true;
            moved.Snoozed = true;
            Live(w).Reminders.AddRange(new[] { series, moved });
            // Existing actionable but unalerted overdue rows force the target
            // below the viewport, without adding more delivered notifications.
            for (int i = 0; i < 14; i++)
            {
                var before = Item("audit-filler-" + i, false, "once", Now.AddHours(-2).AddMinutes(i));
                before.TaskCompleted = false;
                before.Title = "Открытое дело " + (i + 1);
                Live(w).Reminders.Add(before);
            }
            Live(w).HistoryStartedLocal = ReminderStore.ToValue(Now.Date.AddDays(-1));
            ReminderStore.Save(Live(w));
            int signals = AlertSignals;
            Call(w, "CheckDueReminders"); Drain();
            Window alert = (Window)Get(w, "_reminderAlertWindow");
            Assert(alert != null && alert.IsVisible && AlertSignals == signals + 1, "Expected one physical WPF alert batch");
            var delivered = Live(w).Reminders.Single(x => x.Id == normalId);
            Assert(delivered.PendingAlert && moved.PendingAlert && !delivered.Active && !moved.Active,
                "Both original cycles must be delivered separately");
            Assert(AlertDeadline(AlertCard(alert, normalId)) == "10:03 · По расписанию" &&
                AlertDeadline(AlertCard(alert, movedId)) == "10:03 · Перенесено с 26.12, 09:03",
                "Equal effective deadlines lack distinct original provenance");
            AlertNames(AlertCard(alert, normalId), series.Title);
            AlertNames(AlertCard(alert, movedId), series.Title);
            string destination = Environment.GetEnvironmentVariable("APPSHELF_NOTIFICATION_AUDIT_IMAGES");
            if (!String.IsNullOrEmpty(destination))
            {
                Directory.CreateDirectory(destination);
                var visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)alert.Content);
                Picture(visual, alert.Background, destination, "notification-collision");
            }

            // Simulate persisted peer rename followed by the actual cloud reload
            // path, twice. The ID/epoch/date and the delivered batch stay intact.
            foreach (string title in new[] { "Сверить расписание", "Сверить новое расписание" })
            {
                var persisted = Live(w).Stage();
                for (int i = 0; i < persisted.Reminders.Count; i++)
                {
                    var row = persisted.Reminders[i];
                    if (row.Id != series.Id && row.ParentId != series.Id) continue;
                    var renamed = row.Copy();
                    renamed.Title = title;
                    persisted.Reminders[i] = renamed;
                }
                ReminderStore.Save(persisted);
                Call(w, "ReloadRemindersAfterCloudSync"); Drain();
                Assert(ReferenceEquals(Get(w, "_reminderAlertWindow"), alert) &&
                    alert.IsVisible && AlertSignals == signals + 1, "Rename re-delivered or replaced the alert");
                AlertNames(AlertCard(alert, normalId), title);
                AlertNames(AlertCard(alert, movedId), title);
            }
            Now = Now.AddMinutes(1);
            Call(w, "ProcessReminderTick"); Drain();
            AlertNames(AlertCard(alert, normalId), "Сверить новое расписание");
            AlertNames(AlertCard(alert, movedId), "Сверить новое расписание");
            Assert(AlertSignals == signals + 1, "Minute refresh replayed notification sound");

            // The More menu and the identified native notification target must
            // select different coincident IDs, never a row guessed by title.
            string beforeRead = File.ReadAllText(ReminderStore.FilePath);
            var menu = AlertMenu(AlertCard(alert, movedId));
            var openAction = PlanMenuItem(menu, "alert-open");
            var moveAction = PlanMenuItem(menu, "alert-move");
            Assert(openAction != null && moveAction != null && Object.Equals(openAction.Header, "Открыть срабатывание") &&
                Object.Equals(moveAction.Header, "Перенести…"), "Missing exact popup actions");
            if (!String.IsNullOrEmpty(destination))
            {
                Picture(menu, menu.Background ?? FluentUi.Background, destination, "notification-more-menu");
            }
            InvokeAlertItem(menu, openAction);
            AssertExactAlertRoute(w, movedId, normalId);
            Assert(!alert.Topmost && alert.IsVisible && File.ReadAllText(ReminderStore.FilePath) == beforeRead,
                "Opening the occurrence changed state or hid the planner behind popup");
            if (!String.IsNullOrEmpty(destination))
            {
                Window list = (Window)Get(w, "_remindersWindow");
                var visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                Picture(visual, list.Background, destination, "notification-exact-today");
            }
            Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Reminder, 8000, "Test", "", normalId)); Drain();
            AssertExactAlertRoute(w, normalId, movedId);
            Assert(File.ReadAllText(ReminderStore.FilePath) == beforeRead, "Identified native route changed state");

            var selectedBefore = Live(w).Reminders.Single(x => x.Id == normalId).Copy();
            var parentBefore = Live(w).Reminders.Single(x => x.Id == series.Id).Copy();
            menu = AlertMenu(AlertCard(alert, movedId));
            moveAction = PlanMenuItem(menu, "alert-move");
            DateTime newDue = effective.AddMinutes(17);
            modal = delegate(Window dialog)
            {
                Assert(Controls<TextBlock>(dialog).Any(x => x.Text.Contains("Только это срабатывание")),
                    "Popup move did not open the standard occurrence picker");
                if (!String.IsNullOrEmpty(destination))
                {
                    var visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)dialog.Content);
                    Picture(visual, dialog.Background, destination, "notification-move-picker");
                }
                SetMove(dialog, newDue);
            };
            InvokeAlertItem(menu, moveAction);
            modal = null;
            var movedAfter = Live(w).Reminders.Single(x => x.Id == movedId);
            Assert(movedAfter.Active && movedAfter.MovedByUser && !movedAfter.PendingAlert &&
                movedAfter.DueLocal == ReminderStore.ToValue(newDue) &&
                movedAfter.OriginalDueLocal == ReminderStore.ToValue(initial) &&
                selectedBefore.SameState(Live(w).Reminders.Single(x => x.Id == normalId)) &&
                parentBefore.SameState(Live(w).Reminders.Single(x => x.Id == series.Id)),
                "Moving one collision changed the other occurrence or schedule");
            Assert(alert.IsVisible && Controls<Border>(alert).Count(x =>
                AutomationProperties.GetAutomationId(x) == "reminder-alert-occurrence") == 1,
                "Move should remove only the selected old popup card");

            // The old menu object from before the move must not rewrite the
            // now-active record. An outdated identified route only opens the
            // generic list, with no highlighted neighbor.
            string afterMove = File.ReadAllText(ReminderStore.FilePath);
            moveAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Reminder, 8000, "Old", "", movedId)); Drain();
            Window fallback = (Window)Get(w, "_remindersWindow");
            Assert(fallback != null && Controls<Border>(fallback).Where(x => AutomationProperties.GetAutomationId(x) == "plan-task-row")
                .All(x => x.BorderThickness.Left == 0), "Outdated target should not select a different occurrence");
            Assert(File.ReadAllText(ReminderStore.FilePath) == afterMove && AlertSignals == signals + 1,
                "Stale command or navigation changed data or replayed delivery");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previousClock; }
    }
}
