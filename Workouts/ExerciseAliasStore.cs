// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace AppShelf.Workouts
{
    [DataContract]
    internal sealed class ExerciseAliasCacheFile
    {
        [DataMember(Name="name", Order=1, IsRequired=true)] internal string Name;
        [DataMember(Name="body", Order=2, IsRequired=true)] internal string Raw;
        [DataMember(Name="confirmed", Order=3, IsRequired=true)] internal bool Confirmed;

        internal ExerciseAliasCacheFile Copy()
        { return new ExerciseAliasCacheFile { Name = Name, Raw = Raw, Confirmed = Confirmed }; }
    }

    [DataContract]
    internal sealed class ExerciseAliasState
    {
        [DataMember(Name="version", Order=1, IsRequired=true)] internal int Version = 1;
        [DataMember(Name="spaceId", Order=2, IsRequired=true)] internal string Space;
        [DataMember(Name="binding", Order=3, IsRequired=true)] internal string Binding;
        [DataMember(Name="events", Order=4, IsRequired=true)] internal List<ExerciseAliasCacheFile> Events;
    }

    // Independent identity metadata. No token, endpoint, names, workout record or
    // receipt from another scope is written here. The ordinary journal is immutable
    // while alias decisions are recorded and older clients may continue to read it.
    internal sealed class ExerciseAliasStore
    {
        private const int StateLimit = AliasWire.MaxInventory * 2 + 4 * 1024 * 1024;
        internal const string BackupName = "before-exercise-aliases-v1.json";
        private readonly Storage journal;
        private readonly string file, space, binding;
        private byte[] original;
        private List<ExerciseAliasCacheFile> events;
        internal AliasGraph Graph { get; private set; }
        internal int Revision { get; private set; }

        internal ExerciseAliasStore(Storage journal, string space, string binding)
        {
            if (journal == null || !SyncWire.IsUuid(space) || !ValidBinding(binding))
                throw new ArgumentException("Exercise alias scope.");
            this.journal = journal; this.space = space; this.binding = binding;
            file = Path.Combine(journal.Folder, "exercise-aliases-v1-" + binding + ".json");
            original = Read(file, StateLimit);
            var state = original == null ? null : Wire.Decode<ExerciseAliasState>(original, AliasWire.MaxBytes * 2);
            if (original != null && (state == null || state.Version != 1 || state.Space != space ||
                state.Binding != binding || state.Events == null))
                throw new InvalidDataException("Unsupported exercise alias state.");
            events = state == null ? new List<ExerciseAliasCacheFile>() : state.Events;
            Graph = CreateGraph(events);
        }

        private static bool ValidBinding(string id)
        {
            return id == "local" || (id != null && id.Length == 64 &&
                id.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));
        }

        internal List<ExerciseAliasCacheFile> Snapshot() { return events.Select(x => x.Copy()).ToList(); }

        internal bool MatchesBinding(WorkoutEndpoint endpoint)
        { return endpoint != null && endpoint.AliasArea && space == endpoint.Space && binding == endpoint.Key; }

        internal void ApplyRemote(WorkoutEndpoint endpoint, int expectedRevision, List<ExerciseAliasCacheFile> snapshot, Func<bool> active)
        {
            if (Revision != expectedRevision) throw new Problem(Fault.Changed);
            if (!MatchesBinding(endpoint) || !active() || !endpoint.Current())
                throw new OperationCanceledException();
            AliasGraph updated = CreateGraph(snapshot);
            if (events.Count == snapshot.Count && events.Zip(snapshot, SameCache).All(x => x)) return;
            // A pause or rebind must invalidate the result before any local write.
            Commit(snapshot.Select(x => x.Copy()).ToList(), updated, delegate { return active() && endpoint.Current(); });
        }

        private static bool SameCache(ExerciseAliasCacheFile a, ExerciseAliasCacheFile b)
        { return a.Name == b.Name && a.Raw == b.Raw && a.Confirmed == b.Confirmed; }

        private AliasGraph CreateGraph(IEnumerable<ExerciseAliasCacheFile> next)
        {
            // A committed cache contains one exact record per event ID. Replays
            // are reduced before committing, not written as extra repeated records.
            var names = new HashSet<string>(StringComparer.Ordinal);
            return new AliasGraph(space, next.Select(e =>
            {
                if (e == null || e.Name == null || e.Raw == null || !names.Add(e.Name))
                    throw new InvalidDataException("Duplicate or invalid exercise alias cache entry.");
                return new KeyValuePair<string, byte[]>(e.Name, SyncWire.Utf8.GetBytes(e.Raw));
            }));
        }

        private HashSet<string> Known()
        { return new HashSet<string>(journal.Current.Exercises.Select(x => x.Id), StringComparer.OrdinalIgnoreCase); }

        // A user selects exact entities before calling this method. Spelling only
        // helps the UI suggest choices; it cannot create/transfer a mapping.
        internal bool RecordConfirmedChoice(string source, string target)
        {
            if (!Rules.ValidId(source) || (target != null && !Rules.ValidId(target)))
                throw new ArgumentException("An explicit exercise identity is required.");
            source = source.ToLowerInvariant();
            if (target != null) target = target.ToLowerInvariant();
            var known = Known();
            if (!known.Contains(source) || StandardExercise.IsStandard(source) || source == target ||
                (target != null && !StandardExercise.IsStandard(target) && !known.Contains(target)))
                throw new InvalidOperationException("Invalid exercise selection.");
            string[] parents = Graph.HeadIds(source);
            if ((target == null && parents.Length == 0) || Graph.HasConsistentTarget(source, target))
            {
                if (!journal.IsCurrent() || !Matches(Read(file, StateLimit))) throw new Problem(Fault.Changed);
                return false;
            }
            var e = new AliasEvent { Space = space, Id = Rules.Id(), Legacy = source, Parents = parents, Target = target };
            AliasWire.Validate(e, space);
            var snapshot = Snapshot();
            snapshot.Add(new ExerciseAliasCacheFile { Name = AliasWire.Name(e.Id), Raw = SyncWire.Utf8.GetString(Wire.Encode(e)) });
            AliasGraph merged = CreateGraph(snapshot);
            Resolution resolution;
            merged.Effective(source, known, out resolution);
            if (target != null && resolution != Resolution.Linked)
                throw new InvalidOperationException("Resolve the selected exercise's links first.");
            Commit(snapshot, merged);
            return true;
        }

        private static void RejectLink(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked alias storage.");
        }

        private static byte[] Read(string path, int limit)
        {
            RejectLink(Path.GetDirectoryName(path));
            RejectLink(path);
            if (Directory.Exists(path)) throw new IOException("Unexpected alias storage directory.");
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length > limit) throw new InvalidDataException("Alias storage too large.");
                    var bytes = new byte[(int)stream.Length];
                    int at = 0;
                    while (at < bytes.Length)
                    {
                        int read = stream.Read(bytes, at, bytes.Length - at);
                        if (read == 0) throw new IOException("Alias storage changed.");
                        at += read;
                    }
                    return bytes;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static void Write(string path, byte[] bytes, bool createOnly)
        {
            RejectLink(path);
            string temp = Path.Combine(Path.GetDirectoryName(path), "exercise-alias-" + Rules.Id() + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (createOnly || !File.Exists(path)) File.Move(temp, path);
                else File.Replace(temp, path, null, true);
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private void Preserve(byte[] current)
        {
            if (current == null || journal.Current.Workouts.Count == 0) return;
            string backup = Path.Combine(journal.Folder, BackupName);
            byte[] previous = Read(backup, Storage.Limit);
            if (previous == null)
            {
                Write(backup, current, true);
                byte[] saved = Read(backup, Storage.Limit);
                if (saved == null || !current.SequenceEqual(saved)) throw new IOException("Unverified exercise identity recovery copy.");
            }
            else if (Storage.Parse(previous).Workouts.Count == 0)
                throw new IOException("Unusable exercise identity recovery copy.");
        }

        private bool Matches(byte[] disk)
        { return original == null ? disk == null : disk != null && original.SequenceEqual(disk); }

        private void Commit(List<ExerciseAliasCacheFile> next, AliasGraph graph, Func<bool> currentBinding = null)
        {
            byte[] bytes = Wire.Encode(new ExerciseAliasState { Space = space, Binding = binding, Events = next });
            if (bytes.Length > StateLimit) throw new InvalidDataException("Alias state too large.");
            journal.WithCurrentJournal(delegate(byte[] diskJournal)
            {
                byte[] disk = Read(file, StateLimit);
                if (!Matches(disk)) throw new Problem(Fault.Changed);
                if (currentBinding != null && !currentBinding()) throw new OperationCanceledException();
                Preserve(diskJournal);
                if (currentBinding != null && !currentBinding()) throw new OperationCanceledException();
                Write(file, bytes, false);
            });
            original = bytes; events = next; Graph = graph; Revision++;
        }
    }
}
