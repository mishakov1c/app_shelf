// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace AppShelf.Workouts
{
    internal static class Wire
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static DataContractJsonSerializer Serializer<T>()
        {
            return new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings {
                MaxItemsInObjectGraph = 1048576
            });
        }

        internal static byte[] Encode<T>(T value)
        {
            using (MemoryStream output = new MemoryStream())
            {
                Serializer<T>().WriteObject(output, value);
                return output.ToArray();
            }
        }

        internal static T Decode<T>(byte[] data, int maxText = 65536)
        {
            if (data.Length == 0) throw new InvalidDataException();
            Utf8.GetCharCount(data); // Never silently repair invalid text from disk.
            int start = 0, end = data.Length - 1;
            while (start < end && White(data[start])) start++;
            while (end > start && White(data[end])) end--;
            if (data[start] != '{' || data[end] != '}') throw new InvalidDataException();
            // The framework JSON reader can silently stop at the first closing brace.
            // Reject concatenated objects instead of discarding the unread tail on save.
            bool quoted = false;
            int depth = 0;
            for (int i = start; i <= end; i++)
            {
                byte c = data[i];
                if (quoted && c == '\\') { i++; continue; }
                if (c == '"') { quoted = !quoted; continue; }
                if (quoted) continue;
                if (c == '{' || c == '[') depth++;
                if (c == '}' || c == ']') depth--;
                if (depth > 32 || (depth <= 0 && i < end)) throw new InvalidDataException();
            }
            if (quoted || depth != 0) throw new InvalidDataException();
            XmlDictionaryReaderQuotas limits = new XmlDictionaryReaderQuotas {
                MaxDepth = 32, MaxStringContentLength = maxText, MaxArrayLength = 262144,
                MaxBytesPerRead = 16384, MaxNameTableCharCount = 65536
            };
            using (XmlDictionaryReader reader = JsonReaderWriterFactory.CreateJsonReader(
                data, 0, data.Length, Encoding.UTF8, limits, null))
            {
                T value = (T)Serializer<T>().ReadObject(reader);
                if (reader.MoveToContent() != XmlNodeType.None) throw new InvalidDataException();
                return value;
            }
        }

        private static bool White(byte b) { return b == 9 || b == 10 || b == 13 || b == 32; }
    }

    internal sealed class Storage
    {
        // Bound memory and disk usage by the encoded size. No backup or sync is implied.
        internal const int Limit = 4 * 1024 * 1024;
        private readonly string directory, path;
        private byte[] original;
        internal Journal Current { get; private set; }
        internal string Folder { get { return directory; } }

        internal bool IsCurrent()
        {
            byte[] disk = Read();
            return original == null ? disk == null : disk != null && original.SequenceEqual(disk);
        }

        internal Storage(string profileFolder)
        {
            directory = profileFolder;
            path = Path.Combine(directory, "journal.json");
            original = Read();
            Current = original == null ? new Journal() : Parse(original);
        }

        internal static Journal Parse(byte[] bytes)
        {
            if (bytes.Length > Limit) throw new Problem(Fault.Large);
            try
            {
                Journal journal = Wire.Decode<Journal>(bytes);
                Rules.Validate(journal);
                return journal;
            }
            catch (Problem) { throw; }
            catch (Exception ex)
            {
                if (ex is OutOfMemoryException) throw;
                throw new Problem(Fault.Damaged);
            }
        }

        private void RejectLinkedPaths()
        {
            if ((Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) ||
                (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new Problem(Fault.IO);
        }

        private byte[] Read()
        {
            try
            {
                RejectLinkedPaths();
                using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (f.Length > Limit) throw new Problem(Fault.Large);
                    byte[] bytes = new byte[(int)f.Length];
                    int p = 0;
                    while (p < bytes.Length)
                    {
                        int n = f.Read(bytes, p, bytes.Length - p);
                        if (n <= 0) throw new Problem(Fault.Changed);
                        p += n;
                    }
                    return bytes;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private FileStream WriterLock()
        {
            RejectLinkedPaths();
            Directory.CreateDirectory(directory);
            // Serialize cooperating writers and reject stale edits after another instance/restore.
            return new FileStream(Path.Combine(directory, "journal.write.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 256, FileOptions.DeleteOnClose);
        }

        private byte[] CheckedCurrent()
        {
            byte[] disk = Read();
            if (original == null ? disk != null : disk == null || !original.SequenceEqual(disk))
                throw new Problem(Fault.Changed);
            return disk;
        }

        // Alias decisions preserve the exact journal bytes under the same lock as
        // training edits. The callback is strictly local and must not perform I/O
        // to a provider or call another journal writer.
        internal void WithCurrentJournal(Action<byte[]> localWrite)
        {
            using (WriterLock()) localWrite(CheckedCurrent());
        }

        internal void Commit(Journal next)
        {
            CommitGuarded(next, null);
        }

        internal void CommitGuarded(Journal next, Action<byte[]> preserve)
        {
            Rules.Validate(next);
            byte[] data = Wire.Encode(next);
            if (data.Length > Limit) throw new Problem(Fault.Large);
            using (WriterLock())
            {
                byte[] disk = CheckedCurrent();
                // Under the same writer lock, after the stale-file check: the snapshot
                // must contain the exact old bytes, not a reserialized journal.
                if (preserve != null && disk != null && Current.Workouts.Count != 0) preserve(disk);
                string temp = Path.Combine(directory, "journal." + Rules.Id() + ".tmp");
                try
                {
                    using (FileStream file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(data, 0, data.Length);
                        file.Flush(true);
                    }
                    if (original == null) File.Move(temp, path);
                    else File.Replace(temp, path, null);
                    original = data;
                    Current = next;
                }
                finally
                {
                    // Cleanup only this attempt. Never delete or truncate the original as a fallback.
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
