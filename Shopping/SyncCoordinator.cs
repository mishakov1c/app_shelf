// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AppShelf.Shopping
{
    internal sealed class SyncCoordinator : IDisposable
    {
        private readonly object gate = new object();
        private readonly PersonalLists store;
        private readonly Func<ShoppingSession> capture;
        private readonly Timer timer;
        private readonly Func<bool> currentProfile;
        private bool running, stopped, pending;
        private int failures;
        private int epoch;
        internal event Action<string> Changed;

        internal SyncCoordinator(PersonalLists store, Func<ShoppingSession> capture, Func<bool> currentProfile)
        {
            this.store = store; this.capture = capture; this.currentProfile = currentProfile;
            timer = new Timer(Run, null, Timeout.Infinite, Timeout.Infinite);
        }

        internal void Request() { Schedule(500); }

        internal void Retire()
        {
            lock (gate)
            {
                epoch++;
                if (!stopped && !running) timer.Change(500, Timeout.Infinite);
            }
        }

        private void Schedule(int milliseconds)
        {
            lock (gate)
            {
                if (stopped) return;
                if (running) pending = true;
                else timer.Change(milliseconds, Timeout.Infinite);
            }
        }

        private void Publish(string state)
        {
            var observer = Changed;
            if (observer != null) { try { observer(state); } catch (InvalidOperationException) { } }
        }

        private void Run(object ignored)
        {
            int generation;
            lock (gate)
            {
                if (stopped || running) return;
                running = true;
                pending = false;
                generation = epoch;
            }
            int delay = 60000;
            try
            {
                var before = store.Snapshot();
                if (!currentProfile() || before.Link == null || !before.Link.Enabled) return;
                var session = capture();
                if (session == null || !session.Matches(before.Link) || !session.Folder.IsCurrent())
                {
                    delay = 300000;
                    Publish("blocked");
                    return;
                }
                var elapsed = Stopwatch.StartNew();
                Func<bool> valid = delegate {
                    lock (gate)
                        if (stopped || generation != epoch) return false;
                    return currentProfile() && elapsed.Elapsed < TimeSpan.FromMinutes(3);
                };
                Publish("running");
                var guarded = new EpochFolder(session.Folder, valid);
                var result = JournalLocal.Transfer(guarded, before.Link);
                if (!guarded.IsCurrent()) throw new IOException("Lists connection changed.");
                session.Commit(delegate {
                    lock (gate)
                    {
                        if (stopped || generation != epoch || !currentProfile())
                            throw new IOException("Lists connection changed.");
                        store.ChangeSync(board => JournalLocal.Accept(board, before.Revision, result));
                    }
                });
                failures = 0;
                Publish(result.Projection.Conflicts.Count == 0 ? "done" : "conflicts");
            }
            catch (Exception)
            {
                failures = Math.Min(failures + 1, 5);
                delay = Math.Min(300000, 10000 * (1 << failures));
                Publish("retry");
            }
            finally
            {
                lock (gate)
                {
                    running = false;
                    if (!stopped) timer.Change(pending || epoch != generation ? 500 : delay, Timeout.Infinite);
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                epoch++;
                timer.Dispose();
            }
        }

        private sealed class EpochFolder : IShoppingFolderV2, IShoppingMailStage
        {
            private readonly IShoppingFolderV2 inner;
            private readonly Func<bool> valid;
            internal EpochFolder(IShoppingFolderV2 inner, Func<bool> valid) { this.inner = inner; this.valid = valid; }
            public bool UsesVerifiedMailStage { get { var stage = inner as IShoppingMailStage; return stage != null && stage.UsesVerifiedMailStage; } }
            public bool IsCurrent() { return valid() && inner.IsCurrent() && valid(); }
            public string ReadConfirmedParentSpace() { return inner.ReadConfirmedParentSpace(); }
            public void Open(bool allowFolderCreation) { inner.Open(allowFolderCreation); }
            public System.Collections.Generic.IList<string> Inventory() { return inner.Inventory(); }
            public byte[] Read(string name, int maxBytes) { return inner.Read(name, maxBytes); }
            public bool CreateIfAbsent(string name, byte[] body) { return inner.CreateIfAbsent(name, body); }
        }
    }
}
