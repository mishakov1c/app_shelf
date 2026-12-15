// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace AppShelf.Workouts
{
    [DataContract]
    internal sealed class SyncChoice
    {
        [DataMember(Name="version", IsRequired=true)] public int Version = 1;
        [DataMember(Name="enabled", IsRequired=true)] public bool Enabled;
        [DataMember(Name="binding", IsRequired=true)] public string Key;
        [DataMember(Name="spaceId", IsRequired=true)] public string Space;
        [DataMember(Name="provider", IsRequired=true)] public string Provider;

        internal void Validate()
        {
            if (Version != 1 || Key == null || Key.Length != 64 || Key.Any(c => "0123456789abcdef".IndexOf(c) < 0) ||
                !SyncWire.IsUuid(Space) || (Provider != "webdav" && Provider != "yandex")) throw new InvalidDataException();
        }
    }

    [DataContract]
    internal sealed class CachedEvent
    {
        [DataMember(Name="name", IsRequired=true)] public string Name;
        [DataMember(Name="body", IsRequired=true)] public string Body;
        [DataMember(Name="confirmed", IsRequired=true)] public bool Confirmed;
    }

    [DataContract]
    internal sealed class SyncSnapshot
    {
        [DataMember(Name="version", IsRequired=true)] public int Version = 1;
        [DataMember(Name="binding", IsRequired=true)] public string Key;
        [DataMember(Name="spaceId", IsRequired=true)] public string Space;
        [DataMember(Name="events", IsRequired=true)] public List<CachedEvent> Events;
        [DataMember(Name="lastSuccessUtc")] public string Last;
        [DataMember(Name="before", IsRequired=true)] public string Before;
        [DataMember(Name="after", IsRequired=true)] public string After;
    }

    internal sealed class ImportCopyException : IOException { }

    // Private to the workout profile. No passwords, tokens or reminder histories here.
    // Scope files are retained across opt-out; a different account starts a new graph.
    internal sealed class SyncVault
    {
        private const int StateLimit = 48 * SyncWire.MaxBytes;
        private readonly Storage storage;
        private readonly string preference;
        private string statePath, preferenceHash, stateHash;
        internal SyncChoice Choice { get; private set; }
        internal SyncGraph Graph { get; private set; }
        internal string Last { get; private set; }
        internal bool Enabled { get { return Choice != null && Choice.Enabled; } }

        // The settings page needs only the tiny opt-in record. Do not open the
        // journal or its graph, create lock files, or recover pending writes here.
        internal static SyncChoice InspectChoice(string folder)
        {
            byte[] data = Read(Path.Combine(folder, "cloud-v1.json"), 2048);
            if (data == null) return null;
            var choice = Wire.Decode<SyncChoice>(data);
            choice.Validate();
            return choice;
        }

        internal SyncVault(Storage source)
        {
            storage = source;
            preference = Path.Combine(source.Folder, "cloud-v1.json");
            byte[] data = Read(preference, 2048);
            preferenceHash = Hash(data);
            if (data == null) return;
            Choice = Wire.Decode<SyncChoice>(data);
            Choice.Validate();
            if (Enabled)
                using (Lock()) { CheckPreference(); Load(Choice); }
        }

        private static string Hash(byte[] value) { return value == null ? "" : SyncWire.Hash(value); }
        private static string Fingerprint(Journal value) { return Hash(Wire.Encode(value)); }

        private static void RejectLink(string file)
        {
            if ((Directory.Exists(file) || File.Exists(file)) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected linked sync path.");
        }

        private static byte[] Read(string file, int maximum)
        {
            RejectLink(Path.GetDirectoryName(file));
            RejectLink(file);
            try
            {
                using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (f.Length <= 0 || f.Length > maximum) throw new InvalidDataException();
                    byte[] data = new byte[(int)f.Length];
                    int p = 0;
                    while (p < data.Length)
                    {
                        int n = f.Read(data, p, data.Length - p);
                        if (n <= 0) throw new EndOfStreamException();
                        p += n;
                    }
                    return data;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private FileStream Lock()
        {
            RejectLink(storage.Folder);
            Directory.CreateDirectory(storage.Folder);
            string file = Path.Combine(storage.Folder, "cloud.write.lock");
            RejectLink(file);
            return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 256, FileOptions.DeleteOnClose);
        }

        private static void Promote(string temp, string target)
        {
            RejectLink(target);
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }

        private static void Write(string file, byte[] bytes, bool createOnly = false)
        {
            if (bytes.Length > StateLimit) throw new InvalidDataException();
            // Do not append another GUID to the account hash and .pending suffix:
            // a valid state path can otherwise exceed MAX_PATH in a normal profile.
            // Keep the new file on the same volume for atomic promotion.
            string temp = Path.Combine(Path.GetDirectoryName(file), "cloud." + Rules.Id() + ".tmp");
            try
            {
                using (FileStream f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush(true);
                }
                if (createOnly) File.Move(temp, file); // Never replace an existing recovery copy.
                else Promote(temp, file);
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // Local only. One immutable copy for the first actual inbound change per
        // binding (not the first upload). A switch must not reuse another account's
        // snapshot. An interrupted attempt can safely reuse a completed copy.
        private void PreserveBeforeImport(byte[] original)
        {
            try
            {
                Choice.Validate();
                string path = Path.Combine(storage.Folder, "before-sync-" + Choice.Key + ".json");
                byte[] saved = Read(path, Storage.Limit);
                if (saved == null) Write(path, original, true);
                else if (Storage.Parse(saved).Workouts.Count == 0) throw new InvalidDataException();
            }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException) throw;
                throw new ImportCopyException();
            }
        }

        private void CheckPreference()
        {
            if (Hash(Read(preference, 2048)) != preferenceHash || !storage.IsCurrent()) throw new Problem(Fault.Changed);
        }

        private static SyncSnapshot Decode(byte[] data, SyncChoice binding)
        {
            SyncSnapshot frame = Wire.Decode<SyncSnapshot>(data, SyncWire.MaxBytes * 2);
            if (frame == null || frame.Version != 1 || frame.Key != binding.Key || frame.Space != binding.Space ||
                frame.Events == null || frame.Events.Count > SyncWire.MaxEvents) throw new InvalidDataException();
            if (frame.Last != null) Rules.Instant(frame.Last);
            return frame;
        }

        private void Load(SyncChoice binding)
        {
            string target = Path.Combine(storage.Folder, "cloud-" + binding.Key + ".json");
            string pending = target + ".pending";
            byte[] transition = Read(pending, StateLimit);
            byte[] data = Read(target, StateLimit);
            bool adopt = false;
            if (transition != null)
            {
                // A crash between journal replacement and state promotion must neither
                // drop an offline deletion nor publish an edit which was never committed.
                SyncSnapshot proposed = Decode(transition, binding);
                string now = Fingerprint(storage.Current);
                if (now == proposed.After) { adopt = true; data = transition; }
                else if (now != proposed.Before) throw new Problem(Fault.Changed);
            }
            SyncSnapshot frame = data == null ? null : Decode(data, binding);
            var events = frame == null ? new List<CachedEvent>() : frame.Events;
            var graph = new SyncGraph(binding.Space, events.Select(e => new CloudNode(binding.Space, e.Name, e.Body, e.Confirmed)));
            if (adopt) Promote(pending, target);
            else if (transition != null) File.Delete(pending);
            statePath = target;
            stateHash = Hash(data);
            Graph = graph;
            Last = frame == null ? null : frame.Last;
        }

        internal void Set(SyncChoice choice)
        {
            choice.Validate();
            using (Lock())
            {
                CheckPreference();
                if (Enabled && choice.Enabled && choice.Key != Choice.Key) throw new InvalidOperationException();
                byte[] bytes = Wire.Encode(choice);
                if (choice.Enabled) Load(choice);
                Write(preference, bytes);
                preferenceHash = Hash(bytes);
                Choice = choice;
                if (!Enabled) { Graph = null; Last = null; }
            }
        }

        internal bool Active(string key)
        {
            return Enabled && Choice.Key == key && preferenceHash == Hash(Read(preference, 2048));
        }

        // All local events, including explicit tombstones and conflict resolutions,
        // are durable before upload. A normal edit does not need a network connection.
        internal void Edit(Journal next, string id, bool deletion)
        {
            if (!Enabled) { storage.Commit(next); return; }
            SyncGraph changed = Graph.Record(id, deletion ? null : next.Find(id));
            Save(next, changed, false, false);
        }

        // Incoming projections include the result of an explicit conflict choice.
        internal void Commit(Journal next, SyncGraph graph, bool success)
        {
            Save(next, graph, success, true);
        }

        private void Save(Journal next, SyncGraph graph, bool success, bool incoming)
        {
            if (!Enabled || graph.Space != Choice.Space) throw new InvalidOperationException();
            Rules.Validate(next);
            var frame = new SyncSnapshot {
                Key = Choice.Key, Space = Choice.Space,
                Last = success ? DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : Last,
                Before = Fingerprint(storage.Current), After = Fingerprint(next),
                Events = graph.Nodes.Select(n => new CachedEvent { Name = n.Name, Body = n.Raw, Confirmed = n.Confirmed }).ToList()
            };
            byte[] bytes = Wire.Encode(frame);
            using (Lock())
            {
                CheckPreference();
                if (Hash(Read(statePath, StateLimit)) != stateHash || File.Exists(statePath + ".pending")) throw new Problem(Fault.Changed);
                if (frame.Before == frame.After) Write(statePath, bytes);
                else
                {
                    string pending = statePath + ".pending";
                    Write(pending, bytes);
                    try
                    {
                        if (incoming) storage.CommitGuarded(next, PreserveBeforeImport);
                        else storage.Commit(next);
                    }
                    catch
                    {
                        // Only remove this attempt if no replacement happened.
                        if (storage.IsCurrent() && Fingerprint(storage.Current) == frame.Before) File.Delete(pending);
                        throw;
                    }
                    Promote(pending, statePath);
                }
                stateHash = Hash(bytes);
                Graph = graph;
                Last = frame.Last;
            }
        }
    }
}
