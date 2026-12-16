// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppShelf.Workouts
{
    // One point per local calendar day. Each contributing session and each row of
    // recorded sets remain separate in the detail view; no implied weight or volume.
    internal sealed class ProgressDay
    {
        internal readonly DateTime Day;
        internal readonly List<ProgressSession> Sessions = new List<ProgressSession>();
        internal long Reps { get { return Sessions.Sum(x => x.Reps); } }

        internal ProgressDay(DateTime day) { Day = day; }
    }

    internal sealed class ProgressSession
    {
        internal readonly string WorkoutId;
        internal readonly List<SetResult[]> Rows;
        internal long Reps { get { return Rows.SelectMany(x => x).Sum(x => (long)x.Reps); } }

        internal ProgressSession(string workoutId, List<SetResult[]> rows)
        {
            WorkoutId = workoutId;
            Rows = rows;
        }
    }

    internal sealed class WorkoutProgress
    {
        private readonly List<Workout> recent = new List<Workout>();
        internal readonly DateTime Start, End;
        internal readonly List<string> Names = new List<string>();
        internal int Count { get { return recent.Count; } }

        internal static string NameKey(string name)
        {
            return Regex.Replace((name ?? "").Trim(), @"\s+", " ");
        }

        internal WorkoutProgress(Journal saved, DateTime localToday)
        {
            End = localToday.Date;
            Start = End.AddDays(-29);
            List<Workout> others = new List<Workout>();
            foreach (Workout workout in saved.History())
            {
                DateTime day = Rules.Day(workout.LocalDate);
                (day >= Start && day <= End ? recent : others).Add(workout);
            }

            // Prefer a recently trained exercise, but let users inspect older names too.
            // Deleted workouts may leave catalog items: only saved historical names count.
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Workout workout in recent.Concat(others))
                foreach (Entry entry in workout.Entries)
                {
                    string key = NameKey(entry.NameAtTime);
                    if (key.Length > 0 && entry.Sets.Any(Recorded) && known.Add(key)) Names.Add(key);
                }
        }

        private static bool Recorded(SetResult set) { return set != null && set.Reps > 0; }

        internal List<ProgressDay> Series(string name)
        {
            string key = NameKey(name);
            SortedDictionary<DateTime, ProgressDay> days = new SortedDictionary<DateTime, ProgressDay>();
            foreach (Workout workout in recent)
            {
                List<SetResult[]> rows = new List<SetResult[]>();
                foreach (Entry entry in workout.Entries)
                {
                    if (!String.Equals(NameKey(entry.NameAtTime), key, StringComparison.OrdinalIgnoreCase)) continue;
                    SetResult[] sets = entry.Sets.Where(Recorded).ToArray();
                    if (sets.Length > 0) rows.Add(sets);
                }
                if (rows.Count == 0) continue;
                DateTime day = Rules.Day(workout.LocalDate);
                ProgressDay point;
                if (!days.TryGetValue(day, out point)) days.Add(day, point = new ProgressDay(day));
                point.Sessions.Add(new ProgressSession(workout.Id, rows));
            }
            return days.Values.ToList();
        }
    }

    internal enum StatsPeriod { Week, Month, Year, All }
    internal enum StatsMetric { SessionReps, SetReps, Weight }

    internal sealed class StatsPoint
    {
        internal readonly DateTime Date;
        internal readonly Workout Workout;
        internal readonly long Sets, Reps, BestSet;
        internal readonly int? WeightGrams;
        internal StatsPoint(DateTime date, Workout workout, IEnumerable<SetResult> entries)
        {
            Date = date; Workout = workout;
            foreach (SetResult entry in entries)
            {
                if (entry == null || entry.Reps < 1) continue;
                Sets++; Reps += entry.Reps; BestSet = Math.Max(BestSet, entry.Reps);
                if (entry.WeightGrams > 0 && (!WeightGrams.HasValue || entry.WeightGrams > WeightGrams))
                    WeightGrams = entry.WeightGrams;
            }
        }
        internal long? Value(StatsMetric kind)
        {
            if (kind == StatsMetric.Weight) return WeightGrams;
            return kind == StatsMetric.SetReps ? BestSet : Reps;
        }
    }

    internal sealed class StatsRecord
    {
        internal readonly long Value;
        internal readonly List<DateTime> Dates;
        internal StatsRecord(long value, List<DateTime> dates) { Value = value; Dates = dates; }
    }

    internal sealed class StatsSeries
    {
        internal readonly List<StatsPoint> Points;
        internal readonly long Sets, Reps;
        internal StatsSeries(List<StatsPoint> points)
        {
            Points = points; Sets = points.Sum(p => p.Sets); Reps = points.Sum(p => p.Reps);
        }
    }

    internal sealed class WorkoutStatistics
    {
        internal readonly DateTime Today;
        internal readonly int CurrentStreak, LongestStreak, TrainingDays;
        internal readonly List<string> Names = new List<string>();
        private readonly SortedDictionary<DateTime, List<Workout>> days = new SortedDictionary<DateTime, List<Workout>>();
        private readonly Dictionary<string, List<StatsPoint>> series =
            new Dictionary<string, List<StatsPoint>>(StringComparer.OrdinalIgnoreCase);

        internal WorkoutStatistics(Journal saved, DateTime localToday)
        {
            Today = localToday.Date;
            List<Workout> workouts = saved.Workouts.Where(w => Rules.Day(w.LocalDate) <= Today)
                .OrderBy(w => w.LocalDate, StringComparer.Ordinal)
                .ThenBy(w => Rules.RevisionKey(w.UpdatedAtUtc), StringComparer.Ordinal)
                .ThenBy(w => w.Id, StringComparer.Ordinal).ToList();
            foreach (Workout workout in workouts)
            {
                DateTime date = Rules.Day(workout.LocalDate);
                List<Workout> sameDay;
                if (!days.TryGetValue(date, out sameDay)) days.Add(date, sameDay = new List<Workout>());
                sameDay.Add(workout);
                // Group by the name shown when the set was recorded, not current
                // catalog text. Record each contributing session only once.
                foreach (var group in workout.Entries.GroupBy(e => WorkoutProgress.NameKey(e.NameAtTime),
                    StringComparer.OrdinalIgnoreCase))
                {
                    if (group.Key.Length == 0) continue;
                    StatsPoint point = new StatsPoint(date, workout, group.SelectMany(row => row.Sets));
                    if (point.Sets == 0) continue;
                    List<StatsPoint> values;
                    if (!series.TryGetValue(group.Key, out values))
                    {
                        series.Add(group.Key, values = new List<StatsPoint>());
                        Names.Add(group.Key);
                    }
                    values.Add(point);
                }
            }
            Names.Sort(delegate(string a, string b) {
                StatsPoint lastA = series[a][series[a].Count - 1], lastB = series[b][series[b].Count - 1];
                int date = lastB.Date.CompareTo(lastA.Date);
                if (date != 0) return date;
                int stamp = StringComparer.Ordinal.Compare(Rules.RevisionKey(lastB.Workout.UpdatedAtUtc),
                    Rules.RevisionKey(lastA.Workout.UpdatedAtUtc));
                return stamp == 0 ? StringComparer.OrdinalIgnoreCase.Compare(a, b) : stamp;
            });
            TrainingDays = days.Count;
            DateTime? previous = null;
            int streak = 0;
            foreach (DateTime date in days.Keys)
            {
                streak = previous.HasValue && (date - previous.Value).Days == 1 ? streak + 1 : 1;
                LongestStreak = Math.Max(LongestStreak, streak);
                previous = date;
            }
            if (previous.HasValue && (Today - previous.Value).Days <= 1) CurrentStreak = streak;
        }

        internal DateTime Start(StatsPeriod period)
        {
            switch (period)
            {
                case StatsPeriod.Week:
                    int offset = ((int)Today.DayOfWeek + 6) % 7;
                    return Today.AddDays(-Math.Min(offset, (Today - DateTime.MinValue).Days));
                case StatsPeriod.Month: return new DateTime(Today.Year, Today.Month, 1);
                case StatsPeriod.Year: return new DateTime(Today.Year, 1, 1);
                default: return DateTime.MinValue;
            }
        }

        internal int Count(StatsPeriod period)
        {
            DateTime start = Start(period);
            return days.Where(day => day.Key >= start).Sum(day => day.Value.Count);
        }

        internal IList<Workout> On(DateTime date)
        {
            List<Workout> values;
            return days.TryGetValue(date.Date, out values) ? (IList<Workout>)values : new Workout[0];
        }

        internal StatsSeries Exercise(string exercise, StatsPeriod period)
        {
            List<StatsPoint> values;
            DateTime start = Start(period);
            return new StatsSeries(series.TryGetValue(WorkoutProgress.NameKey(exercise), out values)
                ? values.Where(p => p.Date >= start).ToList() : new List<StatsPoint>());
        }

        internal StatsRecord Record(string exercise, StatsMetric metric)
        {
            List<StatsPoint> values;
            if (!series.TryGetValue(WorkoutProgress.NameKey(exercise), out values)) return null;
            long? high = values.Max(point => point.Value(metric));
            if (!high.HasValue) return null;
            return new StatsRecord(high.Value, values.Where(point => point.Value(metric) == high)
                .Select(point => point.Date).Distinct().ToList());
        }
    }

    // Explicit view choices only; no statistical counters or sessions on disk.
    [System.Runtime.Serialization.DataContract]
    internal sealed class StatsPreferences
    {
        [System.Runtime.Serialization.DataMember(Name = "exercise", EmitDefaultValue = false)]
        internal string Exercise;
        [System.Runtime.Serialization.DataMember(Name = "period", EmitDefaultValue = false)]
        internal string PeriodName;

        internal StatsPeriod Period
        {
            get
            {
                if (PeriodName == "Week") return StatsPeriod.Week;
                if (PeriodName == "Year") return StatsPeriod.Year;
                if (PeriodName == "All") return StatsPeriod.All;
                return StatsPeriod.Month;
            }
        }

        internal static StatsPreferences Read(string path)
        {
            try
            {
                var file = new System.IO.FileInfo(path);
                if (!file.Exists || file.Length > 4096) return new StatsPreferences();
                StatsPreferences value = Wire.Decode<StatsPreferences>(System.IO.File.ReadAllBytes(path), 256);
                if (value == null) return new StatsPreferences();
                if (value.Exercise != null && !Rules.ValidName(value.Exercise)) value.Exercise = null;
                return value;
            }
            catch (Exception error)
            {
                if (error is OutOfMemoryException) throw;
                return new StatsPreferences();
            }
        }

        internal void Write(string path)
        {
            string temporary = null;
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                temporary = path + "." + Rules.Id() + ".tmp";
                using (var stream = new System.IO.FileStream(temporary, System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write, System.IO.FileShare.None))
                {
                    byte[] bytes = Wire.Encode(this);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temporary, path, null);
                else System.IO.File.Move(temporary, path);
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            finally
            {
                try { if (temporary != null && System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary); }
                catch (System.IO.IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
