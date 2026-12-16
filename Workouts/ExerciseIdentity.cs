// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace AppShelf.Workouts
{
    [DataContract]
    internal sealed class AliasEvent
    {
        [DataMember(Name="schemaVersion", Order=1, IsRequired=true)] public int Schema = 1;
        [DataMember(Name="spaceId", Order=2, IsRequired=true)] public string Space;
        [DataMember(Name="eventId", Order=3, IsRequired=true)] public string Id;
        [DataMember(Name="legacyExerciseId", Order=4, IsRequired=true)] public string Legacy;
        [DataMember(Name="parents", Order=5, IsRequired=true)] public string[] Parents;
        [DataMember(Name="targetExerciseId", Order=6, IsRequired=true)] public string Target;
    }

    internal static class AliasWire
    {
        internal const string DirectoryName = "workout-exercise-alias-v1";
        internal const int MaxBytes = 4096, MaxInventory = 16 * 1024 * 1024, MaxEvents = 4096, MaxHeads = 64;
        internal static string Name(string id) { return "pha1-" + id + ".json"; }
        internal static bool IsName(string filename)
        {
            return filename != null && filename.Length == 46 && filename.StartsWith("pha1-", StringComparison.Ordinal) &&
                filename.EndsWith(".json", StringComparison.Ordinal) && SyncWire.IsUuid(filename.Substring(5, 36));
        }

        internal static void Validate(AliasEvent e, string space)
        {
            if (!SyncWire.IsUuid(space) || e == null || e.Schema != 1 || e.Space != space ||
                !SyncWire.IsUuid(e.Id) || !SyncWire.IsUuid(e.Legacy) || StandardExercise.IsStandard(e.Legacy) ||
                e.Parents == null || e.Parents.Length > MaxHeads || (e.Parents.Length == 0 && e.Target == null) ||
                (e.Target != null && (!SyncWire.IsUuid(e.Target) || e.Target == e.Legacy)))
                throw new InvalidDataException("Invalid alias envelope.");
            for (int i = 0; i < e.Parents.Length; i++)
                if (!SyncWire.IsUuid(e.Parents[i]) || e.Parents[i] == e.Id ||
                    (i != 0 && String.CompareOrdinal(e.Parents[i - 1], e.Parents[i]) >= 0))
                    throw new InvalidDataException("Parents must be unique, ordered and distinct from the event.");
        }

        internal static AliasEvent Read(string space, string name, byte[] body)
        {
            if (body == null || body.Length == 0 || body.Length > MaxBytes) throw new InvalidDataException("Alias size.");
            AliasEvent item = Wire.Decode<AliasEvent>(body, MaxBytes);
            Validate(item, space);
            // Strict flat envelope. Duplicate or extra keys, non-integer schema and
            // lost object information cannot pass the same structural digest.
            if (name != Name(item.Id) || SyncWire.Digest(body) != SyncWire.Digest(Wire.Encode(item)))
                throw new InvalidDataException("Alias document does not round-trip.");
            return item;
        }
    }

    internal enum Resolution { Separate, Linked, Competing, Cycle, UnknownTarget }

    internal sealed class AliasGraph
    {
        private readonly Dictionary<string, AliasEvent[]> heads = new Dictionary<string, AliasEvent[]>(StringComparer.Ordinal);

        internal AliasGraph(string space, IEnumerable<KeyValuePair<string, byte[]>> inventory)
        {
            var events = new Dictionary<string, AliasEvent>(StringComparer.Ordinal);
            var totals = new Dictionary<string, string>(StringComparer.Ordinal);
            long bytes = 0;
            int files = 0;
            foreach (var record in inventory)
            {
                if (++files > AliasWire.MaxEvents || record.Value == null ||
                    (bytes += record.Value.Length) > AliasWire.MaxInventory) throw new InvalidDataException("Inventory too large.");
                AliasEvent item = AliasWire.Read(space, record.Key, record.Value);
                string digest = SyncWire.Digest(record.Value);
                string prior;
                if (totals.TryGetValue(item.Id, out prior))
                {
                    if (prior != digest) throw new InvalidDataException("Immutable alias event changed.");
                    continue;
                }
                totals.Add(item.Id, digest);
                events.Add(item.Id, item);
            }

            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var outstanding = new Dictionary<string, int>(StringComparer.Ordinal);
            var ready = new Queue<string>();
            var notHeads = new HashSet<string>(StringComparer.Ordinal);
            foreach (AliasEvent item in events.Values)
            {
                outstanding.Add(item.Id, item.Parents.Length);
                if (item.Parents.Length == 0) ready.Enqueue(item.Id);
                foreach (string parentId in item.Parents)
                {
                    AliasEvent parent;
                    if (!events.TryGetValue(parentId, out parent) || parent.Legacy != item.Legacy)
                        throw new InvalidDataException("Missing or foreign parent.");
                    notHeads.Add(parentId);
                    List<string> following;
                    if (!children.TryGetValue(parentId, out following)) children.Add(parentId, following = new List<string>());
                    following.Add(item.Id);
                }
            }

            int visited = 0;
            while (ready.Count > 0)
            {
                string next = ready.Dequeue();
                visited++;
                List<string> following;
                if (children.TryGetValue(next, out following))
                    foreach (string id in following)
                    {
                        int remaining = outstanding[id] - 1;
                        outstanding[id] = remaining;
                        if (remaining == 0) ready.Enqueue(id);
                    }
            }
            if (visited != events.Count) throw new InvalidDataException("Cyclic alias-event graph.");
            foreach (var group in events.Values.Where(x => !notHeads.Contains(x.Id)).GroupBy(x => x.Legacy, StringComparer.Ordinal))
            {
                var ordered = group.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
                if (ordered.Length > AliasWire.MaxHeads) throw new InvalidDataException("Too many alias heads.");
                heads.Add(group.Key, ordered);
            }
        }

        internal bool HasConsistentTarget(string source, string target)
        {
            AliasEvent[] candidates;
            return heads.TryGetValue(source, out candidates) && candidates.All(x => x.Target == target);
        }

        internal bool HasConflicts
        { get { return heads.Values.Any(group => group.Skip(1).Any(e => e.Target != group[0].Target)); } }

        internal string[] HeadIds(string source)
        {
            AliasEvent[] candidates;
            return heads.TryGetValue(source, out candidates) ? candidates.Select(x => x.Id).ToArray() : new string[0];
        }

        internal string Effective(string source, ISet<string> knownIds, out Resolution resolution)
        {
            var chain = new HashSet<string>(StringComparer.Ordinal);
            // v1 cloud UUIDs are lowercase. Older/restored local journals can use
            // uppercase Guid text. Resolve by identity without rewriting the raw entry.
            string cursor = Rules.ValidId(source) ? source.ToLowerInvariant() : source;
            string origin = cursor;
            AliasEvent[] candidates;
            while (heads.TryGetValue(cursor, out candidates))
            {
                if (!chain.Add(cursor)) { resolution = Resolution.Cycle; return source; }
                string target = candidates[0].Target;
                if (candidates.Any(x => x.Target != target)) { resolution = Resolution.Competing; return source; }
                if (target == null) break;
                if (!StandardExercise.IsStandard(target) && !knownIds.Contains(target))
                { resolution = Resolution.UnknownTarget; return source; }
                cursor = target;
            }
            resolution = cursor == origin ? Resolution.Separate : Resolution.Linked;
            return resolution == Resolution.Separate ? source : cursor;
        }
    }
    // Build a read-only exercise view; neither an alias nor a display locale
    // mutates a workout entry. Prior cloud metadata is not imported into a new
    // binding: the caller selects only the retained/current scope and local choices.
    internal sealed class ExerciseAliasProjection
    {
        private readonly AliasGraph local, bound;
        private readonly Dictionary<string, string> names;
        private readonly HashSet<string> known;

        internal ExerciseAliasProjection(Journal journal, AliasGraph local, AliasGraph bound)
        {
            this.local = local; this.bound = bound;
            names = journal.Exercises.ToDictionary(x => x.Id, x => x.Name, StringComparer.OrdinalIgnoreCase);
            known = new HashSet<string>(names.Keys, StringComparer.OrdinalIgnoreCase);
        }

        internal string Resolve(string original)
        {
            Resolution a = Resolution.Separate, b = Resolution.Separate;
            string left = local == null ? original : local.Effective(original, known, out a);
            string right = bound == null ? original : bound.Effective(original, known, out b);
            if (a == Resolution.Competing || a == Resolution.UnknownTarget || a == Resolution.Cycle ||
                b == Resolution.Competing || b == Resolution.UnknownTarget || b == Resolution.Cycle ||
                (a == Resolution.Linked && b == Resolution.Linked && !String.Equals(left,right,StringComparison.OrdinalIgnoreCase)))
                return original;
            return a == Resolution.Linked ? left : right;
        }

        internal string Label(string effective, string previous, bool russian)
        {
            string normalized = effective.ToLowerInvariant(), name;
            if (StandardExercise.IsStandard(normalized)) return StandardExercise.Label(normalized, russian);
            return names.TryGetValue(effective, out name) ? name : previous;
        }
    }
}
