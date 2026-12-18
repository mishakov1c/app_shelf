// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Xml;

namespace AppShelf.Shopping
{
    internal sealed class ShoppingCloudFolder : IShoppingFolderV2, IShoppingMailStage
    {
        private const string Api = "https://cloud-api.yandex.net/v1/disk/resources";
        private const string Xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>";
        private readonly Uri dav, mailStage;
        private bool mailStageReady;
        public bool UsesVerifiedMailStage { get { return mailStage != null; } }
        private readonly string disk, authorization;
        private readonly Func<HttpWebRequest, byte[], int, int[], Reply> send;
        private readonly Func<bool> current;
        private readonly Func<string> marker;
        private bool opened;
        internal sealed class Reply
        {
            internal readonly int Status;
            internal readonly byte[] Data;
            internal Reply(int status, byte[] data) { Status = status; Data = data; }
        }

        internal ShoppingCloudFolder(ReminderSyncSettings settings, Func<bool> current, Func<string> marker,
            Func<HttpWebRequest, byte[], int, int[], Reply> sender = null)
        {
            if (settings == null || current == null || marker == null) throw new InvalidDataException();
            settings.CreateStore(); // Validate the existing provider and credentials without network.
            this.current = current;
            this.marker = marker;
            this.send = sender ?? Send;
            if (settings.Provider == "webdav")
            {
                var root = new Uri(settings.FolderUrl.Trim());
                if (root.Query.Length != 0 || root.Fragment.Length != 0) throw new InvalidDataException();
                dav = new Uri(root.AbsoluteUri.TrimEnd('/') + "/" + EventWire.Folder + "/");
                if (root.Scheme == Uri.UriSchemeHttps && root.Port == 443 &&
                    String.Equals(root.Host, "webdav.cloud.mail.ru", StringComparison.OrdinalIgnoreCase))
                    mailStage = new Uri(dav, "shopping-stage-v2/");
                authorization = "Basic " + Convert.ToBase64String(EventWire.Utf8.GetBytes(settings.Username + ":" + settings.Password));
            }
            else if (settings.Provider == "yandex")
            {
                disk = settings.FolderUrl.TrimEnd('/') + "/" + EventWire.Folder;
                authorization = "OAuth " + settings.Password;
            }
            else throw new InvalidDataException();
        }

        public bool IsCurrent() { return current(); }
        public string ReadConfirmedParentSpace()
        {
            Guard();
            string result = marker();
            Guard(); return result;
        }
        private void Guard() { if (!current()) throw new IOException("Shopping connection changed."); }
        private void RequireOpen() { if (!opened) throw new InvalidOperationException(); }
        public void Open(bool allowFolderCreation)
        {
            Guard();
            if (allowFolderCreation)
            {
                if (dav != null) Request(dav, "MKCOL", new byte[0], 0, true, 201, 405);
                else Request(new Uri(Api + "?path=" + Uri.EscapeDataString(disk)), "PUT", new byte[0], 0, true, 201, 409);
            }
            opened = true;
        }

        private Reply Request(Uri url, string method, byte[] body, int limit, bool authenticate, params int[] expected)
        { return RequestCore(url, method, body, limit, authenticate, null, expected); }

