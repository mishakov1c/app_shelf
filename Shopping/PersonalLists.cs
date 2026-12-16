// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace AppShelf.Shopping
{
    [DataContract]
    internal sealed class LocalItem
    {
        [DataMember] internal string Id, Title, Quantity;
        [DataMember] internal bool Purchased;
    }

    [DataContract]
    internal sealed class LocalList
    {
        [DataMember] internal string Id, Title;
        [DataMember] internal bool Collapsed;
        [DataMember] internal List<LocalItem> Items = new List<LocalItem>();
    }

    [DataContract]
    internal sealed class LocalBoard
    {
        [DataMember] internal int Version = 1;
        [DataMember] internal string SelectedId;
        [DataMember] internal List<LocalList> Lists = new List<LocalList>();
    }

    internal sealed class PersonalLists
    {
        private static readonly object Gate = new object();
        private static readonly DataContractJsonSerializer Codec = new DataContractJsonSerializer(typeof(LocalBoard));
        private const int MaxBytes = 4 * 1024 * 1024;
        private readonly string directory, file;

        internal PersonalLists(string privateProfile)
        {
            directory = Path.Combine(privateProfile, "ShoppingLists");
            file = Path.Combine(directory, "personal-v1.json");
        }

        internal static string Identity() { return Guid.NewGuid().ToString("D"); }
        internal static string Clean(string input, int limit, bool optional)
        {
            string value = (input ?? "").Trim();
            if (value.Length > limit || (!optional && value.Length == 0))
                throw new InvalidDataException("Invalid shopping text length.");
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (Char.IsControl(c) || (Char.IsSurrogate(c) &&
                    (!Char.IsHighSurrogate(c) || i + 1 >= value.Length || !Char.IsLowSurrogate(value[++i]))))
                    throw new InvalidDataException("Invalid shopping text.");
            }
            return value;
        }

        private static void CheckId(HashSet<string> seen, string id)
        {
            Guid parsed;
            if (!Guid.TryParseExact(id, "D", out parsed) || parsed == Guid.Empty ||
                parsed.ToString("D") != id || !seen.Add(id))
                throw new InvalidDataException("Invalid shopping ID.");
        }

        private static void Validate(LocalBoard board)
        {
            if (board == null || board.Version != 1 || board.Lists == null || board.Lists.Count > 100)
                throw new InvalidDataException("Invalid shopping profile.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool selection = String.IsNullOrEmpty(board.SelectedId);
            int count = 0;
            foreach (var list in board.Lists)
            {
                if (list == null || list.Items == null || Clean(list.Title, 100, false) != list.Title)
                    throw new InvalidDataException("Invalid shopping list.");
                CheckId(seen, list.Id);
                selection |= board.SelectedId == list.Id;
                foreach (var item in list.Items)
                {
                    if (++count > 5000 || item == null || Clean(item.Title, 100, false) != item.Title ||
                        Clean(item.Quantity, 40, true) != item.Quantity)
                        throw new InvalidDataException("Invalid shopping item.");
                    CheckId(seen, item.Id);
                }
            }
            if (!selection) throw new InvalidDataException("Unknown selected shopping list.");
        }

        private LocalBoard Read()
        {
            FileStream stream;
            try { stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
            catch (FileNotFoundException) { return new LocalBoard(); }
            catch (DirectoryNotFoundException) { return new LocalBoard(); }
            using (stream)
            {
                if (stream.Length == 0 || stream.Length > MaxBytes) throw new InvalidDataException("Invalid shopping profile size.");
                var loaded = (LocalBoard)Codec.ReadObject(stream);
                Validate(loaded);
                return loaded;
            }
        }

        internal LocalBoard Snapshot() { lock (Gate) return Read(); }

        internal LocalBoard Change(Action<LocalBoard> update)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                // Cross-process lease; contention fails closed, never overwrites a newer snapshot.
                using (new FileStream(Path.Combine(directory, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    var next = Read();
                    update(next);
                    Validate(next);
                    string temp = Path.Combine(directory, Identity() + ".tmp");
                    try
                    {
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            Codec.WriteObject(stream, next);
                            if (stream.Length > MaxBytes) throw new InvalidDataException("Shopping profile limit.");
                            stream.Flush(true);
                        }
                        if (File.Exists(file)) File.Replace(temp, file, null);
                        else File.Move(temp, file);
                        return next;
                    }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
            }
        }

        internal static void Move<T>(List<T> order, T item, T anchor, bool after)
        {
            if (EqualityComparer<T>.Default.Equals(item, anchor) || !order.Contains(item) || !order.Contains(anchor)) return;
            order.Remove(item);
            order.Insert(order.IndexOf(anchor) + (after ? 1 : 0), item);
        }
    }
}
