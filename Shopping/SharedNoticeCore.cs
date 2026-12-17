// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace AppShelf.Shopping
{
    // Local sidecar only. Identity, access, event receipt coverage, storage and
    // delivery are adapters of this core, not supplied by the cloud payload.
    internal sealed class SharedNoticeScope
    {
        internal readonly string Profile, Workspace, Generation, OwnPrincipal;
        internal SharedNoticeScope(string profile, string workspace, string generation, string ownPrincipal)
        {
            if (new[] { profile, workspace, generation, ownPrincipal }.Any(String.IsNullOrWhiteSpace))
                throw new ArgumentException("Incomplete shared-list binding.");
            Profile = profile; Workspace = workspace; Generation = generation; OwnPrincipal = ownPrincipal;
        }
        internal bool Matches(SharedNoticeScope x)
        {
            return x != null && Profile == x.Profile && Workspace == x.Workspace &&
                Generation == x.Generation && OwnPrincipal == x.OwnPrincipal;
        }
    }

    internal enum SharedChangeKind { None, Add, Edit, Completion, Remove }

    internal sealed class SharedChangeReceipt
    {
        internal readonly string Fingerprint, Principal, ListId, ItemId;
        internal readonly long AppliedSequence;
        internal readonly SharedChangeKind Kind;
        internal SharedChangeReceipt(long seq, string fingerprint, string principal, string listId,
            SharedChangeKind kind, string itemId)
        {
            if (seq <= 0 || String.IsNullOrWhiteSpace(fingerprint) || String.IsNullOrWhiteSpace(listId) ||
                !Enum.IsDefined(typeof(SharedChangeKind), kind))
                throw new ArgumentException("Invalid local projection receipt.");
            AppliedSequence = seq; Fingerprint = fingerprint; Principal = principal;
            ListId = listId; Kind = kind; ItemId = itemId;
        }
    }

    internal sealed class SharedNoticeView
    {
        internal readonly SharedNoticeScope Scope;
        internal readonly string ListId;
        internal readonly long PresentedThrough;
        internal SharedNoticeView(SharedNoticeScope scope, string listId, long through)
        { Scope = scope; ListId = listId; PresentedThrough = through; }
    }

    internal sealed class SharedNoticeBatch
    {
        internal readonly long Id;
        internal readonly DateTimeOffset DueUtc;
        internal readonly List<SharedChangeReceipt> Receipts = new List<SharedChangeReceipt>();
        internal SharedNoticeBatch(long id, DateTimeOffset due) { Id = id; DueUtc = due; }
    }

    internal sealed class SharedNoticeState
    {
        internal readonly SharedNoticeScope Scope;
        internal bool Revoked, BaselineComplete;
        internal long CommittedThrough;
        internal DateTimeOffset LastClockUtc;
        // Only the highest unseen local sequence is needed to preserve the dot.
        internal readonly Dictionary<string, long> Unread = new Dictionary<string, long>(StringComparer.Ordinal);
        internal readonly Dictionary<string, List<SharedNoticeBatch>> Pending =
            new Dictionary<string, List<SharedNoticeBatch>>(StringComparer.Ordinal);
        internal readonly HashSet<string> ReceiptFingerprints = new HashSet<string>(StringComparer.Ordinal);
        internal SharedNoticeState(SharedNoticeScope scope)
        { if (scope == null) throw new ArgumentNullException("scope"); Scope = scope; }
    }

    internal interface ISharedNoticeStore
    {
        // Serialize against revoke/rebind; supply the CURRENT profile state,
        // including null for an unavailable profile. Never auto-create from the
        // caller's scope. Clone for mutation, roll back on error; durably commit
        // before returning any result. The authoritative board apply and receipt
        // must be atomic, or board apply has a durable replayable receipt inbox.
        T Transaction<T>(Func<SharedNoticeState, T> mutation);
    }

    internal interface ISharedNoticeClock { DateTimeOffset UtcNow { get; } }

    internal sealed class SharedNoticePolicy
    {
        internal bool Enabled = true, IncludeNames = true, Muted, Quiet, CanNotify = true;
        internal readonly HashSet<string> ExcludedLists = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<SharedChangeKind> Actions =
            new HashSet<SharedChangeKind> { SharedChangeKind.Add };
        internal bool Allows(string list, SharedChangeKind kind)
        { return Enabled && Actions.Contains(kind) && !ExcludedLists.Contains(list); }
    }

    internal sealed class SharedNoticeClaim
    {
        internal readonly SharedNoticeScope Scope;
        internal readonly string ListId;
        internal readonly long BatchId;
        internal readonly Dictionary<SharedChangeKind, int> Counts;
        internal readonly bool IncludeNames;
        // IDs, not text or credentials: adapter resolves bounded titles only
        // after checking access and the latest privacy policy again.
        internal readonly string[] NameCandidates;
        internal SharedNoticeClaim(SharedNoticeScope scope, string listId, long id,
            Dictionary<SharedChangeKind, int> counts, bool includeNames, string[] candidates)
        { Scope = scope; ListId = listId; BatchId = id; Counts = counts; IncludeNames = includeNames; NameCandidates = candidates; }
    }

    internal sealed class SharedNoticeCore
    {
        private readonly ISharedNoticeStore store;
        private readonly ISharedNoticeClock clock;
        internal SharedNoticeCore(ISharedNoticeStore store, ISharedNoticeClock clock)
        { if (store == null || clock == null) throw new ArgumentNullException(); this.store = store; this.clock = clock; }

        private static bool Current(SharedNoticeState state, SharedNoticeScope scope)
        { return state != null && !state.Revoked && state.Scope.Matches(scope); }

        private DateTimeOffset ReadClock(SharedNoticeState state)
        {
            var now = clock.UtcNow.ToUniversalTime();
            if (now > state.LastClockUtc) state.LastClockUtc = now;
            return state.LastClockUtc;
        }

        internal bool FinishVerifiedBaseline(SharedNoticeScope scope)
        {
            return store.Transaction(state => {
                if (!Current(state, scope)) return false;
                // Caller asserts a verified and complete initial inventory. Nothing
                // here approves access or expands the verified join frontier.
                state.BaselineComplete = true;
                return true;
            });
        }

        internal bool ApplyCommitted(SharedNoticeScope scope, SharedChangeReceipt receipt, SharedNoticePolicy policy)
        {
            if (receipt == null || policy == null) throw new ArgumentNullException();
            return store.Transaction(state => {
                if (!Current(state, scope) || receipt.AppliedSequence <= state.CommittedThrough) return false;
                state.CommittedThrough = receipt.AppliedSequence;
                if (!state.ReceiptFingerprints.Add(receipt.Fingerprint) || !state.BaselineComplete ||
                    String.IsNullOrWhiteSpace(receipt.Principal) || receipt.Principal == scope.OwnPrincipal ||
                    receipt.Kind == SharedChangeKind.None) return false;
                state.Unread[receipt.ListId] = receipt.AppliedSequence;
                if (!policy.Allows(receipt.ListId, receipt.Kind)) return true;
                var now = ReadClock(state);
                List<SharedNoticeBatch> list;
                if (!state.Pending.TryGetValue(receipt.ListId, out list))
                    state.Pending.Add(receipt.ListId, list = new List<SharedNoticeBatch>());
                var batch = list.LastOrDefault();
                if (batch == null || now >= batch.DueUtc)
                {
                    var due = now > DateTimeOffset.MaxValue.AddSeconds(-45) ? DateTimeOffset.MaxValue : now.AddSeconds(45);
                    list.Add(batch = new SharedNoticeBatch(receipt.AppliedSequence, due));
                }
                batch.Receipts.Add(receipt);
                return true;
            });
        }

        internal SharedNoticeView Capture(SharedNoticeScope scope, string listId, long renderedBoardThrough)
        {
            return store.Transaction(state => {
                if (!Current(state, scope) || String.IsNullOrWhiteSpace(listId) ||
                    renderedBoardThrough <= 0 || renderedBoardThrough > state.CommittedThrough) return null;
                return new SharedNoticeView(scope, listId, renderedBoardThrough);
            });
        }

        internal bool AcknowledgePresentation(SharedNoticeView view, bool presentedForeground)
        {
            if (view == null || !presentedForeground) return false;
            return store.Transaction(state => {
                long seq;
                return Current(state, view.Scope) && view.PresentedThrough <= state.CommittedThrough &&
                    state.Unread.TryGetValue(view.ListId, out seq) && seq <= view.PresentedThrough &&
                    state.Unread.Remove(view.ListId);
            });
        }

        internal string[] UnreadLists(SharedNoticeScope scope)
        {
            return store.Transaction(state => Current(state, scope) ?
                state.Unread.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray() : new string[0]);
        }

        internal SharedNoticeClaim[] ClaimDue(SharedNoticeScope scope, SharedNoticePolicy policy, ISet<string> accessible)
        {
            if (policy == null || accessible == null) throw new ArgumentNullException();
            return store.Transaction(state => {
                if (!Current(state, scope)) return new SharedNoticeClaim[0];
                var now = ReadClock(state);
                var claims = new List<SharedNoticeClaim>();
                foreach (var key in state.Pending.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray())
                {
                    var batches = state.Pending[key];
                    if (!accessible.Contains(key)) { state.Pending.Remove(key); continue; }
                    int drained = 0;
                    foreach (var batch in batches)
                    {
                        if (batch.DueUtc > now) break;
                        drained++;
                        if (!policy.CanNotify || policy.Muted || policy.Quiet) continue;
                        var selected = batch.Receipts.Where(r => policy.Allows(key, r.Kind)).ToArray();
                        if (selected.Length == 0) continue;
                        var counts = selected.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count());
                        var names = !policy.IncludeNames ? new string[0] : selected
                            .Where(r => r.Kind != SharedChangeKind.Remove && !String.IsNullOrWhiteSpace(r.ItemId))
                            .Select(r => r.ItemId).Distinct(StringComparer.Ordinal).Take(3).ToArray();
                        claims.Add(new SharedNoticeClaim(scope, key, batch.Id, counts, policy.IncludeNames, names));
                    }
                    if (drained > 0) batches.RemoveRange(0, drained);
                    if (batches.Count == 0) state.Pending.Remove(key);
                }
                // Durable claim before notifying favors no duplicate over
                // delivering a notification if the process crashes after claim.
                return claims.ToArray();
            });
        }

        internal bool Revoke(SharedNoticeScope scope)
        {
            return store.Transaction(state => {
                if (!Current(state, scope)) return false;
                state.Revoked = true;
                state.Unread.Clear(); state.Pending.Clear(); state.ReceiptFingerprints.Clear();
                return true;
            });
        }
    }
}
