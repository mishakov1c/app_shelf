// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace AppShelf.Workouts
{
    // One immutable cloud event, never a copy of the account, device or whole local database.
    [DataContract]
    internal sealed class SyncEvent
    {
        [DataMember(Name="schemaVersion", Order=1, IsRequired=true)] public int Version = 1;
        [DataMember(Name="spaceId", Order=2, IsRequired=true)] public string SpaceId;
        [DataMember(Name="eventId", Order=3, IsRequired=true)] public string Id;
        [DataMember(Name="workoutId", Order=4, IsRequired=true)] public string WorkoutId;
        [DataMember(Name="parents", Order=5, IsRequired=true)] public string[] Parents;
        [DataMember(Name="workout", Order=6, IsRequired=true)] public Workout Workout;
    }

    internal static class SyncWire
    {
        internal const string DirectoryName = "workout-v1";
        internal const int MaxBytes = 1024 * 1024, MaxInventory = 16 * MaxBytes, MaxEvents = 4096, MaxHeads = 64;
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string Hash(byte[] bytes)
        {
            using (SHA256 h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static bool IsUuid(string value) { return Rules.ValidId(value) && value == value.ToLowerInvariant(); }
        internal static string Name(string id)
        {
            if (!IsUuid(id)) throw new InvalidDataException();
            return "phw1-" + id + ".json";
        }

        internal static bool IsName(string name)
        {
            return name != null && name.Length == 46 && name.StartsWith("phw1-", StringComparison.Ordinal) &&
                name.EndsWith(".json", StringComparison.Ordinal) && IsUuid(name.Substring(5, 36));
        }

        internal static void Validate(SyncEvent e, string space)
        {
            if (e == null || e.Version != 1 || !IsUuid(space) || e.SpaceId != space || !IsUuid(e.Id) ||
                !IsUuid(e.WorkoutId) || e.Parents == null || e.Parents.Length > MaxHeads ||
                (e.Parents.Length == 0 && e.Workout == null)) throw new InvalidDataException();
            for (int i = 0; i < e.Parents.Length; i++)
                if (!IsUuid(e.Parents[i]) || e.Parents[i] == e.Id ||
                    (i > 0 && String.CompareOrdinal(e.Parents[i - 1], e.Parents[i]) >= 0))
                    throw new InvalidDataException();
            if (e.Workout == null) return;
            if (e.Workout.Id != e.WorkoutId || e.Workout.Entries == null) throw new InvalidDataException();
            Journal one = new Journal();
            one.Workouts.Add(e.Workout);
            foreach (Entry entry in e.Workout.Entries)
            {
                if (entry == null || !IsUuid(entry.ExerciseId)) throw new InvalidDataException();
                AddExercise(one, entry);
            }
            Rules.Validate(one);
        }

        internal static void AddExercise(Journal journal, Entry entry)
        {
            if (!journal.Exercises.Any(x => String.Equals(x.Id, entry.ExerciseId, StringComparison.OrdinalIgnoreCase)))
                journal.Exercises.Add(new Exercise { Id = entry.ExerciseId, Name = entry.NameAtTime });
        }

        // The envelope has exactly six v1 keys (unknown envelope fields disappear on
        // typed encoding and therefore fail the round-trip check below). Workout,
        // entry and set extensions remain extensible and are never silently dropped.
        // Property order and JSON escape spelling are not identity. Arrays are ordered;
        // numbers retain their literal value. Reject duplicate keys, type hints, or any
        // unknown information that would disappear when converted to the local model.
        private static void Frame(StringBuilder output, string text)
        {
            output.Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(text);
        }

        private static string Canonical(XmlElement node, string path, bool optionalNulls)
        {
            string type = node.GetAttribute("type");
            if (node.HasAttribute("__type")) throw new InvalidDataException();
            StringBuilder result = new StringBuilder(type);
            if (type == "array")
            {
                foreach (XmlElement element in node.ChildNodes)
                    Frame(result, Canonical(element, path + "[]", optionalNulls));
            }
            else if (type == "object")
            {
                SortedDictionary<string,string> fields = new SortedDictionary<string,string>(StringComparer.Ordinal);
                foreach (XmlElement element in node.ChildNodes)
                {
                    string key = element.HasAttribute("item") ? element.GetAttribute("item") : element.LocalName;
                    if (fields.ContainsKey(key)) throw new InvalidDataException();
                    fields.Add(key, Canonical(element, path + "." + key, optionalNulls));
                }
                foreach (KeyValuePair<string,string> field in fields)
                {
                    if (optionalNulls && field.Value == "null" &&
                        ((path == ".workout" && field.Key == "restSeconds") ||
                        (path == ".workout.entries[].sets[]" && field.Key == "weightGrams"))) continue;
                    Frame(result, field.Key);
                    Frame(result, field.Value);
                }
            }
            else if (type == "number" || type == "string" || type == "boolean") Frame(result, node.InnerText);
            else if (type != "null") throw new InvalidDataException();
            return result.ToString();
        }

        internal static string Digest(byte[] bytes, bool optionalNulls = false, bool workout = false)
        {
            XmlDocument document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            XmlDictionaryReaderQuotas limits = new XmlDictionaryReaderQuotas {
                MaxDepth = 32, MaxStringContentLength = MaxBytes, MaxArrayLength = 262144,
                MaxBytesPerRead = 16384, MaxNameTableCharCount = 65536
            };
            using (XmlDictionaryReader reader = JsonReaderWriterFactory.CreateJsonReader(bytes, limits))
                document.Load(reader);
            return Hash(Utf8.GetBytes(Canonical(document.DocumentElement, workout ? ".workout" : "", optionalNulls)));
        }

        internal static string Payload(Workout item)
        {
            return item == null ? "deleted" : Digest(Wire.Encode(item), true, true);
        }
    }

    // Retain original wire text for retries. Event identity is strict (including explicit
    // null); when comparing two heads, omitted optional rest/weight and null are equivalent.
    internal sealed class CloudNode
    {
        internal readonly SyncEvent Event;
        internal readonly string Raw, Identity, Payload;
        internal readonly int Size;
        internal readonly bool Confirmed;
        internal string Name { get { return SyncWire.Name(Event.Id); } }

        internal CloudNode(string space, string name, string raw, bool confirmed)
        {
            if (!SyncWire.IsName(name) || String.IsNullOrEmpty(raw)) throw new InvalidDataException();
            byte[] data = SyncWire.Utf8.GetBytes(raw);
            Size = data.Length;
            if (Size > SyncWire.MaxBytes) throw new InvalidDataException();
            Event = Wire.Decode<SyncEvent>(data);
            SyncWire.Validate(Event, space);
            if (name != Name) throw new InvalidDataException();
            Identity = SyncWire.Digest(data);
            Raw = raw;
            byte[] written = Wire.Encode(Event);
            if (Identity != SyncWire.Digest(written) && SyncWire.Digest(data, true) != SyncWire.Digest(written, true))
                throw new InvalidDataException();
            Payload = SyncWire.Payload(Event.Workout);
            Confirmed = confirmed;
        }

        internal static CloudNode Next(string space, string workoutId, Workout item, IEnumerable<CloudNode> parents)
        {
            SyncEvent e = new SyncEvent { Id = Rules.Id(), SpaceId = space, WorkoutId = workoutId, Workout = item,
                Parents = parents.Select(x => x.Event.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray() };
            return new CloudNode(space, SyncWire.Name(e.Id), SyncWire.Utf8.GetString(Wire.Encode(e)), false);
        }
    }
}