        private Reply RequestCore(Uri url, string method, byte[] body, int limit, bool authenticate,
            Uri destination, params int[] expected)
        {
            Guard();
            if (url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
                throw new InvalidDataException();
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 30000;
            if (authenticate) request.Headers.Add("Authorization", authorization);
            if (method == "GET" && dav != null) request.Headers.Add("Cache-Control", "no-cache");
            if (destination != null)
            {
                if (method != "MOVE" || dav == null || !dav.IsBaseOf(destination) ||
                    mailStage == null || !mailStage.IsBaseOf(url)) throw new InvalidDataException();
                request.Headers.Add("Destination", destination.AbsoluteUri);
                request.Headers.Add("Overwrite", "F");
            }
            if (method == "PROPFIND")
            {
                request.Headers.Add("Depth", "1");
                request.ContentType = request.Accept = "application/xml";
            }
            if (body != null)
            {
                if (body.Length > EventWire.MaxBytes) throw new InvalidDataException();
                request.ContentLength = body.Length;
                if (method == "PUT" && body.Length > 0)
                {
                    if (dav != null) request.Headers.Add("If-None-Match", "*");
                    request.ContentType = "application/octet-stream";
                }
            }
            Reply result = send(request, body, limit, expected);
            Guard();
            if (result == null || Array.IndexOf(expected, result.Status) < 0 ||
                (result.Data != null && result.Data.Length > limit)) throw new IOException("Invalid shopping cloud response.");
            return result;
        }

        private static Reply Send(HttpWebRequest request, byte[] body, int limit, int[] expected)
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
                if (limit == 0 || status == 409) return new Reply(status, null);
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
                    return new Reply(status, result.ToArray());
                }
            }
        }

        private Uri ObjectUrl(string name)
        {
            if (dav == null || !Allowed(name)) throw new InvalidDataException();
            return new Uri(dav, name);
        }

        private string LinkRequest(string operation, string name, string extra)
        {
            if (disk == null || !Allowed(name)) throw new InvalidDataException();
            return Api + "/" + operation + "?path=" + Uri.EscapeDataString(disk + "/" + name) +
                (extra == null ? "" : "&" + extra);
        }

        private Uri ContentUrl(string name, bool upload)
        {
            string link = upload ? LinkRequest("upload", name, "overwrite=false") : LinkRequest("download", name, null);
            Reply response = Request(new Uri(link), "GET", null, 64 * 1024, true, upload ? new [] { 200, 409 } : new [] { 200 });
            if (response.Status == 409 && upload) return null;
            var info = AppShelf.Workouts.Wire.Decode<ReminderYandexLink>(response.Data);
            Uri uri;
            if (info == null || info.Method != (upload ? "PUT" : "GET") || info.Templated ||
                !Uri.TryCreate(info.Href, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Port != 443 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
                !(uri.Host.EndsWith(".yandex.ru", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.net", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.com", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException();
            return uri;
        }

        public byte[] Read(string name, int maxBytes)
        {
            RequireOpen();
            if (maxBytes < 1 || maxBytes > EventWire.MaxBytes) throw new InvalidDataException();
            Uri url = dav != null ? ObjectUrl(name) : ContentUrl(name, false);
            return Request(url, "GET", null, maxBytes, dav != null, 200).Data;
        }

        public bool CreateIfAbsent(string name, byte[] body)
        {
            RequireOpen();
            if (body == null || body.Length == 0 || body.Length > EventWire.MaxBytes) throw new InvalidDataException();
            if (mailStage != null) return PutMailObject(ObjectUrl(name), body);
            if (dav != null) return Request(ObjectUrl(name), "PUT", body, 0, true, 201, 412).Status == 201;
            Uri url = ContentUrl(name, true);
            return url != null && Request(url, "PUT", body, 0, false, 201, 202, 409).Status != 409;
        }

        private bool PutMailObject(Uri target, byte[] body)
        {
            if (!mailStageReady)
            {
                Request(mailStage, "MKCOL", new byte[0], 0, true, 201, 405);
                mailStageReady = true;
            }
            var source = new Uri(mailStage, "stage-" + Guid.NewGuid().ToString("D") + ".dat");
            Request(source, "PUT", body, 0, true, 201);
            bool moved = false;
            try
            {
                var staged = Request(source, "GET", null, EventWire.MaxBytes, true, 200).Data;
                if (staged == null || staged.Length != body.Length ||
                    !System.Linq.Enumerable.SequenceEqual(staged, body))
                    throw new IOException("Shopping stage readback mismatch.");
                moved = RequestCore(source, "MOVE", null, 0, true, target, 201, 412).Status == 201;
                return moved;
            }
            finally
            {
                // An orphan stays outside the event namespace. Never remove the destination.
                if (!moved)
                    try { Request(source, "DELETE", null, 0, true, 200, 204, 404); }
                    catch (IOException) { }
                    catch (WebException) { }
            }
        }

        public IList<string> Inventory()
        {
            RequireOpen();
            var names = new List<string>();
            if (dav == null) ListDisk(names); else ListDav(names);
            names.Sort(StringComparer.Ordinal);
            return names.AsReadOnly();
        }

        private static bool Allowed(string name)
        {
            if (name == EventWire.Probe) return true;
            Guid id;
            if (name == null || name.Length != 46 || !name.StartsWith(EventWire.Prefix, StringComparison.Ordinal) ||
                !name.EndsWith(".json", StringComparison.Ordinal)) return false;
            string raw = name.Substring(5, 36);
            return Guid.TryParseExact(raw, "D", out id) && id != Guid.Empty && id.ToString("D") == raw;
        }

        private static void Add(List<string> names, string name, bool file)
        {
            if (!file || !Allowed(name) || names.Count >= ShoppingGraph.MaxEvents + 1) throw new InvalidDataException();
            names.Add(name);
        }

        private void ListDisk(List<string> names)
        {
            int offset = 0, total = -1;
            do
            {
                string address = Api + "?path=" + Uri.EscapeDataString(disk) + "&limit=100&offset=" +
                    offset.ToString(CultureInfo.InvariantCulture) + "&sort=name";
                var page = AppShelf.Workouts.Wire.Decode<ReminderYandexList>(Request(new Uri(address), "GET", null, EventWire.MaxBytes, true, 200).Data);
                if (page == null || page.Type != "dir" || page.Embedded == null || page.Embedded.Offset != offset ||
                    page.Embedded.Total < 0 || page.Embedded.Total > ShoppingGraph.MaxEvents + 1 ||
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
            byte[] data = Request(dav, "PROPFIND", EventWire.Utf8.GetBytes(Xml), 16 * EventWire.MaxBytes, true, 207).Data;
            var document = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var stream = new MemoryStream(data))
            using (var reader = XmlReader.Create(stream, settings)) document.Load(reader);
            var ns = new XmlNamespaceManager(document.NameTable);
            ns.AddNamespace("d", "DAV:");
            bool folderSeen = false, mailStageSeen = false;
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
                if (mailStage != null && name == "shopping-stage-v2")
                {
                    if (!isFolder || mailStageSeen) throw new InvalidDataException();
                    mailStageSeen = true;
                    continue;
                }
                Add(names, name, !isFolder);
            }
            if (!folderSeen) throw new InvalidDataException();
        }
    }
}
