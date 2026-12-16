// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppShelf.Workouts
{
    // Uses the same preapproved profile/space guard as the diary, but never
    // enumerates or writes workout or reminder records. Endpoint paths are
    // selected by the provider's distinct alias constructor, not by file input.
    internal sealed class ExerciseAliasTransfer
    {
        private readonly WorkoutEndpoint target;
        private readonly Func<bool> active;

        internal ExerciseAliasTransfer(WorkoutEndpoint endpoint, Func<bool> optedIn)
        { target = endpoint; active = optedIn; }

        private void Guard()
        {
            if (!active() || !target.Current()) throw new OperationCanceledException();
        }

        private void CheckSpace()
        {
            Guard();
            if (target.ReadSpace() != target.Space) throw new InvalidDataException("Unexpected exercise alias space.");
            Guard();
        }

        private sealed class Checked
        {
            internal readonly ExerciseAliasCacheFile File;
            internal readonly AliasEvent Event;
            internal readonly string Identity;
            internal readonly byte[] Body;
            internal Checked(string space, ExerciseAliasCacheFile file)
            {
                if (file == null || !AliasWire.IsName(file.Name) || file.Raw == null || file.Raw.Length > AliasWire.MaxBytes)
                    throw new InvalidDataException("Unexpected exercise alias object.");
                File = file;
                Body = SyncWire.Utf8.GetBytes(file.Raw);
                Event = AliasWire.Read(space, file.Name, Body);
                Identity = SyncWire.Digest(Body);
            }
        }

        private Dictionary<string, Checked> CheckedFiles(IEnumerable<ExerciseAliasCacheFile> source)
        {
            var result = new Dictionary<string, Checked>(StringComparer.Ordinal);
            int bytes = 0;
            foreach (ExerciseAliasCacheFile row in source)
            {
                if (result.Count >= AliasWire.MaxEvents) throw new InvalidDataException("Alias count.");
                var file = new Checked(target.Space, row);
                bytes += file.Body.Length;
                if (bytes > AliasWire.MaxInventory || result.ContainsKey(file.Event.Id))
                    throw new InvalidDataException("Exercise alias inventory mismatch.");
                result.Add(file.Event.Id, file);
            }
            return result;
        }

        private AliasGraph Graph(Dictionary<string, Checked> nodes)
        {
            return new AliasGraph(target.Space, nodes.Values.Select(x => new KeyValuePair<string, byte[]>(x.File.Name, x.Body)));
        }

        private Dictionary<string, Checked> Pull(Dictionary<string, Checked> required, bool allowMissing)
        {
            CheckSpace();
            target.OpenFolder(false);
            Guard();
            IList<string> names;
            try { names = target.List(); }
            catch (FileNotFoundException)
            {
                if (!allowMissing || required.Values.Any(x => x.File.Confirmed)) throw;
                CheckSpace();
                return new Dictionary<string, Checked>(StringComparer.Ordinal);
            }
            if (names == null || names.Count > AliasWire.MaxEvents) throw new InvalidDataException();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var files = new List<ExerciseAliasCacheFile>();
            int bytes = 0;
            foreach (string name in names)
            {
                if (!AliasWire.IsName(name) || !seen.Add(name)) throw new InvalidDataException("Unexpected exercise alias name.");
                Guard();
                string raw = target.Read(name);
                if (raw == null || raw.Length > AliasWire.MaxBytes ||
                    (bytes += SyncWire.Utf8.GetByteCount(raw)) > AliasWire.MaxInventory) throw new InvalidDataException();
                files.Add(new ExerciseAliasCacheFile { Name = name, Raw = raw, Confirmed = true });
            }
            var remote = CheckedFiles(files);
            foreach (var locked in required)
            {
                Checked observed;
                if (remote.TryGetValue(locked.Key, out observed) ? observed.Identity != locked.Value.Identity : locked.Value.File.Confirmed)
                    throw new InvalidDataException("Exercise alias inventory lost or changed an immutable object.");
            }
            Graph(remote); // Missing parents must not be healed by a local pending event.
            Guard();
            IList<string> after = target.List();
            if (after == null || after.Count != seen.Count || !seen.SetEquals(after))
                throw new InvalidDataException("Exercise alias inventory changed during read.");
            CheckSpace();
            return remote;
        }

        internal List<ExerciseAliasCacheFile> Exchange(ExerciseAliasStore state)
        {
            // Read-only/open-absent is allowed with no local change. A sibling
            // folder is created only if a local, protected explicit choice exists.
            if (state == null || !state.MatchesBinding(target)) throw new OperationCanceledException();
            var known = CheckedFiles(state.Snapshot());
            Graph(known);
            var remote = Pull(known, true);
            var merged = new Dictionary<string, Checked>(remote, StringComparer.Ordinal);
            foreach (var saved in known)
                if (!merged.ContainsKey(saved.Key)) merged.Add(saved.Key, saved.Value);
            Graph(merged);
            if (merged.Count != remote.Count)
            {
                CheckSpace();
                target.OpenFolder(true);
                var order = new HashSet<string>(remote.Keys, StringComparer.Ordinal);
                while (order.Count < merged.Count)
                {
                    KeyValuePair<string, Checked> next = merged.FirstOrDefault(x => !order.Contains(x.Key) &&
                        x.Value.Event.Parents.All(order.Contains));
                    if (next.Key == null) throw new InvalidDataException("Unresolved exercise alias upload order.");
                    CheckSpace();
                    target.Create(next.Value.File.Name, next.Value.File.Raw);
                    Guard();
                    var saved = new Checked(target.Space, new ExerciseAliasCacheFile {
                        Name = next.Value.File.Name, Raw = target.Read(next.Value.File.Name), Confirmed = true
                    });
                    if (saved.Identity != next.Value.Identity) throw new InvalidDataException("Exercise alias write did not round-trip.");
                    remote.Add(next.Key, saved);
                    order.Add(next.Key);
                }
                remote = Pull(remote, false);
            }
            return remote.Values.OrderBy(x => x.Event.Id, StringComparer.Ordinal).Select(x => x.File.Copy()).ToList();
        }
    }
}
