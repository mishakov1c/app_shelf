// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Xml;

namespace AppShelf.Workouts
{
    internal static class CloudProvider
    {
        // Borrow just the confirmed binding under AppShelf's active-profile
        // lock. Opening SQLite read-only here avoids coupling the reminder
        // store or its schema to the journal. No reminder rows are read.
        private static Tuple<string,string> Binding()
        {
            return ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
            {
                string space = store.ReadSyncBinding();
                if (String.IsNullOrEmpty(space)) return null;
                string path = new ReminderProfileTransition(ConfigStore.DirectoryPath).DatabasePath;
                using (var db = new ReminderSqlConnection(path, 1))
                using (var read = db.Prepare("SELECT b.space_id,c.device_id FROM sync_connection b " +
                    "JOIN sync_clock c ON c.id=b.id WHERE b.id=1"))
                {
                    if (!read.Next() || read.StringValue(0) != space) return null;
                    return Tuple.Create(space, read.StringValue(1));
                }
            });
        }

        internal static WorkoutEndpoint Selected() { return SelectedArea(false); }
        internal static WorkoutEndpoint SelectedAliases() { return SelectedArea(true); }

        private static WorkoutEndpoint SelectedArea(bool aliases)
        {
            ReminderSyncSettings selected = ReminderSyncSettings.Load();
            if (selected == null || !selected.IsConfigured ||
                (selected.Provider != "webdav" && selected.Provider != "yandex")) return null;
            var binding = Binding();
            if (binding == null || !SyncWire.IsUuid(binding.Item1) || !SyncWire.IsUuid(binding.Item2)) return null;
            string space = binding.Item1;
            string profile = ConfigStore.DirectoryPath;
            string identity = WorkoutEndpoint.BindingIdentity(selected.FolderUrl, selected.Username,
                binding.Item2, selected.ProtectedPassword);
            IReminderSyncObjectStore parent = null, child = null;
            return new WorkoutEndpoint(selected.Provider, space, identity,
                delegate
                {
                    ReminderSyncSettings live = ReminderSyncSettings.Load();
                    return profile == ConfigStore.DirectoryPath && live != null && live.IsConfigured && live.Provider == selected.Provider &&
                        live.FolderUrl == selected.FolderUrl && live.Username == selected.Username &&
                        live.ProtectedPassword == selected.ProtectedPassword && binding.Equals(Binding());
                },
                delegate
                {
                    if (parent == null) parent = selected.CreateStore();
                    return ReminderSyncSpace.Decode(parent.Read(ReminderSyncSpace.ObjectName)).SpaceId;
                },
                delegate(bool first)
                {
                    child = aliases ? WorkoutFolder.OpenAliases(selected, first) : WorkoutFolder.Open(selected, first);
                },
                delegate { return child.ListNames(); },
                delegate(string name) { return child.Read(name); },
                delegate(string name, string body) { child.CreateIfAbsent(name, body); }, aliases);
        }
    }

    // The existing parent stores intentionally only address the reminder marker
    // and ph1 files. Keep those permissions unchanged: the journal implements
    // the same AppShelf object-store interface *only* for its own subfolder.
    internal sealed class WorkoutFolder : IReminderSyncObjectStore
    {
        private const string Api = "https://cloud-api.yandex.net/v1/disk/resources";
        private const string Xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>";
        private readonly Uri dav;
        private readonly string disk, authorization;
        private readonly bool aliases;
        private readonly Func<HttpWebRequest,byte[],int,int[],byte[]> send;
        private int ObjectLimit { get { return aliases ? AliasWire.MaxBytes : SyncWire.MaxBytes; } }

        internal static IReminderSyncObjectStore Open(ReminderSyncSettings settings, bool first)
        {
            return new WorkoutFolder(settings, first, Send, false);
        }

        internal static IReminderSyncObjectStore OpenAliases(ReminderSyncSettings settings, bool first)
        {
            return new WorkoutFolder(settings, first, Send, true);
        }

        // Separate request construction from I/O so the complete provider
        // routes can be exercised with a recording transport and no network.
        internal WorkoutFolder(ReminderSyncSettings settings, bool first, Func<HttpWebRequest,byte[],int,int[],byte[]> send)
            : this(settings, first, send, false) { }

        internal WorkoutFolder(ReminderSyncSettings settings, bool first, Func<HttpWebRequest,byte[],int,int[],byte[]> send, bool aliases)
        {
            // Use the ordinary provider's credential, TLS and folder validation,
            // even for a request made independently of a marker read.
            settings.CreateStore();
            this.send = send; this.aliases = aliases;
            string collection = aliases ? AliasWire.DirectoryName : SyncWire.DirectoryName;
            if (settings.Provider == "webdav")
            {
                dav = new Uri(new Uri(settings.FolderUrl.Trim()).AbsoluteUri.TrimEnd('/') + "/" + collection + "/");
                authorization = "Basic " + Convert.ToBase64String(SyncWire.Utf8.GetBytes(settings.Username + ":" + settings.Password));
                if (first) Request(dav, "MKCOL", new byte[0], 0, true, 201, 405);
            }
            else if (settings.Provider == "yandex")
            {
                disk = settings.FolderUrl + "/" + collection;
                authorization = "OAuth " + settings.Password;
                if (first) Request(new Uri(Api + "?path=" + Uri.EscapeDataString(disk)), "PUT",
                    new byte[0], 0, true, 201, 409);
            }
            else throw new InvalidDataException();
            // Folder-exists responses are provisional: inventory must verify the
            // actual collection before a single object can be published.
        }

        private byte[] Request(Uri url, string method, byte[] body, int limit, bool authenticate, params int[] expected)
        {
            if (url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
                throw new InvalidDataException();
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 30000;
            if (authenticate) request.Headers.Add("Authorization", authorization);
            if (method == "PROPFIND")
            {
                request.Headers.Add("Depth", "1");
                request.ContentType = request.Accept = "application/xml";
            }
            if (body != null)
            {
                if (body.Length > ObjectLimit) throw new InvalidDataException();
                request.ContentLength = body.Length;
                if (method == "PUT" && body.Length > 0)
                {
                    if (dav != null) request.Headers.Add("If-None-Match", "*");
                    request.ContentType = "application/json";
                }
            }
            return send(request, body, limit, expected);
        }

        private static byte[] Send(HttpWebRequest request, byte[] body, int limit, int[] expected)
        {
            if (body != null && body.Length > 0)
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            HttpWebResponse response;
            try { response = (HttpWebResponse)request.GetResponse(); }
            catch (WebException failure)
            {
                response = failure.Response as HttpWebResponse;
                if (response == null) throw new IOException("Cloud request failed.");
            }
            using (response)
            {
                int status = (int)response.StatusCode;
                if (Array.IndexOf(expected, status) < 0) throw new IOException("Unexpected cloud response.");
                if (limit == 0 || status == 409 || status == 404) return null;
                if (response.ContentLength > limit) throw new InvalidDataException();
                using (var source = response.GetResponseStream())
                using (var result = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (result.Length + count > limit) throw new InvalidDataException();
                        result.Write(buffer, 0, count);
                    }
                    if (response.ContentLength >= 0 && result.Length != response.ContentLength) throw new IOException();
                    return result.ToArray();
                }
            }
        }

        private bool ValidName(string name) { return aliases ? AliasWire.IsName(name) : SyncWire.IsName(name); }

        private Uri ObjectUrl(string name)
        {
            if (dav == null || !ValidName(name)) throw new InvalidDataException();
            return new Uri(dav, name);
        }

        private string LinkRequest(string operation, string name, string extra)
        {
            if (disk == null || !ValidName(name)) throw new InvalidDataException();
            return Api + "/" + operation + "?path=" + Uri.EscapeDataString(disk + "/" + name) +
                (extra == null ? "" : "&" + extra);
        }

        private Uri ContentUrl(string name, bool upload)
        {
            string link = upload ? LinkRequest("upload", name, "overwrite=false") : LinkRequest("download", name, null);
            byte[] data = Request(new Uri(link), "GET", null, 64 * 1024, true, upload ? new [] { 200, 409 } : new [] { 200 });
            if (data == null && upload) return null; // Existing object; the caller checks its contents.
            var info = Wire.Decode<ReminderYandexLink>(data);
            Uri uri;
            if (info == null || info.Method != (upload ? "PUT" : "GET") || info.Templated ||
                !Uri.TryCreate(info.Href, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                !(uri.Host.EndsWith(".yandex.ru", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.net", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.com", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException();
            return uri;
        }

        public string Read(string name)
        {
            Uri url = dav != null ? ObjectUrl(name) : ContentUrl(name, false);
            return SyncWire.Utf8.GetString(Request(url, "GET", null, ObjectLimit, dav != null, 200));
        }

        public void CreateIfAbsent(string name, string content)
        {
            byte[] body = SyncWire.Utf8.GetBytes(content);
            if (body.Length == 0 || body.Length > ObjectLimit) throw new InvalidDataException();
            if (dav != null) Request(ObjectUrl(name), "PUT", body, 0, true, 201, 412);
            else
            {
                Uri url = ContentUrl(name, true);
                if (url != null) Request(url, "PUT", body, 0, false, 201, 202, 409);
            }
        }

        public IList<string> ListNames()
        {
            var names = new List<string>();
            if (dav == null) ListDisk(names);
            else ListDav(names);
            names.Sort(StringComparer.Ordinal);
            return names.AsReadOnly();
        }

        private void Add(List<string> names, string name, bool file)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new InvalidDataException();
            if (!aliases && !name.StartsWith("ph", StringComparison.OrdinalIgnoreCase)) return;
            if (!file || !ValidName(name) || names.Count >= (aliases ? AliasWire.MaxEvents : SyncWire.MaxEvents)) throw new InvalidDataException();
            names.Add(name);
        }

        private void ListDisk(List<string> names)
        {
            int offset = 0, total = -1;
            do
            {
                string address = Api + "?path=" + Uri.EscapeDataString(disk) + "&limit=100&offset=" +
                    offset.ToString(CultureInfo.InvariantCulture) + "&sort=name";
                byte[] data = Request(new Uri(address), "GET", null, SyncWire.MaxBytes, true,
                    aliases && offset == 0 ? new[] { 200, 404 } : new[] { 200 });
                if (data == null && aliases && offset == 0) throw new FileNotFoundException("Exercise alias collection is missing.");
                var page = Wire.Decode<ReminderYandexList>(data);
                if (page == null || page.Type != "dir" || page.Embedded == null || page.Embedded.Offset != offset ||
                    page.Embedded.Total < 0 || page.Embedded.Total > (aliases ? AliasWire.MaxEvents : 2 * SyncWire.MaxEvents) ||
                    (total != -1 && total != page.Embedded.Total) || page.Embedded.Items == null ||
                    page.Embedded.Items.Length > 100) throw new InvalidDataException();
                total = page.Embedded.Total;
                offset += page.Embedded.Items.Length;
                if (offset > total || (offset < total && page.Embedded.Items.Length == 0)) throw new InvalidDataException();
                foreach (var item in page.Embedded.Items)
                {
                    if (item == null) throw new InvalidDataException();
                    Add(names, item.Name, item.Type == "file");
                }
            } while (offset < total);
        }

        private void ListDav(List<string> names)
        {
            byte[] data = Request(dav, "PROPFIND", SyncWire.Utf8.GetBytes(Xml), 8 * SyncWire.MaxBytes, true,
                aliases ? new[] { 207, 404 } : new[] { 207 });
            if (data == null && aliases) throw new FileNotFoundException("Exercise alias collection is missing.");
            var document = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var stream = new MemoryStream(data))
            using (var reader = XmlReader.Create(stream, settings)) document.Load(reader);
            var ns = new XmlNamespaceManager(document.NameTable);
            ns.AddNamespace("d", "DAV:");
            bool folderSeen = false;
            string root = Uri.UnescapeDataString(dav.AbsolutePath).TrimEnd('/');
            foreach (XmlNode entry in document.SelectNodes("/d:multistatus/d:response", ns))
            {
                XmlNode href = entry.SelectSingleNode("d:href", ns);
                XmlNode kind = entry.SelectSingleNode("d:propstat/d:prop/d:resourcetype", ns);
                XmlNode status = entry.SelectSingleNode("d:status", ns) ?? entry.SelectSingleNode("d:propstat/d:status", ns);
                if (href == null || kind == null || status == null) throw new InvalidDataException();
                string[] words = status.InnerText.Split(new [] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                Uri resolved;
                if (words.Length < 2 || words[1] != "200" || !Uri.TryCreate(dav, href.InnerText.Trim(), out resolved) ||
                    resolved.Scheme != dav.Scheme || resolved.Host != dav.Host || resolved.Port != dav.Port ||
                    resolved.UserInfo.Length != 0 || resolved.Query.Length != 0 || resolved.Fragment.Length != 0)
                    throw new InvalidDataException();
                bool isFolder = kind.SelectSingleNode("d:collection", ns) != null;
                string path = Uri.UnescapeDataString(resolved.AbsolutePath).TrimEnd('/');
                if (path == root)
                {
                    if (!isFolder || folderSeen) throw new InvalidDataException();
                    folderSeen = true;
                    continue;
                }
                if (!path.StartsWith(root + "/", StringComparison.Ordinal)) throw new InvalidDataException();
                string name = path.Substring(root.Length + 1);
                if (name.IndexOfAny(new [] { '/', '\\' }) >= 0) throw new InvalidDataException();
                Add(names, name, !isFolder);
            }
            if (!folderSeen) throw new InvalidDataException();
        }
    }
}
