// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
        private sealed class CloudJob
        {
            internal volatile bool Cancelled;
            internal WorkoutEndpoint Target;
            internal WorkoutTransfer Transport;
        }

        private CloudJob running;
        private bool retryOnIdle, cloudClosed;

        private void CloudError(Exception error)
        {
            // Never put raw exceptions, workout names, provider URLs or secrets into a
            // message or the shared application log.
            string message = error is ImportCopyException
                ? UiLanguage.T("Не удалось сохранить или проверить локальную копию перед импортом. Дневник не изменён. Проверьте место и доступ к папке дневника.",
                    "Could not save or verify the local pre-import copy. The journal is unchanged. Check free space and access to the journal folder.")
                : error is OperationCanceledException
                ? UiLanguage.T("Облако изменилось. Обмен приостановлен. Проверьте подключение или отключите дневник и подключите заново.",
                    "Cloud changed. Sync paused. Check the connection or disconnect and reconnect this journal.")
                : error is InvalidDataException || error is System.Runtime.Serialization.SerializationException
                    ? UiLanguage.T("Не удалось проверить версию, целостность или полноту облачных записей. Повторите обмен.",
                        "Could not verify cloud history, format or integrity. Retry the sync.")
                    : error is Problem ? text.ProblemText((Problem)error)
                    : UiLanguage.T("Обмен не завершён. Записи сохранены на ПК. Проверьте подключение и повторите обмен.",
                        "Sync incomplete. Entries are saved locally. Check the connection and retry.");
            CloudMessage(message, true);
        }

        private WorkoutEndpoint RequireEndpoint()
        {
            WorkoutEndpoint endpoint = selectedCloud();
            if (!Connected || endpoint == null || !vault.Active(endpoint.Key) || !endpoint.Current())
                throw new OperationCanceledException();
            return endpoint;
        }

        private void PauseForDraft()
        {
            if (running == null) return;
            running.Cancelled = true;
            retryOnIdle = true;
        }

        private void WarnDraft()
        {
            retryOnIdle = true;
            CloudMessage(UiLanguage.T("Сохраните или отмените правки тренировки. Обмен возобновится после этого.",
                "Save or cancel the workout draft to resume syncing."), true);
        }

        private void ResumeCloud()
        {
            if (retryOnIdle && running == null && !DraftOpen) StartCloud(false);
        }

        private void SaveLocal(Journal next, string id, bool deletion)
        {
            PauseForDraft();
            if (!Connected) { storage.Commit(next); return; }
            // No network access here. Never append changes made after a provider
            // switch to an old account's queue. The next explicit opt-in merges
            // the visible local history, not another account's tombstones.
            WorkoutEndpoint current = null;
            try { current = selectedCloud(); }
            catch (Exception) { /* StartCloud reports the unavailable binding. */ }
            if (current == null || current.Key != vault.Choice.Key) storage.Commit(next);
            else vault.Edit(next,id,deletion);
        }

        private void ReloadAfterSync()
        {
            if (settingsHost != null) return;
            // An empty row or set column is layout, not a dirty draft. Keep those
            // choices too, even if a background pass just added the first catalog item.
            Get<System.Windows.Controls.Button>("RepeatButton").IsEnabled = storage.Current.Workouts.Count != 0;
            RenderRows();
            if (pane != Pane.Workout) Switch(pane);
        }

        private void StartCloud(bool manual)
        {
            if (!Connected || cloudClosed) return;
            if (DraftOpen) { WarnDraft(); return; }
            if (running != null)
            {
                if (running.Cancelled) retryOnIdle = true;
                return;
            }
            retryOnIdle = false;
            try
            {
                WorkoutEndpoint endpoint = RequireEndpoint();
                SyncGraph previous = vault.Graph;
                Journal before = storage.Current;
                bool first = vault.Last == null && !previous.Nodes.Any(n => n.Confirmed);
                CloudJob job = new CloudJob { Target = endpoint };
                job.Transport = new WorkoutTransfer(endpoint, delegate { return !job.Cancelled && vault.Active(endpoint.Key); });
                running = job;
                CloudMessage(UiLanguage.T("Выполняется обмен…", "Sync in progress…"), false);
                SyncGraph staged = null;
                Journal projected = null;
                Work(job, delegate
                {
                    SyncGraph remote = job.Transport.Pull(previous, first, manual);
                    staged = previous.Merge(before,remote);
                    projected = staged.Project(before);
                }, delegate
                {
                    bool send = staged.Pending.Any();
                    // A retry must reuse the original event ID even if the server accepts
                    // a write and the client goes offline before receiving its response.
                    vault.Commit(projected,staged,!send);
                    ReloadAfterSync();
                    if (!send) { Done(job); return; }
                    SyncGraph final = null;
                    Journal result = null;
                    Work(job, delegate
                    {
                        SyncGraph sent = job.Transport.Push(staged);
                        SyncGraph remote = job.Transport.Pull(sent,false,false);
                        final = sent.Merge(projected,remote);
                        result = final.Project(projected);
                    }, delegate
                    {
                        vault.Commit(result,final,true);
                        ReloadAfterSync();
                        Done(job);
                    });
                });
            }
            catch (Exception error) { running = null; CloudError(error); }
        }

        private void Work(CloudJob job, Action request, Action apply)
        {
            var dispatcher = (settingsHost ?? Window).Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception failure = null;
                try { request(); }
                catch (Exception error) { failure = error; }
                if (dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(new Action(delegate
                {
                    if (cloudClosed || running != job) return;
                    if (job.Cancelled || !Connected || DraftOpen)
                    {
                        running = null;
                        if (Connected && DraftOpen) WarnDraft();
                        else if (Connected) ResumeCloud();
                        else
                        {
                            NotifySettings();
                            if (settingsHost == null) { UpdateCloudTab(); if (pane == Pane.Cloud) RefreshCloud(); }
                        }
                        return;
                    }
                    try
                    {
                        if (failure != null) throw failure;
                        if (!vault.Active(job.Target.Key) || !job.Target.Current()) throw new OperationCanceledException();
                        apply();
                    }
                    catch (Exception error)
                    {
                        running = null;
                        CloudError(error);
                    }
                }));
            });
        }

        private void Done(CloudJob job)
        {
            if (running != job) return;
            if (!BeginExerciseAliasExchange(job)) FinishCloud(job);
        }

        private void FinishCloud(CloudJob job, string aliasStatus = null)
        {
            if (running != job) return;
            running = null;
            bool conflicts = vault.Graph.Conflicts.Any();
            string status = conflicts ? UiLanguage.T("Выберите версию каждой спорной тренировки. Обе сохранены до решения.",
                "Choose a version for each conflict. Both are retained until you decide.")
                : UiLanguage.T("Дневник синхронизирован.", "Journal synchronized.");
            CloudMessage(status + (aliasStatus == null ? "" : "\n" + aliasStatus), conflicts || aliasStatus != null);
        }
    }
}
