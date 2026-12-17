// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace AppShelf.Workouts
{
    // Keep additive v1 properties when an older editor rewrites a document.
    [DataContract]
    internal abstract class Extensible : IExtensibleDataObject
    {
        public ExtensionDataObject ExtensionData { get; set; }
    }

    [DataContract]
    internal sealed class Journal : Extensible
    {
        [DataMember(Name="schemaVersion", Order=1, IsRequired=true)] public int Version = 1;
        [DataMember(Name="exercises", Order=2, IsRequired=true)] public List<Exercise> Exercises = new List<Exercise>();
        [DataMember(Name="workouts", Order=3, IsRequired=true)] public List<Workout> Workouts = new List<Workout>();

        internal IEnumerable<Workout> History()
        {
            // The local training day is authoritative. A revision only breaks ties on that day.
            return Workouts.OrderByDescending(x => x.LocalDate, StringComparer.Ordinal)
                .ThenByDescending(x => Rules.RevisionKey(x.UpdatedAtUtc), StringComparer.Ordinal);
        }

        internal Workout Find(string id)
        {
            Workout found = Workouts.Find(x => x.Id == id);
            if (found == null) throw new Problem(Fault.Changed);
            return found;
        }

        // Copy-on-write: failed validation or I/O must not change the in-memory history.
        internal Journal Fork()
        {
            return new Journal { Exercises = new List<Exercise>(Exercises), Workouts = new List<Workout>(Workouts),
                ExtensionData = ExtensionData };
        }

        internal Journal Delete(string id)
        {
            Journal copy = Fork();
            copy.Workouts.Remove(Find(id));
            return copy;
        }

        internal Journal Save(Draft draft, DateTime utcNow, out string workoutId)
        {
            if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("UTC required.", "utcNow");
            if (draft.Rows.Count > Rules.MaxRows) throw new Problem(Fault.Rows);
            Journal copy = Fork();
            Workout previous = draft.EditingId == null ? null : Find(draft.EditingId);
            Workout saved = new Workout {
                Id = previous == null ? Rules.Id() : previous.Id,
                RestSeconds = Rules.ParseRest(draft.Rest),
                LocalDate = draft.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                UpdatedAtUtc = utcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                ExtensionData = previous == null ? null : previous.ExtensionData
            };
            for (int i = 0; i < draft.Rows.Count; i++)
            {
                DraftRow row = draft.Rows[i];
                if (row.Blank()) continue;
                string name = row.Name.Trim();
                if (!Rules.ValidName(name)) throw new Problem(Fault.Name, i);
                int count = row.Sets.FindLastIndex(s => s.HasInput()) + 1;
                if (count < 1 || count > Rules.MaxSets) throw new Problem(Fault.Sets, i, 0);
                Exercise exercise = ResolveIdentity(copy, row, name, i);
                Entry entry = new Entry { ExerciseId = exercise.Id, NameAtTime = name, ExtensionData = row.Extra };
                for (int j = 0; j < count; j++)
                {
                    DraftSet slot = row.Sets[j];
                    string value = slot.Reps.Trim();
                    if (value.Length == 0) throw new Problem(Fault.Gap, i, j);
                    int reps;
                    if (!Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out reps)
                        || reps < 1 || reps > Rules.MaxReps) throw new Problem(Fault.Reps, i, j);
                    entry.Sets.Add(new SetResult { Reps = reps, WeightGrams = Rules.Weight(slot.Weight, i, j),
                        ExtensionData = slot.Extra });
                }
                saved.Entries.Add(entry);
            }
            if (saved.Entries.Count == 0) throw new Problem(Fault.Empty);
            if (previous != null) copy.Workouts.Remove(previous);
            copy.Workouts.Insert(0, saved);
            workoutId = saved.Id;
            return copy;
        }

        private static Exercise ResolveIdentity(Journal copy, DraftRow row, string name, int index)
        {
            if (String.Equals(row.ChoiceName, name, StringComparison.Ordinal))
            {
                if (row.ChoiceId == null) return AddExercise(copy, Rules.Id(), name);
                Exercise selected = copy.Exercises.Find(x => String.Equals(x.Id, row.ChoiceId, StringComparison.OrdinalIgnoreCase));
                if (selected != null) return selected;
                if (StandardExercise.IsStandard(row.ChoiceId)) return AddExercise(copy, row.ChoiceId, name);
                throw new Problem(Fault.Changed, index);
            }
            Exercise original = copy.Exercises.Find(x => name == row.OriginalName &&
                String.Equals(x.Id, row.ExerciseId, StringComparison.OrdinalIgnoreCase));
            if (original != null) return original; // Editing old sets does not reinterpret a historical row.
            Exercise[] matches = copy.Exercises.Where(x => String.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length > 1 || StandardExercise.IsStandardLabel(name) ||
                (matches.Length == 1 && StandardExercise.IsStandard(matches[0].Id.ToLowerInvariant())))
                throw new Problem(Fault.ExerciseChoice, index, 0);
            return matches.Length == 1 ? matches[0] : AddExercise(copy, Rules.Id(), name);
        }

        private static Exercise AddExercise(Journal copy, string id, string name)
        {
            var result = new Exercise { Id = id, Name = name };
            copy.Exercises.Add(result);
            return result;
        }
    }

    [DataContract]
    internal sealed class Exercise : Extensible
    {
        [DataMember(Name="id", Order=1, IsRequired=true)] public string Id;
        [DataMember(Name="name", Order=2, IsRequired=true)] public string Name;
    }

    [DataContract]
    internal sealed class Workout : Extensible
    {
        [DataMember(Name="id", Order=1, IsRequired=true)] public string Id;
        [DataMember(Name="localDate", Order=2, IsRequired=true)] public string LocalDate;
        [DataMember(Name="updatedAtUtc", Order=3, IsRequired=true)] public string UpdatedAtUtc;
        [DataMember(Name="entries", Order=4, IsRequired=true)] public List<Entry> Entries = new List<Entry>();
        // Optional additive v1 field. Blank and an explicitly recorded 0:00 are distinct.
        [DataMember(Name="restSeconds", Order=5, EmitDefaultValue=false)] public int? RestSeconds;
    }

    [DataContract]
    internal sealed class Entry : Extensible
    {
        [DataMember(Name="exerciseId", Order=1, IsRequired=true)] public string ExerciseId;
        [DataMember(Name="nameAtTime", Order=2, IsRequired=true)] public string NameAtTime;
        [DataMember(Name="sets", Order=3, IsRequired=true)] public List<SetResult> Sets = new List<SetResult>();
    }

    [DataContract]
    internal sealed class SetResult : Extensible
    {
        [DataMember(Name="reps", Order=1, IsRequired=true)] public int Reps;
        [DataMember(Name="weightGrams", Order=2)] public int? WeightGrams;
    }

    internal enum Fault { Empty, Name, Rows, Sets, Gap, Reps, Weight, Day, Rest, Damaged, Version, Large, Changed, IO, ExerciseChoice }

    internal sealed class Problem : Exception
    {
        internal readonly Fault Fault;
        internal readonly int Row, Cell;
        internal Problem(Fault fault, int row = -1, int cell = -1) : base(fault.ToString())
        {
            Fault = fault; Row = row; Cell = cell;
        }
    }

    internal static class Rules
    {
        internal const int MaxRows = 40, MaxSets = 30, MaxName = 100, MaxReps = 9999, MaxGrams = 9999999;
        internal static string Id() { return Guid.NewGuid().ToString("D"); }
        internal static bool ValidId(string value)
        {
            Guid id;
            return value != null && value.Length == 36 && Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;
        }
        internal static bool ValidName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= MaxName && !name.Any(Char.IsControl);
        }
        internal const int MaxRest = 99 * 60 + 59;
        internal static int? ParseRest(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            Match match = Regex.Match(value.Trim(), @"\A([0-9]{1,2}):([0-5][0-9])\z");
            if (!match.Success) throw new Problem(Fault.Rest);
            return Int32.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * 60
                + Int32.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        internal static string FormatRest(int? seconds)
        {
            return !seconds.HasValue ? "" : (seconds.Value / 60).ToString(CultureInfo.InvariantCulture)
                + ":" + (seconds.Value % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        internal static int? Weight(string value, int row = -1, int set = -1)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string normalized = value.Trim().Replace(',', '.');
            decimal kg;
            if (!Regex.IsMatch(normalized, @"\A[0-9]{1,4}(?:\.[0-9]{1,3})?\z") ||
                !Decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out kg) ||
                kg <= 0m || kg * 1000m > MaxGrams)
                throw new Problem(Fault.Weight, row, set);
            return (int)(kg * 1000m);
        }
        internal static string Kg(int? grams, CultureInfo locale)
        {
            return grams.HasValue ? (grams.Value / 1000m).ToString("0.###", locale) : "";
        }
        internal static DateTime Day(string value)
        {
            DateTime d;
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                throw new Problem(Fault.Damaged);
            return d;
        }
        // Compare UTC instants to the full nanosecond precision of an Android Instant.
        // DateTime itself only supports 7 fractional digits, so never reserialize the original from it.
        internal static string RevisionKey(string value)
        {
            string fraction = value.Length > 20 ? value.Substring(20, value.Length - 21) : "";
            return value.Substring(0, 19) + fraction.PadRight(9, '0');
        }
        internal static DateTime Instant(string value)
        {
            DateTime utc;
            if (value == null || !Regex.IsMatch(value, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?Z\z") ||
                !DateTime.TryParse(value.Length > 28 ? value.Substring(0, 27) + "Z" : value,
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc))
                throw new Problem(Fault.Damaged);
            return utc;
        }
        internal static void Validate(Journal journal)
        {
            if (journal == null) throw new Problem(Fault.Damaged);
            if (journal.Version != 1) throw new Problem(Fault.Version);
            if (journal.Exercises == null || journal.Workouts == null) throw new Problem(Fault.Damaged);
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Exercise x in journal.Exercises)
                if (x == null || !ValidId(x.Id) || !ids.Add(x.Id) || !ValidName(x.Name))
                    throw new Problem(Fault.Damaged);
            HashSet<string> sessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Workout w in journal.Workouts)
            {
                if (w == null || !ValidId(w.Id) || !sessions.Add(w.Id) || w.Entries == null ||
                    w.RestSeconds < 0 || w.RestSeconds > MaxRest ||
                    w.Entries.Count < 1 || w.Entries.Count > MaxRows) throw new Problem(Fault.Damaged);
                Day(w.LocalDate); Instant(w.UpdatedAtUtc);
                foreach (Entry e in w.Entries)
                {
                    if (e == null || !ids.Contains(e.ExerciseId) || !ValidName(e.NameAtTime) ||
                        e.Sets == null || e.Sets.Count < 1 || e.Sets.Count > MaxSets) throw new Problem(Fault.Damaged);
                    foreach (SetResult s in e.Sets)
                        if (s == null || s.Reps < 1 || s.Reps > MaxReps || s.WeightGrams < 1 || s.WeightGrams > MaxGrams)
                            throw new Problem(Fault.Damaged);
                }
            }
        }
    }

    // Only the in-memory editable draft changes. Stored SetResult and wire v1
    // already carry the optional weight on each set; no migration is necessary.
    internal sealed class DraftSet
    {
        private string weight;
        internal string Reps;
        internal readonly ExtensionDataObject Extra;
        internal bool Carried { get; private set; }
        internal bool Unused { get; private set; }
        internal void Suggest(string previous)
        {
            if (!Unused) return;
            weight = previous ?? "";
            Carried = !String.IsNullOrWhiteSpace(weight);
            Unused = false;
        }
        internal string Weight
        {
            get { return weight; }
            set { weight = value ?? ""; Carried = false; Unused = false; }
        }
        internal DraftSet(string reps = "", string weight = "", ExtensionDataObject extra = null, bool carried = false)
        {
            Reps = reps;
            this.weight = weight;
            Extra = extra;
            Carried = carried && !String.IsNullOrWhiteSpace(weight);
            Unused = !carried && reps == "" && weight == "" && extra == null;
        }

        internal bool HasInput()
        {
            return !String.IsNullOrWhiteSpace(Reps) || (!Carried && !String.IsNullOrWhiteSpace(Weight));
        }
    }

    internal sealed class DraftRow
    {
        internal string Name = "";
        internal string ExerciseId, OriginalName;
        internal string ChoiceId { get; private set; }
        internal string ChoiceName { get; private set; }
        internal void ChooseExercise(string id, string name)
        {
            if ((id != null && !Rules.ValidId(id)) || !Rules.ValidName(name)) throw new ArgumentException("Exercise choice.");
            ChoiceId = id == null ? null : id.ToLowerInvariant();
            ChoiceName = name;
            Name = name;
        }
        internal void NameTyped(string value)
        {
            Name = value ?? "";
            if (!String.Equals(ChoiceName, Name.Trim(), StringComparison.Ordinal))
            { ChoiceId = null; ChoiceName = null; }
        }
        internal readonly List<DraftSet> Sets = new List<DraftSet>();
        internal ExtensionDataObject Extra;
        internal bool Blank()
        {
            return String.IsNullOrWhiteSpace(Name) && Sets.All(s => !s.HasInput());
        }
        internal void AppendSet()
        {
            if (Sets.Count >= Rules.MaxSets) throw new Problem(Fault.Sets);
            string kg = Sets.Count == 0 ? "" : Sets[Sets.Count - 1].Weight;
            Sets.Add(new DraftSet(weight: kg, carried: true));
        }
    }

    internal sealed class Draft
    {
        internal DateTime Day;
        internal string EditingId;
        internal string Rest = "";
        internal readonly List<DraftRow> Rows = new List<DraftRow>();
        internal const int InitialSets = 3;

        internal Draft(DateTime day, int blankRows = 4)
        {
            Day = day.Date;
            for (int i = 0; i < blankRows; i++) AddRow();
        }
        internal void AddRow()
        {
            if (Rows.Count >= Rules.MaxRows) throw new Problem(Fault.Rows);
            DraftRow row = new DraftRow();
            for (int i = 0; i < InitialSets; i++) row.Sets.Add(new DraftSet());
            Rows.Add(row);
        }
        internal bool RemoveSet(DraftRow row, int position)
        {
            int index = Rows.IndexOf(row);
            if (index < 0 || position < 0 || position >= row.Sets.Count ||
                String.IsNullOrWhiteSpace(row.Sets[position].Reps)) return false;
            int available = row.Sets.Count;
            // Move whole pairs, including their opaque origin. A typed weight is
            // still draft input even before the repetitions are supplied.
            var kept = row.Sets.Where((slot, i) => i != position && slot.HasInput()).ToArray();
            if (kept.Length == 0)
            {
                Rows.RemoveAt(index);
                if (Rows.Count == 0) AddRow();
                return true;
            }
            row.Sets.Clear();
            row.Sets.AddRange(kept);
            while (row.Sets.Count < available) row.Sets.Add(new DraftSet());
            return true;
        }

        internal static Draft Edit(Workout w, CultureInfo culture)
        {
            return From(w, Rules.Day(w.LocalDate), culture, false);
        }
        internal static Draft Repeat(Journal journal, DateTime today, CultureInfo culture)
        {
            Workout prior = journal.Workouts.OrderByDescending(x => x.LocalDate, StringComparer.Ordinal)
                .ThenByDescending(x => Rules.RevisionKey(x.UpdatedAtUtc), StringComparer.Ordinal)
                .ThenBy(x => x.Id.ToLowerInvariant(), StringComparer.Ordinal).FirstOrDefault();
            if (prior == null) throw new Problem(Fault.Empty);
            return From(prior, today, culture, true);
        }
        private static Draft From(Workout w, DateTime date, CultureInfo culture, bool repeat)
        {
            Draft draft = new Draft(date, 0) { EditingId = repeat ? null : w.Id, Rest = Rules.FormatRest(w.RestSeconds) };
            foreach (Entry e in w.Entries)
            {
                DraftRow row = new DraftRow { Name = e.NameAtTime, OriginalName = e.NameAtTime, ExerciseId = e.ExerciseId,
                    Extra = repeat ? null : e.ExtensionData };
                foreach (SetResult s in e.Sets)
                    row.Sets.Add(new DraftSet(s.Reps.ToString(CultureInfo.InvariantCulture), Rules.Kg(s.WeightGrams, culture),
                        repeat ? null : s.ExtensionData));
                while (row.Sets.Count < InitialSets) row.Sets.Add(new DraftSet());
                draft.Rows.Add(row);
            }
            return draft;
        }
    }
}
