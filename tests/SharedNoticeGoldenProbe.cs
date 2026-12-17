// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using AppShelf.Shopping;

internal static class SharedNoticeGoldenProbe
{
    private sealed class Clock : ISharedNoticeClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }

    // Fixture-only memory store. Cloning simulates committed values across a
    // restart; never substitute this for a durable transaction adapter.
    private sealed class Store : ISharedNoticeStore
    {
        private SharedNoticeState committed;
        internal Store(SharedNoticeScope scope) { committed = new SharedNoticeState(scope); }
        public T Transaction<T>(Func<SharedNoticeState, T> mutation)
        {
            var copy = Clone(committed);
            T result = mutation(copy);
            committed = copy;
            return result;
        }

        internal Store Restart()
        {
            var next = new Store(committed.Scope);
            next.committed = Clone(committed);
            return next;
        }

        private static SharedNoticeState Clone(SharedNoticeState input)
        {
            var result = new SharedNoticeState(input.Scope) {
                Revoked = input.Revoked, BaselineComplete = input.BaselineComplete,
                CommittedThrough = input.CommittedThrough, LastClockUtc = input.LastClockUtc };
            foreach (var unread in input.Unread) result.Unread.Add(unread.Key, unread.Value);
            result.ReceiptFingerprints.UnionWith(input.ReceiptFingerprints);
            foreach (var entry in input.Pending)
            {
                var list = new List<SharedNoticeBatch>();
                foreach (var batch in entry.Value)
                {
                    var copy = new SharedNoticeBatch(batch.Id, batch.DueUtc);
                    copy.Receipts.AddRange(batch.Receipts);
                    list.Add(copy);
                }
                result.Pending.Add(entry.Key, list);
            }
            return result;
        }
    }

    private static Dictionary<string, object> Object(object x) { return (Dictionary<string, object>)x; }
    private static IEnumerable<object> Seq(object x) { return ((IEnumerable)x).Cast<object>(); }
    private static string Read(Dictionary<string, object> obj, string name, string fallback = null)
    { object x; return obj.TryGetValue(name, out x) ? (string)x : fallback; }
    private static bool Flag(Dictionary<string, object> obj, string name, bool fallback)
    { object x; return obj.TryGetValue(name, out x) ? (bool)x : fallback; }
    private static long Num(Dictionary<string, object> obj, string name)
    { return Convert.ToInt64(obj[name], System.Globalization.CultureInfo.InvariantCulture); }
    private static SharedChangeKind Kind(string s) { return (SharedChangeKind)Enum.Parse(typeof(SharedChangeKind), s, true); }
    private static void Assert(bool condition, string where) { if (!condition) throw new Exception("Mismatch: " + where); }

    private static SharedNoticePolicy Policy(Dictionary<string, object> op)
    {
        var policy = new SharedNoticePolicy {
            Enabled = Flag(op, "enabled", true),
            IncludeNames = Flag(op, "includeNames", true),
            Quiet = Flag(op, "quiet", false),
            Muted = Flag(op, "muted", false),
            CanNotify = Flag(op, "allowed", true)
        };
        if (op.ContainsKey("actions"))
        {
            policy.Actions.Clear();
            policy.Actions.UnionWith(Seq(op["actions"]).Cast<string>().Select(Kind));
        }
        return policy;
    }

    private static void Run(Dictionary<string, object> descriptor, Dictionary<string, object> test)
    {
        string profile = Read(descriptor, "profile"), workspace = Read(descriptor, "workspace"),
            gen = Read(descriptor, "generation"), own = Read(descriptor, "own");
        var scope = new SharedNoticeScope(profile, workspace, gen, own);
        var store = new Store(scope);
        var clock = new Clock();
        var core = new SharedNoticeCore(store, clock);
        var views = new Dictionary<string, SharedNoticeView>();
        int index = 0;
        foreach (var op in Seq(test["ops"]).Select(Object))
        {
            string command = Read(op, "do"), where = Read(test, "name") + "/" + ++index + "/" + command;
            var key = new SharedNoticeScope(profile, workspace, Read(op, "generation", gen), own);
            bool? flag = null;
            if (op.ContainsKey("at")) clock.UtcNow = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(Num(op, "at"));
            switch (command)
            {
                case "finishBaseline": Assert(core.FinishVerifiedBaseline(key), where); break;
                case "apply":
                    flag = core.ApplyCommitted(key, new SharedChangeReceipt(Num(op, "seq"), Read(op, "fingerprint"),
                        Read(op, "actor"), Read(op, "list"), Kind(Read(op, "kind")), Read(op, "item")), Policy(op)); break;
                case "capture":
                    var view = core.Capture(key, Read(op, "list"), Num(op, "through"));
                    Assert(view != null, where);
                    views.Add(Read(op, "id"), view);
                    break;
                case "ack": flag = core.AcknowledgePresentation(views[Read(op, "id")], Flag(op, "foreground", false)); break;
                case "revoke": flag = core.Revoke(key); break;
                case "unread": Assert(core.UnreadLists(key).SequenceEqual(Seq(op["want"]).Cast<string>()), where); break;
                case "restart": store = store.Restart(); core = new SharedNoticeCore(store, clock); break;
                case "claim":
                    var actual = core.ClaimDue(key, Policy(op),
                        new HashSet<string>(Seq(op["accessible"]).Cast<string>(), StringComparer.Ordinal));
                    var expected = Seq(op["want"]).Select(Object).ToArray();
                    Assert(actual.Length == expected.Length, where);
                    for (int i = 0; i < expected.Length; i++)
                    {
                        var want = expected[i];
                        var claims = actual[i];
                        var counts = Object(want["counts"]);
                        Assert(claims.ListId == Read(want, "list") && claims.BatchId == Num(want, "batchId") &&
                            claims.Counts.Count == counts.Count &&
                            counts.All(p => claims.Counts[Kind(p.Key)] == Convert.ToInt32(p.Value)) &&
                            claims.NameCandidates.SequenceEqual(Seq(want["nameCandidates"]).Cast<string>()), where);
                    }
                    break;
                default: throw new Exception("Unknown fixture command " + command);
            }
            if (flag.HasValue) Assert(flag.Value == Flag(op, "want", true), where);
        }
        Console.WriteLine("PASS " + Read(test, "name"));
    }

    private static void Main(string[] args)
    {
        var golden = Object(new JavaScriptSerializer().DeserializeObject(File.ReadAllText(args[0])));
        Assert(Read(golden, "schema") == "shared-notice-golden-v1", "schema");
        foreach (var test in Seq(golden["cases"]).Select(Object))
            Run(Object(golden["scope"]), test);
    }
}
