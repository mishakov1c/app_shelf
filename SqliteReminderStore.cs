// Isolated SQLite backend. Do not activate it for production profiles until
// migration, restore and the complete AppShelf lifecycle are accepted.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace AppShelf
{
    internal sealed class ReminderHistoryRevisionException : IOException
    {
        internal ReminderHistoryRevisionException() : base("Reminder history revision changed.") { }
    }

    // Read-only, first-connection series inventory comparison. This is a
    // conservative planning stage, not an apply API or a completed sync.
    // Until exception mapping is implemented, an unsupported live occurrence
    // blocks confirmation instead of allowing an apparently successful merge.
    internal sealed class ReminderFirstSyncSeriesPreview
    {
        internal readonly long Revision;
        internal readonly string BackupPath;
        private readonly List<string> upload = new List<string>(), download = new List<string>(),
            matching = new List<string>(), conflicts = new List<string>();
        internal IList<string> UploadIds { get { return upload.AsReadOnly(); } }
        internal IList<string> DownloadIds { get { return download.AsReadOnly(); } }
        internal IList<string> MatchingIds { get { return matching.AsReadOnly(); } }
        internal IList<string> Conflicts { get { return conflicts.AsReadOnly(); } }
        internal int RetainedLocalRows { get; private set; }
        internal bool CanProceed { get { return conflicts.Count == 0; } }

        private ReminderFirstSyncSeriesPreview(long revision,string backup)
        {
            Revision=revision; BackupPath=backup;
        }

        internal static ReminderFirstSyncSeriesPreview Prepare(SqliteReminderStore store,string backup,
            IEnumerable<ReminderSyncSeries> remoteSeries,IEnumerable<string> remoteDeletedIds,int remoteOccurrenceCount)
        {
            if(remoteSeries==null||remoteDeletedIds==null||remoteOccurrenceCount<0)
                throw new ArgumentException("A complete remote inventory is required.");
            long revision;
            ReminderDocument local=store.PrepareFirstSyncSnapshot(backup,out revision);
            var plan=new ReminderFirstSyncSeriesPreview(revision,Path.GetFullPath(backup));
            var allLocal=new HashSet<string>(StringComparer.Ordinal);
            var keptLocal=new HashSet<string>(StringComparer.Ordinal);
            var localWire=new Dictionary<string,string>(StringComparer.Ordinal);
            var remoteIds=new HashSet<string>(StringComparer.Ordinal);
            var deleted=new HashSet<string>(StringComparer.Ordinal);
            if(remoteOccurrenceCount!=0) plan.conflicts.Add("Invalid remote occurrence identity or payload.");
            foreach(ReminderItem row in local.Reminders)
            {
                allLocal.Add(row.Id);
                if(row.SyncLocalOnly&&String.IsNullOrEmpty(row.ParentId)) keptLocal.Add(row.Id);
                if(!String.IsNullOrEmpty(row.ParentId)||ReminderStore.IsTaskClosed(row)||
                    ReminderSyncSeries.IsLocalOnly(row))
                {
                    plan.RetainedLocalRows++;
                    continue;
                }
                try
                {
                    ReminderSyncSeries series=ReminderSyncSeries.Project(row);
                    ReminderSyncSeries canonical=ReminderSyncSeries.Project(series.ToLocalCandidate());
                    localWire.Add(row.Id,canonical.Encode());
                }
                catch(InvalidDataException) { plan.conflicts.Add("Unsupported local reminder: "+row.Id); }
            }
            foreach(string id in remoteDeletedIds)
            {
                if(String.IsNullOrWhiteSpace(id)||!deleted.Add(id))
                    plan.conflicts.Add("Invalid or duplicate remote deletion.");
                else if(allLocal.Contains(id)&&!keptLocal.Contains(id))
                    plan.conflicts.Add("Remote deletion conflicts with local data: "+id);
            }
            foreach(ReminderSyncSeries series in remoteSeries)
            {
                if(series==null||String.IsNullOrWhiteSpace(series.Id)||!remoteIds.Add(series.Id))
                {
                    plan.conflicts.Add("Invalid or duplicate remote reminder."); continue;
                }
                if(deleted.Contains(series.Id))
                {
                    plan.conflicts.Add("Remote reminder and deletion share an ID: "+series.Id); continue;
                }
                string canonical;
                try { canonical=ReminderSyncSeries.Project(series.ToLocalCandidate()).Encode(); }
                catch(InvalidDataException)
                {
                    plan.conflicts.Add("Unsupported remote reminder: "+series.Id); continue;
                }
                string existing;
                if(localWire.TryGetValue(series.Id,out existing))
                {
                    if(existing==canonical) plan.matching.Add(series.Id);
                    else plan.conflicts.Add("Different records share an ID: "+series.Id);
                }
                else if(allLocal.Contains(series.Id))
                    plan.conflicts.Add("Remote reminder conflicts with retained local row: "+series.Id);
                else plan.download.Add(series.Id);
            }
            foreach(string id in localWire.Keys)
                if(!remoteIds.Contains(id)&&!deleted.Contains(id)) plan.upload.Add(id);
            plan.upload.Sort(StringComparer.Ordinal); plan.download.Sort(StringComparer.Ordinal);
            plan.matching.Sort(StringComparer.Ordinal); plan.conflicts.Sort(StringComparer.Ordinal);
            if(store.ReadRevision()!=revision)
                throw new IOException("Reminder database changed during preview. Preview again.");
            return plan;
        }
    }

    // Common immutable envelope used by Windows and PocketHub. Keep the
    // payload text exact: two objects with the same revision must never be
    // considered equal merely because their decoded schedules look alike.
    [System.Runtime.Serialization.DataContract]
    internal sealed class ReminderSyncEnvelope
    {
        [System.Runtime.Serialization.DataMember(Name="collection")] public string Collection;
        [System.Runtime.Serialization.DataMember(Name="recordId")] public string RecordId;
        [System.Runtime.Serialization.DataMember(Name="deviceId")] public string DeviceId;
        [System.Runtime.Serialization.DataMember(Name="counter")] public long Counter;
        [System.Runtime.Serialization.DataMember(Name="schemaVersion")] public int SchemaVersion;
        [System.Runtime.Serialization.DataMember(Name="payload")] public string Payload;

        // Local outbox provenance, never part of the v1 envelope.
        internal bool UnreviewedDelete;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);

        private void Validate()
        {
            if((Collection!="reminders"&&Collection!="reminder_occurrences")||
                String.IsNullOrWhiteSpace(RecordId)||String.IsNullOrWhiteSpace(DeviceId)||
                Counter<1||(SchemaVersion!=1&&SchemaVersion!=2)||(Payload!=null&&String.IsNullOrWhiteSpace(Payload)))
                throw new InvalidDataException("Invalid immutable reminder envelope.");
        }

        internal string ObjectName()
        {
            Validate();
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                var hash=new StringBuilder(64);
                foreach(byte b in sha.ComputeHash(Utf8.GetBytes(DeviceId)))
                    hash.Append(b.ToString("x2",CultureInfo.InvariantCulture));
                return "ph1-"+hash+"-"+Counter.ToString(CultureInfo.InvariantCulture)+".json";
            }
        }

        internal bool SameEnvelope(ReminderSyncEnvelope other)
        {
            return other!=null&&Collection==other.Collection&&RecordId==other.RecordId&&
                DeviceId==other.DeviceId&&Counter==other.Counter&&SchemaVersion==other.SchemaVersion&&Payload==other.Payload;
        }

        internal string Encode()
        {
            Validate();
            using(var stream=new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ReminderSyncEnvelope)).WriteObject(stream,this);
                return Utf8.GetString(stream.ToArray());
            }
        }

        // Use the JSON reader's primitive type tags instead of accepting
        // coerced types such as "42", arrays, or floating-point counters.
        internal static ReminderSyncEnvelope Decode(string name,string json)
        {
            var result=new ReminderSyncEnvelope();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(Utf8.GetBytes(json),
                System.Xml.XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                if(reader.NodeType!=System.Xml.XmlNodeType.Element||reader.LocalName!="root"||
                    reader.GetAttribute("type")!="object")
                    throw new InvalidDataException("Expected a JSON object.");
                reader.ReadStartElement();
                while(reader.MoveToContent()==System.Xml.XmlNodeType.Element)
                {
                    string field=reader.LocalName, type=reader.GetAttribute("type");
                    if(!seen.Add(field)) throw new InvalidDataException("Duplicate envelope field.");
                    switch(field)
                    {
                        case "collection":
                        case "recordId":
                        case "deviceId":
                            if(type!="string") throw new InvalidDataException("Expected text field.");
                            string value=reader.ReadElementContentAsString();
                            if(field=="collection") result.Collection=value;
                            else if(field=="recordId") result.RecordId=value;
                            else result.DeviceId=value;
                            break;
                        case "counter":
                        case "schemaVersion":
                            if(type!="number") throw new InvalidDataException("Expected integer field.");
                            long n;
                            if(!Int64.TryParse(reader.ReadElementContentAsString(),NumberStyles.None,
                                CultureInfo.InvariantCulture,out n))
                                throw new InvalidDataException("Invalid integer field.");
                            if(field=="counter") result.Counter=n;
                            else if(n==1||n==2) result.SchemaVersion=(int)n;
                            else throw new InvalidDataException("Unsupported schema.");
                            break;
                        case "payload":
                            if(type!="string"&&type!="null") throw new InvalidDataException("Invalid payload type.");
                            string payload=reader.ReadElementContentAsString();
                            result.Payload=type=="null"?null:payload;
                            break;
                        default: throw new InvalidDataException("Unsupported envelope field.");
                    }
                }
                reader.ReadEndElement();
                if(seen.Count!=6||reader.MoveToContent()!=System.Xml.XmlNodeType.None)
                    throw new InvalidDataException("Incomplete immutable envelope.");
            }
            if(!String.Equals(result.ObjectName(),name,StringComparison.Ordinal))
                throw new InvalidDataException("Object name does not match revision.");
            return result;
        }
    }

    // Same five wire fields and original-slot identity as PocketHub. Delivery,
    // notification dismissal and the wall clock of a sync are never edits.
    [DataContract]
    internal sealed class ReminderSlotAction
    {
        [DataMember(Name="id",Order=1)] public string Id;
        [DataMember(Name="seriesId",Order=2)] public string Series;
        [DataMember(Name="originalSlot",Order=3)] public string Original;
        [DataMember(Name="state",Order=4)] public string State;
        [DataMember(Name="effectiveLocal",Order=5)] public string Effective;
        // Optional causal origin and author time. Legacy beta.4 payloads omit
        // them; the decoder must keep reading those five fields.
        [DataMember(Name="baseCounter",Order=6,EmitDefaultValue=false)] public string BaseCounter;
        [DataMember(Name="baseDevice",Order=7,EmitDefaultValue=false)] public string BaseDevice;
        [DataMember(Name="changedLocal",Order=8,EmitDefaultValue=false)] public string ChangedLocal;

        [DataMember(Name="scheduleEpoch",Order=9,EmitDefaultValue=false)] public string ScheduleEpoch;
        internal string GenerationKey { get { return Series+"\n"+(ScheduleEpoch??""); } }

        internal string Encode()
        {
            using(var output=new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ReminderSlotAction)).WriteObject(output,this);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }

        internal static ReminderSlotAction Decode(ReminderSyncEnvelope change)
        {
            if(change==null||change.Payload==null) return null;
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(change.Payload),
                System.Xml.XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                if(reader.GetAttribute("type")!="object") return null;
                reader.ReadStartElement();
                while(reader.MoveToContent()==System.Xml.XmlNodeType.Element)
                {
                    string key=reader.LocalName,type=reader.GetAttribute("type");
                    if(fields.ContainsKey(key)) return null;
                    if(key!="id"&&key!="seriesId"&&key!="originalSlot"&&key!="state"&&
                        key!="effectiveLocal"&&key!="baseCounter"&&key!="baseDevice"&&key!="changedLocal"&&key!="scheduleEpoch")
                        return null;
                    if(type=="null"&&key=="effectiveLocal") { fields.Add(key,null); reader.Skip(); }
                    else if(type=="string") fields.Add(key,reader.ReadElementContentAsString());
                    else return null;
                }
                reader.ReadEndElement();
            }
            if(fields.Count<5||fields.Count>9) return null;
            var action=new ReminderSlotAction();
            fields.TryGetValue("scheduleEpoch",out action.ScheduleEpoch);
            if(change.SchemaVersion==2 ? !ReminderSyncSeries.CanonicalEpoch(action.ScheduleEpoch) : fields.ContainsKey("scheduleEpoch")) return null;
            DateTime slot,due;
            if(!fields.TryGetValue("id",out action.Id)||!fields.TryGetValue("seriesId",out action.Series)||
                !fields.TryGetValue("originalSlot",out action.Original)||!fields.TryGetValue("state",out action.State)||
                !fields.TryGetValue("effectiveLocal",out action.Effective)||String.IsNullOrWhiteSpace(action.Series)||
                !ReminderStore.TryParse(action.Original,out slot)||slot.Second!=0||action.Id!=change.RecordId||
                action.Id!=ReminderStore.OccurrenceId(new ReminderItem { Id=action.Series,ScheduleEpoch=action.ScheduleEpoch },slot)) return null;
            fields.TryGetValue("baseCounter",out action.BaseCounter);
            fields.TryGetValue("baseDevice",out action.BaseDevice);
            fields.TryGetValue("changedLocal",out action.ChangedLocal);
            if((action.BaseCounter==null)!=(action.BaseDevice==null)) return null;
            if(action.BaseCounter!=null)
            {
                long counter;
                if(!Int64.TryParse(action.BaseCounter,NumberStyles.None,CultureInfo.InvariantCulture,out counter)||
                    counter<1||counter.ToString(CultureInfo.InvariantCulture)!=action.BaseCounter||
                    String.IsNullOrWhiteSpace(action.BaseDevice)) return null;
            }
            if(action.ChangedLocal!=null)
            {
                DateTime changed;
                if(!ReminderStore.TryParse(action.ChangedLocal,out changed)) return null;
            }
            if(action.State=="skipped") return action.Effective==null?action:null;
            if(action.State!="snoozed"&&action.State!="moved"&&action.State!="completed") return null;
            return ReminderStore.TryParse(action.Effective,out due)?action:null;
        }

        // The origin revision is what this action was created from. It is the
        // only causal input; device clocks never decide a conflict.
        internal bool HasOrigin { get { return BaseCounter!=null&&BaseDevice!=null; } }

        internal ReminderSlotAction WithOrigin(ReminderSyncEnvelope baseline,string changedLocal)
        {
            var copy=new ReminderSlotAction {
                Id=Id,Series=Series,Original=Original,State=State,Effective=Effective,
                ChangedLocal=changedLocal, ScheduleEpoch=ScheduleEpoch
            };
            if(baseline!=null&&baseline.Counter>0&&!String.IsNullOrEmpty(baseline.DeviceId))
            {
                copy.BaseCounter=baseline.Counter.ToString(CultureInfo.InvariantCulture);
                copy.BaseDevice=baseline.DeviceId;
            }
            return copy;
        }

        internal static bool Same(ReminderSlotAction a,ReminderSlotAction b)
        {
            if(a==null||b==null) return a==b;
            // Action identity differs from notification grouping: two intents
            // can share the exact same deadline without being the same edit.
            return a.Id==b.Id&&a.Series==b.Series&&a.ScheduleEpoch==b.ScheduleEpoch&&a.Original==b.Original&&
                a.Effective==b.Effective&&a.State==b.State;
        }

        internal static ReminderSlotAction Project(ReminderItem row,ReminderItem root,DateTime slot)
        {
            if(ReminderStore.IsInbox(root)||row.ScheduleEpoch!=root.ScheduleEpoch) return null;
            string original=ReminderStore.ToValue(slot);
            string state=row.TaskSkipped&&row.SkipReason!="dayEnded"?"skipped":
                row.TaskCompleted==true?"completed":row.RestoredLocal!=null||(row.MovedByUser&&row.Snoozed)?"moved":
                row.Snoozed||row.DueLocal!=original?"snoozed":null;
            if(state==null||row.SkipReason=="dayEnded") return null;
            // The Windows snooze button uses DateTime.Now.AddMinutes and can
            // retain seconds. Android action targets are minute-precise. Never
            // modify the local due time or round the original slot identity.
            DateTime effective;
            if(!ReminderStore.TryParse(row.DueLocal,out effective)) return null;
            return new ReminderSlotAction { Id=ReminderStore.OccurrenceId(root,slot),Series=root.Id,
                Original=original,State=state,ScheduleEpoch=root.ScheduleEpoch,Effective=state=="skipped"?null:
                    ReminderStore.ToValue(effective.AddSeconds(-effective.Second)) };
        }

        internal static bool Scheduled(ReminderItem rule,DateTime slot)
        {
            DateTime first;
            if(ReminderStore.IsInbox(rule)||!ReminderStore.TryParse(rule.DueLocal,out first)||slot<first||slot.Second!=0) return false;
            if(slot==first) return true;
            if(rule.Repeat=="once") return false;
            rule.Active=true; rule.ExplicitlyActive=true;
            return ReminderStore.AfterOccurrence(rule,slot.AddSeconds(-1)).DueLocal==ReminderStore.ToValue(slot);
        }

        // Build copies first. A conflict must not partially advance the series.
        internal bool Install(ReminderDocument doc,ReminderItem root,ReminderItem existing)
        {
            DateTime slot,cursor,due;
            if(ReminderStore.IsInbox(root)||root.ScheduleEpoch!=ScheduleEpoch||
                (existing!=null&&existing.ScheduleEpoch!=ScheduleEpoch)) return false;
            if(!ReminderStore.TryParse(Original,out slot)||!ReminderStore.TryParse(root.DueLocal,out cursor)||
                !ReminderStore.TryParse(Effective??Original,out due)) return false;
            bool once=root.Repeat=="once";
            var row=existing!=null?existing.Copy():new ReminderItem { Id=Id,Title=root.Title,ParentId=root.Id,
                Repeat="once",ScheduleEpoch=ScheduleEpoch,OccurrenceRepeat=root.Repeat,QuietHoursEnabled=root.QuietHoursEnabled,
                QuietStartHour=root.QuietStartHour,QuietEndHour=root.QuietEndHour };
            var updated=root.Copy();
            if(!once&&slot>=cursor)
            {
                if(slot==cursor&&root.Active) updated=ReminderStore.AfterOccurrence(updated,cursor);
                else
                {
                    var excluded=new List<string>(root.ExcludedSlots??new string[0]);
                    if(!excluded.Contains(Original)) excluded.Add(Original);
                    excluded.Sort(StringComparer.Ordinal);
                    updated.ExcludedSlots=excluded.ToArray();
                }
            }
            // Incoming v1 state cannot prove that our local chain belongs to
            // this revision. Never attribute the rejected branch to its winner.
            row.OriginalDueLocal=Original; row.DueLocal=Effective??Original;
            row.TaskCompleted=State=="completed"; row.TaskSkipped=State=="skipped";
            row.PendingAlert=false; row.CompletedLocal=null; row.RestoredLocal=null;
            row.SkipReason=row.TaskSkipped?"manual":null; row.SkippedScheduledDueLocal=null;
            row.Snoozed=State=="moved"||State=="snoozed";
            row.MovedByUser=State=="moved";
            bool restored=existing!=null&&ReminderStore.IsTaskClosed(existing)&&State=="moved";
            if(restored) row.RestoredLocal=ReminderStore.ToValue(DateTime.Now);
            bool future=row.Snoozed&&due>DateTime.Now;
            row.Active=future&&root.ExplicitlyActive!=false;
            // A disabled future alarm has not fired. A later enable must be
            // able to rearm it without replaying an overdue one.
            if(once) { row.SyncAnchorLocal=Original; row.OnceDeliveryConsumed=!future; }
            if(!ReminderStore.IsValid(row)||!ReminderStore.IsValid(updated)) return false;
            if(!once) root.ApplyFrom(updated);
            if(existing==null) doc.Reminders.Add(row);
            else existing.ApplyFrom(row);
            return true;
        }
    }

    // Strict decoding of the existing PocketHub schema. A remote record
    // cannot become a candidate until both its envelope and its payload agree.
    internal static class ReminderSyncPayload
    {
        internal static ReminderSyncSeries DecodeSeries(ReminderSyncEnvelope envelope,bool provisional=false)
        {
            if(envelope==null||envelope.Collection!="reminders"||envelope.Payload==null)
                throw new InvalidDataException("Expected live series envelope.");
            envelope.ObjectName();
            var series=new ReminderSyncSeries();
            var seen=new HashSet<string>(StringComparer.Ordinal);
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(new UTF8Encoding(false,true).GetBytes(envelope.Payload),
                System.Xml.XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                if(reader.NodeType!=System.Xml.XmlNodeType.Element||reader.LocalName!="root"||reader.GetAttribute("type")!="object")
                    throw new InvalidDataException("Expected a series object.");
                reader.ReadStartElement();
                while(reader.MoveToContent()==System.Xml.XmlNodeType.Element)
                {
                    string field=reader.LocalName,type=reader.GetAttribute("type");
                    if(!seen.Add(field)) throw new InvalidDataException("Duplicate series field.");
                    switch(field)
                    {
                        case "kind":
                        case "inboxRank":
                        case "scheduleEpoch":
                        case "rankRevision":
                            if(envelope.SchemaVersion!=2 || (type!="string" && type!="null"))
                                throw new InvalidDataException("Invalid generation field.");
                            string generation=reader.ReadElementContentAsString();
                            if(type=="null") generation=null;
                            if(field=="kind") series.Kind=generation;
                            else if(field=="inboxRank") series.InboxRank=generation;
                            else if(field=="scheduleEpoch") series.ScheduleEpoch=generation;
                            else series.RankRevision=generation;
                            break;
                        case "dueLocal":
                            if(type=="null"&&envelope.SchemaVersion==2) { reader.ReadElementContentAsString(); break; }
                            goto case "repeat";
                        case "id":
                        case "title":
                        case "repeat":
                        case "fieldRevisions":
                            if(type!="string") throw new InvalidDataException("Expected a series text field.");
                            string str=reader.ReadElementContentAsString();
                            if(field=="id") series.Id=str;
                            else if(field=="title") series.Title=str;
                            else if(field=="dueLocal") series.DueLocal=str;
                            else if(field=="repeat") series.Repeat=str;
                            else series.FieldRevisions=str;
                            break;
                        case "favorite":
                            if(type!="boolean") throw new InvalidDataException("Expected boolean favorite.");
                            string favoriteValue=reader.ReadElementContentAsString();
                            if(favoriteValue!="true"&&favoriteValue!="false") throw new InvalidDataException("Invalid favorite.");
                            series.Favorite=favoriteValue=="true";
                            break;
                        case "active":
                            if(type!="boolean") throw new InvalidDataException("Expected boolean intent.");
                            string value=reader.ReadElementContentAsString();
                            if(value=="true") series.Active=true;
                            else if(value=="false") series.Active=false;
                            else throw new InvalidDataException("Invalid boolean intent.");
                            break;
                        case "repeatDay":
                        case "repeatMonth":
                        case "hourInterval":
                        case "repeatWeekdays":
                        case "quietStartHour":
                        case "quietEndHour":
                            int? number=null;
                            if(type=="null") reader.ReadElementContentAsString();
                            else
                            {
                                if(type!="number") throw new InvalidDataException("Expected series integer.");
                                int parsed;
                                if(!Int32.TryParse(reader.ReadElementContentAsString(),NumberStyles.None,
                                    CultureInfo.InvariantCulture,out parsed))
                                    throw new InvalidDataException("Invalid series integer.");
                                number=parsed;
                            }
                            if(field=="repeatDay") series.RepeatDay=number;
                            else if(field=="repeatMonth") series.RepeatMonth=number;
                            else if(field=="hourInterval") series.HourInterval=number;
                            else if(field=="repeatWeekdays") series.RepeatWeekdays=number;
                            else if(field=="quietStartHour") series.QuietStartHour=number;
                            else series.QuietEndHour=number;
                            break;
                        default: throw new InvalidDataException("Unsupported series field.");
                    }
                }
                reader.ReadEndElement();
                if(reader.MoveToContent()!=System.Xml.XmlNodeType.None)
                    throw new InvalidDataException("Unexpected trailing series data.");
            }
            foreach(string required in new[]{"id","title","dueLocal","repeat","active","repeatDay","repeatMonth","hourInterval"})
                if(!seen.Contains(required)) throw new InvalidDataException("Missing required series field.");
            if(envelope.SchemaVersion==2)
            {
                foreach(string required in new[]{"kind","inboxRank","scheduleEpoch","rankRevision","repeatWeekdays","quietStartHour","quietEndHour","fieldRevisions"})
                    if(!seen.Contains(required)&&!(provisional&&required=="fieldRevisions")) throw new InvalidDataException("Missing generation field.");
                if(!ReminderSyncSeries.CanonicalEpoch(series.ScheduleEpoch) || (series.Kind!="scheduled"&&series.Kind!="inbox"))
                    throw new InvalidDataException("Invalid generation.");
                if(series.IsInbox && !provisional && series.RankRevision==null)
                    throw new InvalidDataException("Missing rank revision.");
                if(series.RankRevision!=null && ReminderFieldMerge.Compare(series.RankRevision,ReminderFieldMerge.Revision(envelope))>0)
                    throw new InvalidDataException("Future rank revision.");
            }
            if(series.Id!=envelope.RecordId) throw new InvalidDataException("Series identity does not match envelope.");
            series.ToLocalCandidate();
            ReminderFieldMerge.Revisions(envelope,series);
            return series;
        }
    }

    // Three logical clocks, in the fixed order title, complete schedule, explicit activation.
    // Legacy payloads inherit their envelope revision. Derived merges retain the clocks
    // of their inputs, so repeated exchanges cannot manufacture newer field edits.
    internal static class ReminderFieldMerge
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
        internal static string Revision(ReminderSyncEnvelope e)
        {
            return e.Counter.ToString(CultureInfo.InvariantCulture)+":"+Convert.ToBase64String(Utf8.GetBytes(e.DeviceId));
        }
        private static long Counter(string stamp)
        {
            long n;
            int colon=stamp.IndexOf(':');
            if(colon<1||!Int64.TryParse(stamp.Substring(0,colon),NumberStyles.None,CultureInfo.InvariantCulture,out n)||
                n<1||n.ToString(CultureInfo.InvariantCulture)!=stamp.Substring(0,colon))
                throw new InvalidDataException("Invalid field revision.");
            string encoded=stamp.Substring(colon+1);
            string device=Utf8.GetString(Convert.FromBase64String(encoded));
            if(String.IsNullOrWhiteSpace(device)||Convert.ToBase64String(Utf8.GetBytes(device))!=encoded)
                throw new InvalidDataException("Invalid field device.");
            return n;
        }
        internal static int Compare(string a,string b)
        {
            int order=Counter(a).CompareTo(Counter(b));
            return order!=0?order:StringComparer.Ordinal.Compare(
                Utf8.GetString(Convert.FromBase64String(a.Substring(a.IndexOf(':')+1))),
                Utf8.GetString(Convert.FromBase64String(b.Substring(b.IndexOf(':')+1))));
        }
        internal static string[] Revisions(ReminderSyncEnvelope e,ReminderSyncSeries series)
        {
            string stamp=Revision(e);
            if(series.FieldRevisions==null) return series.Favorite?new[]{stamp,stamp,stamp,stamp}:new[]{stamp,stamp,stamp};
            string[] clocks=series.FieldRevisions.Split(';');
            if(clocks.Length!=4&&(clocks.Length!=3||series.Favorite)) throw new InvalidDataException("Invalid field revision count.");
            foreach(string clock in clocks)
                if(Compare(clock,stamp)>0) throw new InvalidDataException("Future field revision.");
            return clocks;
        }
        private static bool Equal(ReminderSyncSeries a,ReminderSyncSeries b,int field)
        {
            if(field==0) return a.Title==b.Title;
            if(field==2) return a.Active==b.Active;
            if(field==3) return a.Favorite==b.Favorite;
            return a.IsInbox==b.IsInbox&&a.ScheduleEpoch==b.ScheduleEpoch&&a.DueLocal==b.DueLocal&&a.Repeat==b.Repeat&&a.RepeatDay==b.RepeatDay&&
                a.RepeatMonth==b.RepeatMonth&&a.HourInterval==b.HourInterval&&
                a.RepeatWeekdays==b.RepeatWeekdays&&a.QuietStartHour==b.QuietStartHour&&a.QuietEndHour==b.QuietEndHour;
        }
        internal static bool SameContent(ReminderSyncSeries a,ReminderSyncSeries b)
        {
            return Equal(a,b,0)&&Equal(a,b,1)&&Equal(a,b,2)&&Equal(a,b,3)&&a.InboxRank==b.InboxRank;
        }
        internal static string Stamp(ReminderSyncEnvelope next,ReminderSyncEnvelope previous,bool forceSchedule=false)
        {
            var item=ReminderSyncPayload.DecodeSeries(next,true);
            string fresh=Revision(next);
            string[] clocks=item.Favorite?new[]{fresh,fresh,fresh,fresh}:new[]{fresh,fresh,fresh};
            if(previous!=null&&previous.Payload!=null)
            {
                var old=ReminderSyncPayload.DecodeSeries(previous);
                var oldClocks=Revisions(previous,old);
                if(oldClocks.Length==4&&clocks.Length==3) clocks=new[]{fresh,fresh,fresh,fresh};
                for(int i=0;i<oldClocks.Length;i++) if(Equal(old,item,i)) clocks[i]=oldClocks[i];
                if(old.IsInbox!=item.IsInbox) clocks[2]=fresh;
                if(item.IsInbox && old.IsInbox && item.ScheduleEpoch==old.ScheduleEpoch && item.InboxRank==old.InboxRank)
                    item.RankRevision=old.RankRevision;
            }
            if(forceSchedule&&clocks.Length>1) clocks[1]=fresh;
            if(item.IsInbox && item.RankRevision==null) item.RankRevision=fresh;
            item.FieldRevisions=String.Join(";",clocks);
            return item.Encode();
        }
        // Evidence is confined to the same writer and series. A Lamport
        // clock advanced by unrelated records proves nothing about a field.
        internal sealed class Views
        {
            private readonly Dictionary<Tuple<string,string,string>,long> known=new Dictionary<Tuple<string,string,string>,long>();
            // Retirement proof is opt-in only for a settled snapshot pass. Keep
            // the exact queued identities from before the network read and
            // the separate verified head evidence, never infer from the union.
            private readonly Dictionary<string,ReminderSyncEnvelope> terminalPending=
                new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            // Separate exact evidence for terminal actions orphaned by an accepted
            // immutable root deletion. It is not the legacy historical proof.
            private readonly Dictionary<string,ReminderSyncEnvelope> deletedTerminalPending=
                new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            private readonly HashSet<string> terminalKeys=new HashSet<string>(StringComparer.Ordinal);
            private readonly List<TerminalHead> terminalHeads=new List<TerminalHead>();
            private bool historicalCloud;
            internal void PrepareHistoricalCloud() { historicalCloud=true; }
            internal bool InspectingHistoricalCloud { get { return historicalCloud&&terminalHeads.Count!=0; } }
            internal bool VerifiedChoiceInventory, VerifiedActiveInboxInventory;
            private sealed class TerminalHead
            {
                internal readonly Dictionary<string,List<ReminderSyncEnvelope>> Records=
                    new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
                internal TerminalHead(ReminderSnapshotV2 snapshot,HashSet<string> keys,bool allRoots)
                {
                    foreach(var row in snapshot.Records)
                    {
                        string key=row.Collection+"\n"+row.RecordId;
                        // Keep occurrence tombstones too, so absence and
                        // contradictory later-slot actions cannot be faked.
                        if(row.Collection!="reminder_occurrences"&&!allRoots&&!keys.Contains(key)) continue;
                        List<ReminderSyncEnvelope> rows;
                        if(!Records.TryGetValue(key,out rows))
                            Records.Add(key,rows=new List<ReminderSyncEnvelope>());
                        rows.Add(row);
                    }
                }
            }
            internal static bool PastTerminal(ReminderSlotAction action)
            {
                DateTime original,effective;
                return action!=null&&(action.State=="skipped"||action.State=="completed")&&
                    ReminderStore.TryParse(action.Original,out original)&&original.Date<DateTime.Today&&
                    ReminderStore.TryParse(action.Effective??action.Original,out effective)&&effective.Date<DateTime.Today;
            }
            internal void PrepareTerminalQueue(IList<ReminderSyncEnvelope> pending)
            {
                foreach(var row in pending)
                {
                    if(row.Collection!="reminder_occurrences"||row.SchemaVersion!=1||!PastTerminal(ReminderSlotAction.Decode(row))) continue;
                    var action=ReminderSlotAction.Decode(row);
                    string exactName=row.ObjectName();
                    terminalPending.Add(exactName,ReminderSyncEnvelope.Decode(exactName,row.Encode()));
                    terminalKeys.Add(row.Collection+"\n"+row.RecordId);
                    terminalKeys.Add("reminders\n"+action.Series);
                }
            }
            internal void PrepareDeletedTerminalQueue(IList<ReminderSyncEnvelope> pending)
            {
                foreach(var row in pending)
                {
                    if(row.Collection!="reminder_occurrences") continue;
                    var action=ReminderSlotAction.Decode(row);
                    if(action==null||(action.State!="skipped"&&action.State!="completed")) continue;
                    string name=row.ObjectName();
                    deletedTerminalPending.Add(name,ReminderSyncEnvelope.Decode(name,row.Encode()));
                    terminalKeys.Add(row.Collection+"\n"+row.RecordId);
                    terminalKeys.Add("reminders\n"+action.Series);
                }
            }
            internal bool InspectingDeletedTerminalQueue { get { return deletedTerminalPending.Count!=0; } }
            internal bool InspectingTerminalQueue { get { return terminalPending.Count!=0; } }
            internal void ObserveTerminalHead(ReminderSnapshotV2 snapshot)
            {
                if(!InspectingTerminalQueue&&!InspectingDeletedTerminalQueue&&!historicalCloud) return;
                if(snapshot.Version==3&&snapshot.Gate.Phase!="active")
                {
                    terminalPending.Clear(); deletedTerminalPending.Clear(); terminalHeads.Clear(); historicalCloud=false;
                    return;
                }
                terminalHeads.Add(new TerminalHead(snapshot,terminalKeys,historicalCloud));
            }
            // A series ID is immutable and may never be reused. A later same-writer
            // deletion is causal across the root and its exact occurrence; a
            // larger cross-writer Lamport value is NOT proof. The null-payload
            // root tombstone covers all generations of this identity, but
            // any visible inconsistent generation or competing slot blocks
            // this narrow automatic settlement.
            internal bool DeletedTerminalProof(ReminderSyncEnvelope pending,ReminderSyncEnvelope deletion)
            {
                ReminderSyncEnvelope captured;
                if(!VerifiedChoiceInventory||terminalHeads.Count==0||deletion==null||
                    deletion.Collection!="reminders"||deletion.Payload!=null||
                    !deletedTerminalPending.TryGetValue(pending.ObjectName(),out captured)||
                    !captured.SameEnvelope(pending)||pending.DeviceId!=deletion.DeviceId||
                    pending.Counter>=deletion.Counter) return false;
                var action=ReminderSlotAction.Decode(pending);
                if(action==null||(action.State!="skipped"&&action.State!="completed")||
                    action.Series!=deletion.RecordId) return false;
                bool exact=false;
                foreach(var head in terminalHeads)
                {
                    List<ReminderSyncEnvelope> roots,slots;
                    if(head.Records.TryGetValue(pending.Collection+"\n"+pending.RecordId,out slots)&&slots.Count!=0)
                        return false;
                    if(!head.Records.TryGetValue("reminders\n"+action.Series,out roots)) continue;
                    foreach(var root in roots)
                    {
                        if(root.SameEnvelope(deletion)) { exact=true; continue; }
                        if(root.Payload==null||root.Counter>=deletion.Counter||
                            ReminderSyncPayload.DecodeSeries(root).ScheduleEpoch!=action.ScheduleEpoch) return false;
                    }
                }
                return exact;
            }
            // No-origin old closure is accepted only when every verified current
            // regular head which retains the slot agrees, and the exact
            // locally accepted envelope is present in that inventory.
            internal bool UnanimousHistoricalTerminal(ReminderSyncEnvelope winner)
            {
                var action=ReminderSlotAction.Decode(winner);
                if(!VerifiedChoiceInventory||!InspectingHistoricalCloud||!PastTerminal(action)) return false;
                bool exact=false;
                foreach(var head in terminalHeads)
                {
                    List<ReminderSyncEnvelope> rows;
                    if(!head.Records.TryGetValue(winner.Collection+"\n"+winner.RecordId,out rows)||rows.Count==0) continue;
                    foreach(var item in rows)
                    {
                        if(item.SchemaVersion!=winner.SchemaVersion||!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(item))) return false;
                        if(item.SameEnvelope(winner)) exact=true;
                    }
                }
                return exact;
            }
            // A current one-off may have been rescheduled or converted from a series.
            // A previously applied old terminal must not block the new anchor, but a
            // newer Lamport counter alone proves nothing about a competing open action.
            internal bool HistoricalCloudProof(ReminderSyncEnvelope winner,ReminderSyncEnvelope settledRoot,
                Dictionary<string,List<ReminderSyncEnvelope>> inventory)
            {
                if(!InspectingHistoricalCloud||winner==null||winner.SchemaVersion!=1||settledRoot==null||settledRoot.Payload==null) return false;
                var action=ReminderSlotAction.Decode(winner);
                var rule=ReminderSyncPayload.DecodeSeries(settledRoot);
                DateTime original,effective,anchor;
                if(!PastTerminal(action)||rule.IsInbox||rule.Repeat!="once"||rule.ScheduleEpoch!=action.ScheduleEpoch||
                    !ReminderStore.TryParse(action.Original,out original)||!ReminderStore.TryParse(action.Effective??action.Original,out effective)||
                    !ReminderStore.TryParse(rule.DueLocal,out anchor)||original>=anchor||effective>=anchor) return false;
                string schedule=Revisions(settledRoot,rule)[1];
                var currentHeads=new List<List<ReminderSyncEnvelope>>();
                var staleHeads=new List<Tuple<string,List<ReminderSyncEnvelope>>>();
                foreach(var head in terminalHeads)
                {
                    List<ReminderSyncEnvelope> roots,slots;
                    if(!head.Records.TryGetValue("reminders\n"+action.Series,out roots)||
                        !head.Records.TryGetValue(winner.Collection+"\n"+winner.RecordId,out slots)) return false;
                    bool derived;
                    var merged=Merge(roots,out derived);
                    if(merged==null||merged.Payload==null) return false;
                    var peer=ReminderSyncPayload.DecodeSeries(merged);
                    string peerSchedule=Revisions(merged,peer)[1];
                    if(rule.Active!=peer.Active||!winner.SameEnvelope(Latest(slots))) return false;
                    if(Equal(rule,peer,1)&&schedule==peerSchedule) currentHeads.Add(roots);
                    else
                    {
                        // A read-only peer intentionally does not republish merely
                        // superseded root fields. Its older schedule is admissible
                        // ONLY if it actually scheduled the old slot, and the
                        // authoritative published schedule demonstrably supersedes it.
                        if(peer.IsInbox||peer.ScheduleEpoch!=action.ScheduleEpoch||
                            Compare(schedule,peerSchedule)<=0||!ReminderSlotAction.Scheduled(peer.ToLocalCandidate(),original)) return false;
                        staleHeads.Add(Tuple.Create(peerSchedule,roots));
                    }
                    foreach(var competing in slots)
                    {
                        var prior=ReminderSlotAction.Decode(competing);
                        if(prior==null||prior.GenerationKey!=action.GenerationKey) return false;
                        if(ReminderSlotAction.Same(prior,action)) continue;
                        if(!SqliteReminderStore.IsCausallyBefore(competing.Counter,competing.DeviceId,winner,inventory,null)) return false;
                    }
                }
                if(currentHeads.Count==0) return false;
                string scheduleAuthor=Author(schedule);
                long scheduleCounter=Counter(schedule);
                bool sourcePresent=false;
                foreach(var current in currentHeads)
                    if(current.Exists(row=>row.DeviceId==scheduleAuthor&&row.Payload!=null&&
                        Revisions(row,ReminderSyncPayload.DecodeSeries(row))[1]==schedule)) { sourcePresent=true; break; }
                if(!sourcePresent) return false;
                foreach(var stale in staleHeads)
                {
                    // Same writer superseding its own schedule revision is
                    // monotonic. For different authors require an authoritative
                    // current head carrying the exact stale root envelopes,
                    // not only a larger unrelated Lamport counter.
                    if(scheduleAuthor==Author(stale.Item1))
                    {
                        // An older view may have unrelated field revisions, but
                        // the actual schedule author must not have published a
                        // later envelope still carrying that older schedule.
                        if(stale.Item2.Exists(row=>row.DeviceId==scheduleAuthor&&row.Counter>scheduleCounter)) return false;
                        continue;
                    }
                    bool observed=false;
                    foreach(var current in currentHeads)
                        if(!stale.Item2.Exists(old=>!current.Exists(now=>old.SameEnvelope(now)))) { observed=true; break; }
                    if(!observed) return false;
                }
                return true;
            }
            internal bool HistoricalReplanProof(ReminderSyncEnvelope previousRoot,ReminderSyncEnvelope nextRoot,
                ReminderSyncEnvelope winner,Dictionary<string,List<ReminderSyncEnvelope>> inventory)
            {
                if(!InspectingHistoricalCloud||winner==null||winner.SchemaVersion!=1||previousRoot==null||previousRoot.Payload==null||
                    nextRoot==null||nextRoot.Payload==null) return false;
                var action=ReminderSlotAction.Decode(winner);
                var before=ReminderSyncPayload.DecodeSeries(previousRoot);
                var next=ReminderSyncPayload.DecodeSeries(nextRoot);
                DateTime nextDue;
                if(!PastTerminal(action)||before.Repeat!="once"||next.Repeat!="once"||before.IsInbox||next.IsInbox||
                    before.ScheduleEpoch!=null||next.ScheduleEpoch!=null||before.DueLocal!=action.Original||
                    !ReminderStore.TryParse(next.DueLocal,out nextDue)||nextDue<=DateTime.Now) return false;
                string oldSchedule=Revisions(previousRoot,before)[1],newSchedule=Revisions(nextRoot,next)[1];
                if(Compare(newSchedule,oldSchedule)<=0) return false;
                bool containsNew=false;
                foreach(var head in terminalHeads)
                {
                    List<ReminderSyncEnvelope> roots,slots;
                    if(!head.Records.TryGetValue("reminders\n"+action.Series,out roots)||
                        !head.Records.TryGetValue(winner.Collection+"\n"+winner.RecordId,out slots)||
                        !winner.SameEnvelope(Latest(slots))) return false;
                    bool derived;
                    var merged=Merge(roots,out derived);
                    if(merged==null||merged.Payload==null) return false;
                    var peer=ReminderSyncPayload.DecodeSeries(merged); string stamp=Revisions(merged,peer)[1];
                    if(stamp==newSchedule&&Equal(next,peer,1)&&next.Active==peer.Active) containsNew=true;
                    else if(stamp!=oldSchedule||!Equal(before,peer,1)||before.Active!=peer.Active) return false;
                    foreach(var competing in slots)
                    {
                        var prior=ReminderSlotAction.Decode(competing);
                        if(prior==null||prior.GenerationKey!=action.GenerationKey||
                            (!ReminderSlotAction.Same(prior,action)&&
                             !SqliteReminderStore.IsCausallyBefore(competing.Counter,competing.DeviceId,winner,inventory,null))) return false;
                    }
                }
                return containsNew;
            }
            internal bool HasHistoricalCloudCandidate(IEnumerable<ReminderSyncEnvelope> records)
            {
                if(!InspectingHistoricalCloud) return false;
                var anchors=new Dictionary<string,DateTime>(StringComparer.Ordinal);
                foreach(var row in records)
                {
                    if(row.Collection!="reminders"||row.Payload==null) continue;
                    var rule=ReminderSyncPayload.DecodeSeries(row);
                    DateTime anchor;
                    if(rule.Repeat=="once"&&!rule.IsInbox&&rule.ScheduleEpoch==null&&ReminderStore.TryParse(rule.DueLocal,out anchor))
                    {
                        DateTime prior;
                        if(!anchors.TryGetValue(row.RecordId,out prior)||anchor>prior) anchors[row.RecordId]=anchor;
                    }
                }
                foreach(var row in records)
                {
                    if(row.Collection!="reminder_occurrences"||row.SchemaVersion!=1) continue;
                    var action=ReminderSlotAction.Decode(row);
                    DateTime anchor,slot;
                    if(PastTerminal(action)&&anchors.TryGetValue(action.Series,out anchor)&&
                        ReminderStore.TryParse(action.Original,out slot)&&slot<anchor) return true;
                }
                // The previous fast-filter was one-off-only and disabled
                // verified historical evidence for recurring pre-anchor slots.
                // Recheck the exact heads for any past excluded terminal;
                // the merge still requires accepted identity and actual proof.
                var rules=new Dictionary<string,List<ReminderSyncSeries>>(StringComparer.Ordinal);
                foreach(var row in records)
                {
                    if(row.Collection!="reminders"||row.Payload==null) continue;
                    var rule=ReminderSyncPayload.DecodeSeries(row);
                    List<ReminderSyncSeries> group;
                    if(!rules.TryGetValue(row.RecordId,out group)) rules.Add(row.RecordId,group=new List<ReminderSyncSeries>());
                    group.Add(rule);
                }
                foreach(var row in records)
                {
                    if(row.Collection!="reminder_occurrences") continue;
                    var action=ReminderSlotAction.Decode(row);
                    List<ReminderSyncSeries> group; DateTime original;
                    if(!PastTerminal(action)||!rules.TryGetValue(action.Series,out group)||!ReminderStore.TryParse(action.Original,out original)) continue;
                    if(group.Exists(rule=>!rule.IsInbox&&rule.ScheduleEpoch==action.ScheduleEpoch&&
                        !ReminderSlotAction.Scheduled(rule.ToLocalCandidate(),original))) return true;
                }
                historicalCloud=false;
                return false;
            }
            private bool CommonLaterClosure(ReminderSlotAction action,ReminderSyncSeries rule)
            {
                foreach(var slot in terminalHeads[0].Records.Values)
                {
                    if(slot[0].Collection!="reminder_occurrences") continue;
                    var later=ReminderSlotAction.Decode(Latest(slot));
                    DateTime original;
                    if(!PastTerminal(later)||later.GenerationKey!=action.GenerationKey||
                        String.CompareOrdinal(later.Original,action.Original)<=0||
                        !ReminderStore.TryParse(later.Original,out original)||
                        !ReminderSlotAction.Scheduled(rule.ToLocalCandidate(),original)) continue;
                    bool common=true;
                    foreach(var head in terminalHeads)
                    {
                        List<ReminderSyncEnvelope> rows;
                        if(!head.Records.TryGetValue("reminder_occurrences\n"+later.Id,out rows)||
                            rows.Exists(row=>!ReminderSlotAction.Same(later,ReminderSlotAction.Decode(row))))
                        { common=false; break; }
                    }
                    if(common) return true;
                }
                return false;
            }
            // A null winner proves a strictly obsolete absent terminal slot
            // with a later closed slot in EVERY head. Otherwise all heads
            // must carry the same newer terminal envelope, not a Lamport tie.
            internal bool TerminalProof(ReminderSyncEnvelope pending,ReminderSyncEnvelope settledRoot,
                out ReminderSyncEnvelope winner)
            {
                winner=null;
                ReminderSyncEnvelope captured;
                if(!terminalPending.TryGetValue(pending.ObjectName(),out captured)||
                    !captured.SameEnvelope(pending)||terminalHeads.Count==0) return false;
                var action=ReminderSlotAction.Decode(pending);
                if(!PastTerminal(action)) return false;
                var rule=ReminderSyncPayload.DecodeSeries(settledRoot);
                string schedule=Revisions(settledRoot,rule)[1];
                bool absent=false;
                foreach(var head in terminalHeads)
                {
                    List<ReminderSyncEnvelope> roots;
                    if(!head.Records.TryGetValue("reminders\n"+action.Series,out roots)) return false;
                    bool derived;
                    var merged=Merge(roots,out derived);
                    if(merged==null||merged.Payload==null) return false;
                    var peer=ReminderSyncPayload.DecodeSeries(merged);
                    if(!Equal(rule,peer,1)||rule.Active!=peer.Active||
                        schedule!=Revisions(merged,peer)[1]) return false;
                    List<ReminderSyncEnvelope> slots;
                    if(!head.Records.TryGetValue(pending.Collection+"\n"+pending.RecordId,out slots))
                    {
                        if(winner!=null) return false;
                        absent=true;
                        continue;
                    }
                    if(absent) return false;
                    foreach(var slot in slots)
                        if(!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(slot))) return false;
                    var newest=Latest(slots);
                    if(newest.Counter<=pending.Counter||(winner!=null&&!winner.SameEnvelope(newest))) return false;
                    winner=newest;
                }
                return absent?CommonLaterClosure(action,rule):winner!=null;
            }
            internal void Observe(string writer,ReminderSyncEnvelope row)
            {
                if(row.Collection!="reminders") return;
                var key=Tuple.Create(writer,row.RecordId,row.DeviceId);
                long prior;
                if(!known.TryGetValue(key,out prior)||prior<row.Counter) known[key]=row.Counter;
            }
            private static string Author(string stamp)
            {
                return Utf8.GetString(Convert.FromBase64String(stamp.Substring(stamp.IndexOf(':')+1)));
            }
            private bool Knows(string writer,string id,string stamp)
            {
                long n;
                return known.TryGetValue(Tuple.Create(writer,id,Author(stamp)),out n)&&n>=Counter(stamp);
            }
            // A whole-series Inbox transition supersedes the old schedule
            // only when its schedule-field author saw that exact series
            // revision (not merely a larger general Lamport counter).
            internal bool CausallyReplacesSchedule(ReminderSyncEnvelope previous,ReminderSyncEnvelope next)
            {
                if(previous==null||next==null||previous.Payload==null||next.Payload==null||
                    previous.Collection!="reminders"||next.Collection!="reminders"||previous.RecordId!=next.RecordId) return false;
                var oldRule=ReminderSyncPayload.DecodeSeries(previous);
                var newRule=ReminderSyncPayload.DecodeSeries(next);
                string old=Revisions(previous,oldRule)[1], fresh=Revisions(next,newRule)[1];
                // The same numeric counter with a different author is a
                // concurrent tie, not an observed-then-written Lamport edit.
                return Counter(fresh)>Counter(old)&&(Author(fresh)==Author(old)||Knows(Author(fresh),previous.RecordId,old));
            }

            internal int Competing(string writer,ReminderSyncEnvelope local,ReminderSyncEnvelope peer,string[] origin)
            {
                if(local==null || local.Payload==null || peer==null || peer.Payload==null) return 0;
                var a=ReminderSyncPayload.DecodeSeries(local);
                var b=ReminderSyncPayload.DecodeSeries(peer);
                var x=Revisions(local,a);
                var y=Revisions(peer,b);
                int mask=0;
                for(int i=0;i<Math.Min(x.Length,y.Length);i++)
                {
                    if(Author(x[i])!=writer || Author(y[i])==writer || Equal(a,b,i)) continue;
                    if(i<origin.Length && (x[i]==origin[i]||Compare(y[i],origin[i])<=0)) continue;
                    if(!Knows(writer,local.RecordId,y[i]) && !Knows(Author(y[i]),local.RecordId,x[i])) mask|=1<<i;
                }
                if(a.IsInbox!=b.IsInbox&&(mask&6)!=0) mask|=6;
                return mask;
            }

            // A joining or third installation has no standing to decide
            // between edits that the two authors have not seen yet.
            internal void CheckIndependentAuthors(IEnumerable<ReminderSyncEnvelope> records,string viewer)
            {
                var groups=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
                foreach(var row in records)
                {
                    if(row.Collection!="reminders") continue;
                    List<ReminderSyncEnvelope> values;
                    if(!groups.TryGetValue(row.RecordId,out values))
                        groups.Add(row.RecordId,values=new List<ReminderSyncEnvelope>());
                    values.Add(row);
                }
                foreach(var values in groups.Values)
                {
                    if(values.Count<2||Latest(values).Payload==null) continue;
                    var current=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
                    foreach(var row in values)
                    {
                        ReminderSyncEnvelope previous;
                        if(!current.TryGetValue(row.DeviceId,out previous)||row.Counter>previous.Counter)
                            current[row.DeviceId]=row;
                    }
                    if(current.Count<2) continue;
                    bool derived;
                    var combined=Merge(values,out derived,true);
                    var winners=Revisions(combined,ReminderSyncPayload.DecodeSeries(combined));
                    foreach(var row in current.Values)
                    {
                        if(row.DeviceId==viewer) continue;
                        int mask=Competing(row.DeviceId,row,combined,new string[0]);
                        for(int i=0;i<winners.Length;i++)
                            if((mask&(1<<i))!=0&&Author(winners[i])!=viewer)
                                throw new InvalidDataException("Resolve conflicting reminder fields on an editing device.");
                    }
                }
            }
        }

        // Keep independent fields whichever side the user picks.
        internal static string Choice(ReminderSyncEnvelope merged,ReminderSyncEnvelope chosen,int mask)
        {
            var common=ReminderSyncPayload.DecodeSeries(merged);
            var side=ReminderSyncPayload.DecodeSeries(chosen);
            var result=(mask&2)==0?common:side;
            result.Title=(mask&1)==0?common.Title:side.Title;
            result.Active=(mask&4)==0?common.Active:side.Active;
            result.Favorite=(mask&8)==0?common.Favorite:side.Favorite;
            result.FieldRevisions=null;
            return result.Encode();
        }

        internal static ReminderSyncEnvelope Latest(IEnumerable<ReminderSyncEnvelope> entries)
        {
            ReminderSyncEnvelope latest=null;
            foreach(var entry in entries)
                if(latest==null||ReminderSyncClient.Compare(entry,latest)>0) latest=entry;
            return latest;
        }
        internal static ReminderSyncEnvelope Merge(IList<ReminderSyncEnvelope> entries,out bool derived,bool conflictProbe=false)
        {
            derived=false;
            var latest=Latest(entries);
            if(latest==null||latest.Payload==null) return latest;
            var winners=new ReminderSyncSeries[4]; var clocks=new string[4];
            foreach(var entry in entries)
            {
                var item=ReminderSyncPayload.DecodeSeries(entry);
                var stamps=Revisions(entry,item);
                for(int i=0;i<stamps.Length;i++)
                {
                    int order=clocks[i]==null?1:Compare(stamps[i],clocks[i]);
                    if(order==0&&!Equal(item,winners[i],i)) throw new InvalidDataException("Inconsistent field revision.");
                    if(order>0) { clocks[i]=stamps[i]; winners[i]=item; }
                }
            }
            var newest=ReminderSyncPayload.DecodeSeries(latest);
            var newestClocks=Revisions(latest,newest);
            if(winners[3]==null) Array.Resize(ref clocks,3);
            bool same=clocks.Length==newestClocks.Length;
            for(int i=0;i<newestClocks.Length;i++) if(clocks[i]!=newestClocks[i]||!Equal(newest,winners[i],i)) same=false;
            var schedule=winners[1];
            string rank=null, rankClock=null;
            if(schedule.IsInbox)
            {
                foreach(var entry in entries)
                {
                    var candidate=ReminderSyncPayload.DecodeSeries(entry);
                    if(!candidate.IsInbox||candidate.ScheduleEpoch!=schedule.ScheduleEpoch) continue;
                    int order=rankClock==null?1:Compare(candidate.RankRevision,rankClock);
                    if(order==0&&candidate.InboxRank!=rank) throw new InvalidDataException("Inconsistent rank revision.");
                    if(order>0) { rank=candidate.InboxRank; rankClock=candidate.RankRevision; }
                }
                if(!winners[2].Active)
                {
                    if(!conflictProbe) throw new InvalidDataException("Conflicting Inbox activation and schedule.");
                    // Only conflict inspection may construct this coherent projection; never publish it.
                    winners[2]=schedule;
                    clocks[2]=null;
                    foreach(var candidateEnvelope in entries)
                    {
                        var candidate=ReminderSyncPayload.DecodeSeries(candidateEnvelope);
                        if(candidate.IsInbox&&candidate.ScheduleEpoch==schedule.ScheduleEpoch)
                        {
                            string stamp=Revisions(candidateEnvelope,candidate)[2];
                            if(clocks[2]==null||Compare(stamp,clocks[2])>0) clocks[2]=stamp;
                        }
                    }
                    same=false;
                }
                if(rank==null) throw new InvalidDataException("Missing rank.");
            }
            same=same&&newest.InboxRank==rank&&newest.RankRevision==rankClock;
            if(same) return latest;
            var merged=winners[1];
            merged.Title=winners[0].Title; merged.Active=winners[2].Active;
            merged.Favorite=winners[3]!=null&&winners[3].Favorite;
            merged.InboxRank=rank; merged.RankRevision=rankClock;
            merged.FieldRevisions=String.Join(";",clocks);
            derived=true;
            return new ReminderSyncEnvelope { Collection=latest.Collection,RecordId=latest.RecordId,
                DeviceId=latest.DeviceId,Counter=latest.Counter,SchemaVersion=merged.WireSchema,Payload=merged.Encode() };
        }
    }

    // Windows DPAPI protects the provider secret at rest. The settings file
    // never contains a usable password, and no secret is written to logs.
    internal static class ReminderSyncSecret
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(ref DataBlob input, string description,
            IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description,
            IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private const int UiForbidden = 1;

        private static byte[] Transform(byte[] value, bool protect)
        {
            if (value == null || value.Length == 0) throw new ArgumentException("Empty secret.");
            GCHandle pin = GCHandle.Alloc(value, GCHandleType.Pinned);
            var input = new DataBlob { Size = value.Length, Data = pin.AddrOfPinnedObject() };
            DataBlob output;
            bool ok;
            try
            {
                ok = protect
                    ? CryptProtectData(ref input, "AppShelf reminder sync", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            }
            finally { pin.Free(); }
            if (!ok) throw new InvalidDataException("Windows cannot protect the sync password.");
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally { LocalFree(output.Data); }
        }

        internal static string Protect(string value)
        {
            return Convert.ToBase64String(Transform(new UTF8Encoding(false, true).GetBytes(value), true));
        }

        internal static string Unprotect(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Sync password is missing.");
            return new UTF8Encoding(false, true).GetString(Transform(Convert.FromBase64String(value), false));
        }
    }

    internal static class ReminderMailFolder
    {
        internal const string Root = "https://webdav.cloud.mail.ru/";
        internal const string AppPasswordPage = "https://account.mail.ru/user/2-step-auth/passwords";

        internal static bool IsAddress(string value)
        {
            Uri parsed;
            return Uri.TryCreate(value, UriKind.Absolute, out parsed) && parsed.Scheme == Uri.UriSchemeHttps &&
                String.Equals(parsed.Host, "webdav.cloud.mail.ru", StringComparison.OrdinalIgnoreCase) &&
                parsed.IsDefaultPort && parsed.UserInfo.Length == 0 && parsed.Query.Length == 0 && parsed.Fragment.Length == 0;
        }

        internal static string Display(string saved)
        {
            if (!IsAddress(saved)) return "";
            string[] parts = new Uri(saved).AbsolutePath.Trim('/').Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = Uri.UnescapeDataString(parts[i]);
                if (!ValidSegment(parts[i])) return "";
            }
            return String.Join("/", parts);
        }

        private static bool ValidSegment(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || text.Trim() == "." || text.Trim() == ".." ||
                text.IndexOfAny(new[] { ':', '/', '\\', '<', '>', '"', '*', '|' }) >= 0) return false;
            foreach (char c in text) if (Char.IsControl(c)) return false;
            return true;
        }

        internal static string ToAddress(string text, string saved)
        {
            string raw = text ?? "";
            // Round-trip the exact stored URL, including old escaped segments,
            // nesting, casing, root-only targets or a nonstandard trailing slash.
            if (IsAddress(saved) && String.Equals(raw, Display(saved), StringComparison.Ordinal)) return saved;
            string name = raw.Trim().TrimEnd('/');
            if (name.Length == 0 || name.Length > 1024) throw new InvalidDataException("Invalid Mail.ru folder name.");
            var parts = name.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                if (!ValidSegment(parts[i])) throw new InvalidDataException("Invalid Mail.ru folder name.");
                parts[i] = Uri.EscapeDataString(parts[i]);
            }
            return Root + String.Join("/", parts) + "/";
        }
    }

    internal enum YandexOAuthIssue { ClientId, Browser, Port, Expired, Code, Denied, Token }

    internal sealed class YandexOAuthException : Exception
    {
        internal readonly YandexOAuthIssue Issue;
        internal YandexOAuthException(YandexOAuthIssue issue) : base("Yandex OAuth: " + issue.ToString() + ".") { Issue = issue; }
    }

    internal sealed class YandexOAuthGrant
    {
        internal readonly string ClientId, ProtectedToken;
        internal readonly long ExpiresUtc;
        internal YandexOAuthGrant(string clientId, string accessToken, long expiresUtc)
        {
            ClientId = clientId;
            ProtectedToken = ReminderSyncSecret.Protect(accessToken);
            ExpiresUtc = expiresUtc;
        }
    }

    // Desktop public client. Only an explicit action creates an attempt.
    // No client secret, stored authorization code, refresh token or browser cookies.
    internal sealed class YandexOAuthAttempt
    {
        internal const int CallbackPort = 49191;
        internal const string CallbackPath = "/appshelf/oauth-return/";
        internal const string LoopbackRedirect = "http://127.0.0.1:49191" + CallbackPath;
        internal const string ScreenRedirect = "https://oauth.yandex.ru/verification_code";
        internal const string Scope = "cloud_api:disk.read cloud_api:disk.write";
        private const int ReplyLimit = 32768;
        private const int HeaderLimit = 8192;
        private readonly string clientId, state, verifier;
        private readonly bool screen;
        private readonly TimeSpan lifetime;
        private readonly System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        private readonly int port;
        private int used;

        internal YandexOAuthAttempt(string id, bool screen) : this(id, screen, CallbackPort, TimeSpan.FromMinutes(5)) { }
        internal YandexOAuthAttempt(string id, bool screen, int port, TimeSpan lifetime)
        {
            clientId = (id ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(clientId, @"\A[A-Za-z0-9_-]{20,80}\z"))
                throw new YandexOAuthException(YandexOAuthIssue.ClientId);
            if (port < 1024 || port > 65535 || lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromMinutes(10))
                throw new ArgumentOutOfRangeException();
            this.port = port; this.lifetime = lifetime; this.screen = screen;
            state = NewNonce(); verifier = NewNonce();
        }

        private static string NewNonce()
        {
            var bytes = new byte[32];
            using (var random = System.Security.Cryptography.RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        private static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal static string Challenge(string value)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(value)));
        }

        private string Host { get { return "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture); } }
        private string Redirect { get { return screen ? ScreenRedirect : "http://" + Host + CallbackPath; } }

        internal Uri AuthorizationUri
        {
            get
            {
                return new Uri("https://oauth.yandex.ru/authorize?" + Form(
                    "response_type", "code", "client_id", clientId, "redirect_uri", Redirect,
                    "scope", Scope, "force_confirm", "yes", "state", state,
                    "code_challenge", Challenge(verifier), "code_challenge_method", "S256"));
            }
        }

        private static string Form(params string[] values)
        {
            var fields = new List<string>();
            for (int i = 0; i < values.Length; i += 2)
                fields.Add(Uri.EscapeDataString(values[i]) + "=" + Uri.EscapeDataString(values[i + 1]));
            return String.Join("&", fields);
        }

        private void Check(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (elapsed.Elapsed >= lifetime) throw new YandexOAuthException(YandexOAuthIssue.Expired);
        }

        private static bool CodeValid(string value)
        {
            if (String.IsNullOrEmpty(value) || value.Length > 1024) return false;
            foreach (char c in value) if (c < '!' || c > '~') return false;
            return true;
        }

        // Same code exchange for both documented flows. The caller passes only
        // the displayed one-time code, never an access token or callback URL.
        internal YandexOAuthGrant Redeem(string code, CancellationToken cancellation,
            Func<string, CancellationToken, byte[]> post)
        {
            Check(cancellation);
            string value = screen ? (code ?? "").Trim() : code;
            if (!CodeValid(value) || Interlocked.Exchange(ref used, 1) != 0)
                throw new YandexOAuthException(YandexOAuthIssue.Code);
            byte[] json = null;
            try
            {
                json = post(Form("grant_type", "authorization_code", "code", value,
                    "client_id", clientId, "code_verifier", verifier), cancellation);
                Check(cancellation);
                if (json == null || json.Length == 0 || json.Length > ReplyLimit)
                    throw new YandexOAuthException(YandexOAuthIssue.Token);
                using (var stream = new MemoryStream(json, false))
                {
                    var reply = (TokenReply)new DataContractJsonSerializer(typeof(TokenReply)).ReadObject(stream);
                    if (reply == null || !String.Equals(reply.Type, "bearer", StringComparison.OrdinalIgnoreCase) ||
                        reply.Expires < 1 || !CodeValid(reply.Access))
                        throw new YandexOAuthException(YandexOAuthIssue.Token);
                    long utc = DateTime.UtcNow.Ticks;
                    long seconds = Math.Min(reply.Expires, (DateTime.MaxValue.Ticks - utc) / TimeSpan.TicksPerSecond);
                    return new YandexOAuthGrant(clientId, reply.Access, utc + seconds * TimeSpan.TicksPerSecond);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (YandexOAuthException) { throw; }
            catch (Exception) { throw new YandexOAuthException(YandexOAuthIssue.Token); }
            finally { if (json != null) Array.Clear(json, 0, json.Length); }
        }

        [DataContract]
        private sealed class TokenReply
        {
            [DataMember(Name = "access_token")] public string Access = null;
            [DataMember(Name = "token_type")] public string Type = null;
            [DataMember(Name = "expires_in")] public long Expires = 0;
        }

        internal static void OpenBrowser(Uri uri)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception) { throw new YandexOAuthException(YandexOAuthIssue.Browser); }
        }

        internal static byte[] PostToken(string form, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            NetworkTls.Configure();
            var request = (HttpWebRequest)WebRequest.Create("https://oauth.yandex.ru/token");
            request.Method = "POST";
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 20000;
            request.ContentType = "application/x-www-form-urlencoded";
            request.Accept = "application/json";
            byte[] data = Encoding.ASCII.GetBytes(form);
            try
            {
                request.ContentLength = data.Length;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    deadline.CancelAfter(25000);
                    using (deadline.Token.Register(request.Abort))
                    {
                        using (var send = request.GetRequestStream()) send.Write(data, 0, data.Length);
                        using (var response = (HttpWebResponse)request.GetResponse())
                        {
                            if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > ReplyLimit)
                                throw new YandexOAuthException(YandexOAuthIssue.Token);
                            using (var from = response.GetResponseStream())
                            using (var to = new MemoryStream())
                            {
                                var buffer = new byte[4096];
                                try
                                {
                                    int n;
                                    while ((n = from.Read(buffer, 0, buffer.Length)) != 0)
                                    {
                                        cancellation.ThrowIfCancellationRequested();
                                        if (to.Length + n > ReplyLimit) throw new YandexOAuthException(YandexOAuthIssue.Token);
                                        to.Write(buffer, 0, n);
                                    }
                                    return to.ToArray();
                                }
                                finally { Array.Clear(buffer, 0, buffer.Length); Array.Clear(to.GetBuffer(), 0, (int)to.Length); }
                            }
                        }
                    }
                }
            }
            catch (WebException error)
            {
                if (error.Response != null) error.Response.Close();
                cancellation.ThrowIfCancellationRequested();
                throw new YandexOAuthException(YandexOAuthIssue.Token);
            }
            finally { Array.Clear(data, 0, data.Length); }
        }

        // No HTTP.sys URL reservations or elevated privileges. Listen on the
        // exact IPv4 loopback address only, during an explicit browser attempt.
        internal YandexOAuthGrant SignInLoopback(Action<Uri> open, CancellationToken cancellation,
            Func<string, CancellationToken, byte[]> post)
        {
            if (screen) throw new InvalidOperationException();
            Check(cancellation);
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                try { listener.ExclusiveAddressUse = true; listener.Start(4); }
                catch (SocketException) { throw new YandexOAuthException(YandexOAuthIssue.Port); }
                open(AuthorizationUri);
                string code = null;
                while (code == null)
                {
                    Check(cancellation);
                    if (!listener.Pending())
                    {
                        if (cancellation.WaitHandle.WaitOne(40)) cancellation.ThrowIfCancellationRequested();
                        continue;
                    }
                    using (var browser = listener.AcceptTcpClient())
                    {
                        browser.ReceiveTimeout = browser.SendTimeout = 750;
                        using (var stream = browser.GetStream())
                        {
                            try
                            {
                                string headers = ReadHeaders(stream, cancellation);
                                bool refused;
                                code = CallbackCode(headers, out refused);
                                Reply(stream, code != null || refused);
                                if (refused) throw new YandexOAuthException(YandexOAuthIssue.Denied);
                            }
                            catch (IOException) { /* A partial request is not authorization. */ }
                            catch (SocketException) { }
                        }
                    }
                }
                listener.Stop();
                return Redeem(code, cancellation, post);
            }
            finally { listener.Stop(); }
        }

        private string ReadHeaders(Stream stream, CancellationToken cancellation)
        {
            var bytes = new byte[HeaderLimit];
            var client = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int i = 0; i < bytes.Length; i++)
                {
                    Check(cancellation);
                    if (client.ElapsedMilliseconds > 1200) return null;
                    int next = stream.ReadByte();
                    if (next < 0 || next > 127) return null;
                    bytes[i] = (byte)next;
                    if (i >= 3 && bytes[i - 3] == 13 && bytes[i - 2] == 10 && bytes[i - 1] == 13 && bytes[i] == 10)
                        return Encoding.ASCII.GetString(bytes, 0, i + 1);
                }
                return null;
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        internal string CallbackCode(string headers, out bool refused)
        {
            refused = false;
            if (headers == null || headers.Length > HeaderLimit || headers.IndexOf('\0') >= 0) return null;
            string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] method = lines[0].Split(' ');
            if (method.Length != 3 || method[0] != "GET" || method[2] != "HTTP/1.1" ||
                !method[1].StartsWith(CallbackPath + "?", StringComparison.Ordinal) || method[1].IndexOf('#') >= 0)
                return null;
            int hosts = 0;
            for (int i = 1; i < lines.Length && lines[i].Length != 0; i++)
            {
                int split = lines[i].IndexOf(':');
                if (split < 1 || Char.IsWhiteSpace(lines[i][0])) return null;
                string name = lines[i].Substring(0, split);
                if (String.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
                {
                    if (lines[i].Substring(split + 1).Trim() != Host) return null;
                    hosts++;
                }
            }
            if (hosts != 1) return null;
            var query = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string pair in method[1].Substring(CallbackPath.Length + 1).Split('&'))
            {
                int split = pair.IndexOf('=');
                if (split < 1) return null;
                string key = Uri.UnescapeDataString(pair.Substring(0, split));
                if (query.ContainsKey(key)) return null;
                query[key] = Uri.UnescapeDataString(pair.Substring(split + 1).Replace('+', ' '));
            }
            string actual, code;
            if (!query.TryGetValue("state", out actual) || !SameState(actual, state)) return null;
            if (query.ContainsKey("error"))
            {
                refused = !query.ContainsKey("code");
                return null;
            }
            return query.TryGetValue("code", out code) && CodeValid(code) ? code : null;
        }

        private static bool SameState(string first, string second)
        {
            if (first.Length != second.Length) return false;
            int delta = 0;
            for (int i = 0; i < first.Length; i++) delta |= (int)first[i] ^ (int)second[i];
            return delta == 0;
        }

        private static void Reply(Stream stream, bool accepted)
        {
            // Never reflect the query, state or code, even in an error.
            string body = accepted
                ? "AppShelf received the browser response. Return to AppShelf to finish."
                : "Invalid AppShelf authorization response.";
            byte[] bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + (accepted ? "200 OK" : "400 Bad Request") +
                "\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer" +
                "\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\nContent-Length: " +
                body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + body);
            try { stream.Write(bytes, 0, bytes.Length); }
            catch (IOException) { }
            catch (SocketException) { }
        }
    }

    [DataContract]
    internal sealed class ReminderSyncSettings
    {
        internal static readonly object ConnectionGate = new object();
        internal static long ConnectionEpoch;
        internal static void RemoveSettingsFile()
        {
            lock (ConnectionGate)
            {
                File.Delete(FilePath);
                ConnectionEpoch++;
            }
        }

        [DataMember(Name = "version")] public int Version = 1;
        [DataMember(Name = "provider")] public string Provider = "webdav";
        [DataMember(Name = "folderUrl")] public string FolderUrl;
        [DataMember(Name = "username")] public string Username;
        [DataMember(Name = "protectedPassword")] public string ProtectedPassword;
        [DataMember(Name = "yandexPublicClient", EmitDefaultValue = false)] public string YandexPublicClient;
        [DataMember(Name = "yandexAccessExpiresUtc", EmitDefaultValue = false)] public long YandexAccessExpiresUtc;

        internal static string FilePath
        {
            get { return Path.Combine(ConfigStore.DirectoryPath, "reminders-sync.json"); }
        }

        internal bool IsConfigured
        {
            get
            {
                return Version == 1 && !String.IsNullOrWhiteSpace(Provider) &&
                    !String.IsNullOrWhiteSpace(FolderUrl) && !String.IsNullOrWhiteSpace(Username) &&
                    !String.IsNullOrWhiteSpace(ProtectedPassword);
            }
        }

        internal string Password
        {
            get
            {
                if (Provider == "yandex" && YandexAccessExpiresUtc != 0 && YandexAccessExpiresUtc <= DateTime.UtcNow.Ticks)
                    throw new YandexOAuthException(YandexOAuthIssue.Expired);
                return ReminderSyncSecret.Unprotect(ProtectedPassword);
            }
        }

        internal IReminderSyncObjectStore CreateStore()
        {
            if (!IsConfigured) throw new InvalidDataException("Cloud synchronization is not configured.");
            if (Provider == "webdav")
                return new ReminderWebDavObjectStore(FolderUrl, Username, Password);
            if (Provider == "yandex")
                return new ReminderYandexDiskObjectStore(FolderUrl, Password);
            throw new InvalidDataException("Unsupported cloud provider.");
        }

        internal static ReminderSyncSettings Load()
        {
            string path = FilePath;
            if (!File.Exists(path)) return null;
            try
            {
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > 64 * 1024) throw new InvalidDataException("Invalid sync settings size.");
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var settings = (ReminderSyncSettings)new DataContractJsonSerializer(typeof(ReminderSyncSettings)).ReadObject(stream);
                    if (settings == null || settings.Version != 1) throw new InvalidDataException("Unsupported sync settings.");
                    return settings;
                }
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                return null;
            }
        }

        internal void Save()
        {
            if (!IsConfigured) throw new InvalidDataException("Incomplete sync settings.");
            Directory.CreateDirectory(ConfigStore.DirectoryPath);
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ReminderSyncSettings)).WriteObject(stream, this);
                bytes = stream.ToArray();
            }
            string path = FilePath;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                lock (ConnectionGate)
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    ConnectionEpoch++;
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception error) { ConfigStore.Log(error); }
            }
        }
    }

    internal static class ReminderTransferMetrics
    {
        [ThreadStatic] private static Action<string,int> reportSink;
        internal static Action<string,int> Report { get { return reportSink; } set { reportSink=value; } }
        internal static void Emit(string key, int delta)
        {
            var report = Report;
            if (report != null) report(key, delta);
        }
    }

    // Provider primitive shared by WebDAV and Yandex Disk. A successful create
    // is confirmed by an exact read-back in ReminderImmutableSyncTransport.
    internal interface IReminderSyncObjectStore
    {
        IList<string> ListNames();
        string Read(string name);
        void CreateIfAbsent(string name, string content);
    }

    // Keep only the status, never a disposed response or server-supplied error text.
    internal sealed class ReminderWebDavException : IOException
    {
        internal readonly int Status;
        internal ReminderWebDavException(int status)
            : base("WebDAV HTTP " + status.ToString(CultureInfo.InvariantCulture) + ".")
        {
            Status = status;
        }
    }

    // A fresh directory read and binding check are mandatory on every pass.
    // No cache entry may be used for a marker, a PUT receipt or a different folder.
    internal interface IReminderInventoryStore
    {
        string CacheScope { get; }
        string Validator(string name);
        string ReadHistory(string name);
    }

    internal sealed class ReminderHistoryCache
    {
        private const int Limit = 32 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly Dictionary<string,Entry> entries = new Dictionary<string,Entry>(StringComparer.Ordinal);
        private readonly string path;
        private bool dirty;
        private int bytes;
        private sealed class Entry
        {
            public string Version, Body;
        }

        internal static string Digest(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static string StrongTag(string value)
        {
            if (String.IsNullOrEmpty(value) || value.Length < 3 || value.Length > 512 ||
                value[0] != '"' || value[value.Length - 1] != '"') return null;
            for (int i=1; i<value.Length-1; i++)
                if (value[i] < 33 || value[i] > 126 || value[i]=='"') return null;
            return value;
        }

        internal ReminderHistoryCache(string space, string scope)
        {
            string key = Digest(Utf8.GetBytes(space + "\n" + scope));
            path = Path.Combine(ConfigStore.DirectoryPath, "reminder-cache-v1", key + ".bin");
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > Limit + 128) return;
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < 64) return;
                byte[] payload = new byte[data.Length - 64];
                Buffer.BlockCopy(data, 64, payload, 0, payload.Length);
                if (Digest(payload) != Utf8.GetString(data, 0, 64)) return;
                using (var input = new MemoryStream(payload))
                using (var reader = new BinaryReader(input, Utf8))
                {
                    if (reader.ReadString() != key) return;
                    while (input.Position < input.Length)
                        entries.Add(reader.ReadString(), new Entry { Version=reader.ReadString(), Body=reader.ReadString() });
                    bytes = payload.Length;
                }
            }
            catch (Exception) { entries.Clear(); } // An unreadable cache is a cold start.
        }

        internal void CheckListing(ICollection<string> names)
        {
            var present = new HashSet<string>(names,StringComparer.Ordinal);
            foreach (string name in entries.Keys)
                if (!present.Contains(name)) throw new IOException("Incomplete immutable history.");
        }

        internal ReminderSyncEnvelope Get(string name, IReminderInventoryStore store)
        {
            string version = store.Validator(name);
            Entry previous;
            if (entries.TryGetValue(name, out previous) && version != null && version == previous.Version)
            {
                var hit = ReminderSyncEnvelope.Decode(name, previous.Body);
                ReminderTransferMetrics.Emit("cached", 1);
                return hit;
            }
            string body = store.ReadHistory(name);
            ReminderTransferMetrics.Emit("downloaded", 1);
            var decoded = ReminderSyncEnvelope.Decode(name, body);
            if (previous != null && previous.Body != body)
                throw new InvalidDataException("Immutable history was replaced.");
            version = store.Validator(name) ?? "";
            if (previous == null && bytes + Utf8.GetByteCount(body) + name.Length + version.Length + 16 > Limit) return decoded;
            if (previous == null || previous.Version != version)
            {
                if (previous == null) bytes += Utf8.GetByteCount(body) + name.Length + version.Length + 16;
                entries[name] = new Entry { Version=version, Body=body };
                dirty=true;
            }
            return decoded;
        }

        internal void Flush()
        {
            if (!dirty) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var output = new MemoryStream())
                using (var writer = new BinaryWriter(output, Utf8))
                {
                    writer.Write(Path.GetFileNameWithoutExtension(path));
                    foreach (var pair in entries)
                    {
                        writer.Write(pair.Key);
                        writer.Write(pair.Value.Version);
                        writer.Write(pair.Value.Body);
                    }
                    writer.Flush();
                    if (output.Length > Limit) return;
                    byte[] payload=output.ToArray();
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(Utf8.GetBytes(Digest(payload)),0,64);
                        file.Write(payload,0,payload.Length);
                    }
                }
                if (File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            catch (Exception) { /* Local cache acceleration is optional. */ }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }
        }
    }

    internal interface IReminderSnapshotFolder : IReminderSyncObjectStore
    {
        IReminderSnapshotFolder SnapshotFolder();
        IList<string> ListIfPresent();
        void EnsureFolder();
        void Retire(string name);
    }

    internal sealed class ReminderWebDavObjectStore : IReminderSnapshotFolder, IReminderInventoryStore
    {
        private const int MaxInventoryBytes = 8 * 1024 * 1024;
        private const int MaxObjectBytes = 1024 * 1024;
        private readonly Uri folder;
        private readonly string authorization;
        private readonly Dictionary<string,string> versions = new Dictionary<string,string>(StringComparer.Ordinal);
        public string CacheScope { get { return folder.AbsoluteUri + "\n" + login; } }
        private readonly string login;
        private readonly bool isSnapshotFolder;
        private ReminderWebDavObjectStore(ReminderWebDavObjectStore root)
        {
            folder = new Uri(root.folder, "reminders-v2/");
            login = root.login;
            authorization = root.authorization;
            isSnapshotFolder = true;
        }

        public IReminderSnapshotFolder SnapshotFolder() { return new ReminderWebDavObjectStore(this); }
        public IList<string> ListIfPresent()
        {
            try { return ListNames(); }
            catch (ReminderWebDavException e) { if (e.Status == 404) return null; throw; }
        }
        public void EnsureFolder() { ChangeFolder(null); }
        public void Retire(string name)
        {
            if (!ReminderSnapshotV2.IsName(name)) throw new InvalidDataException();
            ChangeFolder(name);
        }
        private void ChangeFolder(string name)
        {
            if (!isSnapshotFolder) throw new InvalidOperationException();
            var request = (HttpWebRequest)WebRequest.Create(name == null ? folder : ObjectUrl(name));
            ReminderTransferMetrics.Emit("requests", 1);
            request.Method = name == null ? "MKCOL" : "DELETE";
            request.Headers.Add("Authorization", authorization);
            request.Timeout = request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false;
            request.ContentLength = 0;
            try { ReadResponse(request, 65536, new[] { 201, 204, 200 }); }
            catch (ReminderWebDavException e)
            {
                if (name != null && e.Status == 404) return;
                if (name == null && e.Status == 405 && ListIfPresent() != null) return;
                throw;
            }
        }
        public string Validator(string name)
        {
            string tag;
            return versions.TryGetValue(name, out tag) ? tag : null;
        }

        internal ReminderWebDavObjectStore(string folderUrl, string username, string password)
        {
            Uri parsed;
            if (!Uri.TryCreate(folderUrl == null ? null : folderUrl.Trim(), UriKind.Absolute, out parsed) ||
                parsed.Scheme != Uri.UriSchemeHttps || !String.IsNullOrEmpty(parsed.UserInfo) ||
                !String.IsNullOrEmpty(parsed.Query) || !String.IsNullOrEmpty(parsed.Fragment))
                throw new InvalidDataException("A plain HTTPS folder URL is required.");
            string text = parsed.AbsoluteUri;
            if (!text.EndsWith("/", StringComparison.Ordinal)) text += "/";
            folder = new Uri(text, UriKind.Absolute);
            login = username;
            if (String.IsNullOrWhiteSpace(username) || username.IndexOf(':') >= 0 || String.IsNullOrEmpty(password))
                throw new InvalidDataException("A WebDAV login and app password are required.");
            authorization = "Basic " + Convert.ToBase64String(new UTF8Encoding(false, true).GetBytes(username + ":" + password));
            NetworkTls.Configure();
        }

        public IList<string> ListNames()
        {
            var request = (HttpWebRequest)WebRequest.Create(folder);
            versions.Clear();
            ReminderTransferMetrics.Emit("requests", 1);
            request.Method = "PROPFIND";
            request.Headers.Add("Depth", "1");
            request.ContentType = "application/xml";
            request.Accept = "application/xml";
            request.Headers.Add("Authorization", authorization);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false;
            byte[] body = new UTF8Encoding(false).GetBytes(
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/><d:getetag/></d:prop></d:propfind>");
            request.ContentLength = body.Length;
            string xml = ReadResponse(request, MaxInventoryBytes, new[] { 207 }, body);
            var document = new System.Xml.XmlDocument { XmlResolver = null };
            var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings))
                document.Load(reader);
            var ns = new System.Xml.XmlNamespaceManager(document.NameTable);
            ns.AddNamespace("d", "DAV:");
            var root = document.DocumentElement;
            if (root == null || root.LocalName != "multistatus" || root.NamespaceURI != "DAV:")
                throw new InvalidDataException("Unexpected WebDAV inventory.");
            var names = new List<string>();
            bool folderSeen = false;
            string basePath = folder.AbsolutePath.TrimEnd('/');
            foreach (System.Xml.XmlNode node in document.SelectNodes("/d:multistatus/d:response", ns))
            {
                var hrefNode = node.SelectSingleNode("d:href", ns);
                var statusNode = node.SelectSingleNode("d:status", ns);
                var typeNode = node.SelectSingleNode("d:propstat/d:prop/d:resourcetype", ns);
                if (statusNode == null && typeNode != null) statusNode = typeNode.SelectSingleNode("../../d:status", ns);
                if (hrefNode == null || statusNode == null || typeNode == null)
                    throw new InvalidDataException("Incomplete WebDAV inventory.");
                string status = statusNode.InnerText.Trim();
                if (status.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length < 2 ||
                    status.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)[1] != "200")
                    throw new InvalidDataException("Incomplete WebDAV inventory.");
                Uri resolved;
                if (!Uri.TryCreate(folder, hrefNode.InnerText.Trim(), out resolved) ||
                    resolved.Scheme != folder.Scheme || resolved.Host != folder.Host ||
                    resolved.Port != folder.Port || !String.IsNullOrEmpty(resolved.Query) ||
                    !String.IsNullOrEmpty(resolved.Fragment))
                    throw new InvalidDataException("Unexpected WebDAV href.");
                bool collection = typeNode.SelectSingleNode("d:collection", ns) != null;
                string path = resolved.AbsolutePath.TrimEnd('/');
                if (path == basePath)
                {
                    if (!collection) throw new InvalidDataException("The sync URL is not a folder.");
                    folderSeen = true;
                    continue;
                }
                string prefix = basePath + "/";
                if (!path.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected WebDAV folder entry.");
                string name = path.Substring(prefix.Length);
                if (name.Length == 0 || name.IndexOf('/') >= 0)
                    throw new InvalidDataException("Unexpected WebDAV folder entry.");
                if (isSnapshotFolder ? name.StartsWith("ph2-", StringComparison.Ordinal) :
                    name.StartsWith("ph1-") || name == ReminderSyncSpace.ObjectName)
                {
                    if (collection) throw new InvalidDataException("Unexpected WebDAV subfolder.");
                    var etags = typeNode.SelectNodes("../d:getetag", ns);
                    if (etags.Count == 1 && node.SelectSingleNode("d:status", ns) == null)
                        versions[name] = ReminderHistoryCache.StrongTag(etags[0].InnerText.Trim());
                    names.Add(name);
                }
            }
            if (!folderSeen) throw new IOException("The WebDAV folder was not found. Create it in the cloud first.");
            names.Sort(StringComparer.Ordinal);
            return names.AsReadOnly();
        }

        public string Read(string name)
        {
            return ReadObject(name, false);
        }
        public string ReadHistory(string name)
        {
            return ReadObject(name, true);
        }
        private string ReadObject(string name, bool history)
        {
            var request = (HttpWebRequest)WebRequest.Create(ObjectUrl(name));
            ReminderTransferMetrics.Emit("requests", 1);
            request.Method = "GET";
            request.Headers.Add("Authorization", authorization);
            if (isSnapshotFolder || name == ReminderSyncSpace.ObjectName)
                request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false;
            string tag=null;
            string content=ReadResponse(request, isSnapshotFolder ? ReminderSnapshotV2.Limit : MaxObjectBytes, new[] { 200 }, null, delegate(string value) { tag=value; });
            if (history && Validator(name) != null)
            {
                var actual = ReminderHistoryCache.StrongTag(tag);
                if (actual == null) versions.Remove(name);
                else if (Validator(name) != actual) throw new IOException("Cloud object changed during download.");
            }
            return content;
        }

        public void CreateIfAbsent(string name, string content)
        {
            byte[] body = new UTF8Encoding(false, true).GetBytes(content);
            if (body.Length > (isSnapshotFolder ? ReminderSnapshotV2.Limit : MaxObjectBytes)) throw new InvalidDataException("Sync object is too large.");
            var request = (HttpWebRequest)WebRequest.Create(ObjectUrl(name));
            ReminderTransferMetrics.Emit("requests", 1);
            request.Method = "PUT";
            request.Headers.Add("Authorization", authorization);
            request.Headers.Add("If-None-Match", "*");
            request.ContentType = "application/json";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false;
            request.ContentLength = body.Length;
            try
            {
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (status != 201 && status != 412) throw new ReminderWebDavException(status);
                }
            }
            catch (WebException error)
            {
                var failure = RequestFailure(error);
                // An existing object still has to pass the caller's read-back check.
                var http = failure as ReminderWebDavException;
                if (http != null && http.Status == 412) return;
                throw failure;
            }
        }

        private Uri ObjectUrl(string name)
        {
            if (isSnapshotFolder ? !ReminderSnapshotV2.IsName(name) : !ReminderSyncWire.IsChangeName(name) && name != ReminderSyncSpace.ObjectName)
                throw new InvalidDataException("Invalid sync object name.");
            return new Uri(folder, Uri.EscapeDataString(name));
        }

        private static string ReadResponse(HttpWebRequest request, int limit, int[] expected, byte[] body = null,
            Action<string> receiveTag = null)
        {
            try
            {
                if (body != null)
                    using (var upload = request.GetRequestStream()) upload.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (Array.IndexOf(expected, status) < 0) throw new ReminderWebDavException(status);
                    if (receiveTag != null) receiveTag(response.Headers["ETag"]);
                    if (response.ContentLength > limit) throw new InvalidDataException("Cloud response is too large.");
                    using (var stream = response.GetResponseStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                    {
                        char[] buffer = new char[8192];
                        var text = new StringBuilder();
                        int read;
                        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            text.Append(buffer, 0, read);
                            if (text.Length > limit) throw new InvalidDataException("Cloud response is too large.");
                        }
                        return text.ToString();
                    }
                }
            }
            catch (WebException error) { throw RequestFailure(error); }
        }

        private static IOException RequestFailure(WebException error)
        {
            using (var owned = error.Response)
            {
                var response = owned as HttpWebResponse;
                if (response != null) return new ReminderWebDavException((int)response.StatusCode);
            }
            return new IOException(error.Status == WebExceptionStatus.Timeout
                ? "Cloud request timed out." : "Cloud network request failed.");
        }
    }

    [DataContract] internal sealed class ReminderYandexList
    {
        [DataMember(Name = "type")] public string Type = null;
        [DataMember(Name = "_embedded")] public ReminderYandexPage Embedded = null;
    }
    [DataContract] internal sealed class ReminderYandexPage
    {
        [DataMember(Name = "offset")] public int Offset = 0;
        [DataMember(Name = "total")] public int Total = 0;
        [DataMember(Name = "items")] public ReminderYandexItem[] Items = null;
    }
    [DataContract] internal sealed class ReminderYandexItem
    {
        [DataMember(Name = "sha256")] public string Sha256 = null;
        [DataMember(Name = "name")] public string Name = null;
        [DataMember(Name = "type")] public string Type = null;
    }
    [DataContract] internal sealed class ReminderYandexLink
    {
        [DataMember(Name = "method")] public string Method = null;
        [DataMember(Name = "href")] public string Href = null;
        [DataMember(Name = "templated")] public bool Templated = false;
    }

    internal sealed class ReminderYandexDiskObjectStore : IReminderSnapshotFolder, IReminderInventoryStore
    {
        private readonly bool isSnapshotFolder;
        private ReminderYandexDiskObjectStore(ReminderYandexDiskObjectStore root)
        {
            folder = root.folder + "/reminders-v2";
            authorization = root.authorization;
            isSnapshotFolder = true;
        }
        public IReminderSnapshotFolder SnapshotFolder() { return new ReminderYandexDiskObjectStore(this); }
        public IList<string> ListIfPresent()
        {
            try { return ListNames(); }
            catch (IOException e) { if (e.Message == "Yandex Disk HTTP 404.") return null; throw; }
        }
        public void EnsureFolder()
        {
            if (!isSnapshotFolder) throw new InvalidOperationException();
            using (Request(Api + "?path=" + Uri.EscapeDataString(folder), "PUT", new byte[0], null, new[] { 201, 409 })) { }
        }
        public void Retire(string name)
        {
            if (!isSnapshotFolder || !ReminderSnapshotV2.IsName(name)) throw new InvalidDataException();
            using (Request(Api + "?path=" + Uri.EscapeDataString(folder + "/" + name), "DELETE", null, null, new[] { 204, 404 })) { }
        }
        private readonly Dictionary<string,string> versions = new Dictionary<string,string>(StringComparer.Ordinal);
        public string CacheScope { get { return folder; } }
        public string Validator(string name)
        {
            string hash;
            return versions.TryGetValue(name, out hash) ? hash : null;
        }
        public string ReadHistory(string name)
        {
            var body = Read(name);
            string hash = Validator(name);
            if (hash != null && hash != ReminderHistoryCache.Digest(Encoding.UTF8.GetBytes(body)))
                throw new InvalidDataException("Cloud object checksum mismatch.");
            return body;
        }
        private const int MaxObjectBytes = 1024 * 1024;
        private readonly string folder;
        private readonly string authorization;
        private const string Api = "https://cloud-api.yandex.net/v1/disk/resources";

        internal ReminderYandexDiskObjectStore(string folder, string token)
        {
            if (String.IsNullOrWhiteSpace(folder) || !folder.StartsWith("disk:/", StringComparison.Ordinal) ||
                folder.EndsWith("/", StringComparison.Ordinal) || folder.Length <= 6)
                throw new InvalidDataException("A Yandex Disk folder like disk:/AppShelf is required.");
            if (String.IsNullOrWhiteSpace(token) || token.IndexOfAny(new[] { ' ', '\r', '\n', '\t' }) >= 0)
                throw new InvalidDataException("A Yandex Disk OAuth token is required.");
            this.folder = folder;
            authorization = "OAuth " + token;
            NetworkTls.Configure();
        }

        public IList<string> ListNames()
        {
            var names = new List<string>();
            int offset = 0;
            int total = -1;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            versions.Clear();
            while (true)
            {
                string url = Api + "?path=" + Uri.EscapeDataString(folder) + "&limit=100&offset=" +
                    offset.ToString(CultureInfo.InvariantCulture) + "&sort=name";
                var page = (ReminderYandexList)ReadJson(url, typeof(ReminderYandexList), null, new[] { 200 });
                if (page.Type != "dir" || page.Embedded == null || page.Embedded.Offset != offset ||
                    page.Embedded.Total < 0 || page.Embedded.Items == null || page.Embedded.Items.Length > 100)
                    throw new InvalidDataException("Incomplete Yandex Disk inventory.");
                if (total < 0) total = page.Embedded.Total;
                if (page.Embedded.Total != total || page.Embedded.Items.Length > total - offset)
                    throw new InvalidDataException("Yandex Disk inventory changed during pagination.");
                foreach (var item in page.Embedded.Items)
                {
                    if (item == null || String.IsNullOrWhiteSpace(item.Name)) throw new InvalidDataException("Invalid Yandex Disk entry.");
                    if (!seen.Add(item.Name)) throw new InvalidDataException("Duplicate Yandex Disk entry.");
                    if (isSnapshotFolder ? item.Name.StartsWith("ph2-", StringComparison.Ordinal) :
                        item.Name.StartsWith("ph1-") || item.Name == ReminderSyncSpace.ObjectName)
                    {
                        if (item.Type != "file") throw new InvalidDataException("Unexpected Yandex Disk subfolder.");
                        if (item.Sha256 != null && item.Sha256.Length==64 &&
                            System.Text.RegularExpressions.Regex.IsMatch(item.Sha256, "^[a-fA-F0-9]{64}$"))
                            versions[item.Name] = item.Sha256.ToLowerInvariant();
                        names.Add(item.Name);
                    }
                }
                offset += page.Embedded.Items.Length;
                if (offset >= page.Embedded.Total) break;
                if (page.Embedded.Items.Length == 0) throw new IOException("Incomplete Yandex Disk inventory.");
            }
            names.Sort(StringComparer.Ordinal);
            return names.AsReadOnly();
        }

        public string Read(string name)
        {
            var link = Link("download", name, "GET");
            return ReadText(link, isSnapshotFolder ? ReminderSnapshotV2.Limit : MaxObjectBytes);
        }

        public void CreateIfAbsent(string name, string content)
        {
            var link = LinkRequest("upload", name, "overwrite=false");
            HttpWebResponse response = null;
            try
            {
                response = Request(link, "GET", null, null, new[] { 200, 409 });
                if ((int)response.StatusCode == 409) return;
                string body = ReadBody(response, 64 * 1024);
                var linkInfo = (ReminderYandexLink)DecodeJson(body, typeof(ReminderYandexLink));
                var upload = AllowedLink(linkInfo, "PUT");
                byte[] bytes = new UTF8Encoding(false, true).GetBytes(content);
                if (bytes.Length > (isSnapshotFolder ? ReminderSnapshotV2.Limit : MaxObjectBytes)) throw new InvalidDataException("Sync object is too large.");
                using (var put = Request(upload.Href, "PUT", bytes, "application/json", new[] { 201, 202, 409 }))
                { }
            }
            finally { if (response != null) response.Dispose(); }
        }

        private ReminderYandexLink Link(string operation, string name, string method)
        {
            using (var response = Request(LinkRequest(operation, name, null), "GET", null, null, new[] { 200 }))
            {
                var info = (ReminderYandexLink)DecodeJson(ReadBody(response, 64 * 1024), typeof(ReminderYandexLink));
                return AllowedLink(info, method);
            }
        }

        private string LinkRequest(string operation, string name, string extra)
        {
            if (isSnapshotFolder ? !ReminderSnapshotV2.IsName(name) : !ReminderSyncWire.IsChangeName(name) && name != ReminderSyncSpace.ObjectName)
                throw new InvalidDataException("Invalid sync object name.");
            string url = Api + "/" + operation + "?path=" + Uri.EscapeDataString(folder + "/" + name);
            return extra == null ? url : url + "&" + extra;
        }

        private object ReadJson(string url, Type type, byte[] body, int[] expected)
        {
            using (var response = Request(url, "GET", body, null, expected))
                return DecodeJson(ReadBody(response, 8 * 1024 * 1024), type);
        }

        private string ReadText(ReminderYandexLink link, int limit)
        {
            using (var response = Request(link.Href, "GET", null, null, new[] { 200 }))
                return ReadBody(response, limit);
        }

        private static object DecodeJson(string json, Type type)
        {
            using (var stream = new MemoryStream(new UTF8Encoding(false, true).GetBytes(json)))
                return new DataContractJsonSerializer(type).ReadObject(stream);
        }

        private HttpWebResponse Request(string url, string method, byte[] body, string contentType, int[] expected)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("A secure Yandex Disk URL is required.");
            var request = (HttpWebRequest)WebRequest.Create(uri);
            ReminderTransferMetrics.Emit("requests", 1);
            request.Method = method;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.AllowAutoRedirect = false;
            if (uri.Host == "cloud-api.yandex.net")
                request.Headers.Add("Authorization", authorization);
            if (body != null)
            {
                request.ContentType = contentType ?? "application/octet-stream";
                request.ContentLength = body.Length;
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            }
            try
            {
                var response = (HttpWebResponse)request.GetResponse();
                if (expected != null && Array.IndexOf(expected, (int)response.StatusCode) < 0)
                {
                    response.Dispose();
                    throw new IOException("Unexpected Yandex Disk status.");
                }
                return response;
            }
            catch (WebException error)
            {
                var response = error.Response as HttpWebResponse;
                if (response != null)
                {
                    if (expected != null && Array.IndexOf(expected, (int)response.StatusCode) >= 0) return response;
                    int status = (int)response.StatusCode;
                    response.Dispose();
                    throw new IOException("Yandex Disk HTTP " + status + ".");
                }
                throw new IOException(error.Status == WebExceptionStatus.Timeout
                    ? "Cloud request timed out." : "Cloud network request failed.");
            }
        }

        private static string ReadBody(HttpWebResponse response, int limit)
        {
            if (response.ContentLength > limit) throw new InvalidDataException("Cloud response is too large.");
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            {
                char[] buffer = new char[8192];
                var text = new StringBuilder();
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    text.Append(buffer, 0, read);
                    if (text.Length > limit) throw new InvalidDataException("Cloud response is too large.");
                }
                return text.ToString();
            }
        }

        private static ReminderYandexLink AllowedLink(ReminderYandexLink info, string method)
        {
            Uri uri;
            if (info == null || info.Method != method || info.Templated ||
                !Uri.TryCreate(info.Href, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.Port != 443 || !String.IsNullOrEmpty(uri.UserInfo) ||
                !(uri.Host.EndsWith(".yandex.ru", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.net", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".yandex.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Unexpected Yandex Disk link.");
            return info;
        }
    }

    // A version belongs to exactly one installation. Only its owner can retire it.
    // A missing row is never a deletion. Tombstones are explicit.
    [DataContract]
    internal sealed class ReminderSnapshotV2
    {
        internal const int Limit = 8 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly System.Text.RegularExpressions.Regex Pattern =
            new System.Text.RegularExpressions.Regex(@"\Aph2-([a-f0-9]{64})-([1-9][0-9]{0,18})-([a-f0-9]{64})\.json\z");
        [DataContract]
        internal sealed class Clock
        {
            [DataMember(Name="device",IsRequired=true)] public string Device;
            [DataMember(Name="counter",IsRequired=true)] public long Counter;
        }
        [DataContract]
        internal sealed class InboxGate
        {
            [DataMember(Name="id",IsRequired=true)] public string Id;
            [DataMember(Name="phase",IsRequired=true)] public string Phase;
            [DataMember(Name="leader",IsRequired=true)] public string Leader;
            [DataMember(Name="ready",IsRequired=true)] public bool Ready;
            [DataMember(Name="proof",IsRequired=true)] public List<string> Proof;
        }
        [DataMember(Name="gate",EmitDefaultValue=false)] public InboxGate Gate;
        internal bool Control { get { return Writer=="inbox-control:"+Space; } }
        [DataMember(Name="v",IsRequired=true)] public int Version = 2;
        [DataMember(Name="space",IsRequired=true)] public string Space;
        [DataMember(Name="writer",IsRequired=true)] public string Writer;
        [DataMember(Name="seq",IsRequired=true)] public long Sequence;
        [DataMember(Name="records",IsRequired=true)] public List<ReminderSyncEnvelope> Records;
        [DataMember(Name="seen",IsRequired=true)] public List<Clock> Seen;

        internal static bool IsName(string name) { return name!=null && Pattern.IsMatch(name); }
        internal static string Owner(string name, out long sequence)
        {
            var match=Pattern.Match(name);
            if(!match.Success || !Int64.TryParse(match.Groups[2].Value,NumberStyles.None,
                CultureInfo.InvariantCulture,out sequence)) throw new InvalidDataException("Invalid snapshot name.");
            return match.Groups[1].Value;
        }
        internal static string Hash(string value) { return ReminderHistoryCache.Digest(Utf8.GetBytes(value)); }
        internal string Name(string body)
        {
            return "ph2-"+Hash(Writer)+"-"+Sequence.ToString(CultureInfo.InvariantCulture)+"-"+Hash(body)+".json";
        }
        internal static ReminderSnapshotV2 Create(string space,string writer,long seq,List<ReminderSyncEnvelope> records)
        {
            var clocks=new SortedDictionary<string,long>(StringComparer.Ordinal);
            foreach(var entry in records)
            {
                long prior;
                if(!clocks.TryGetValue(entry.DeviceId,out prior)||entry.Counter>prior) clocks[entry.DeviceId]=entry.Counter;
            }
            var snapshot=new ReminderSnapshotV2 { Space=space, Writer=writer, Sequence=seq,
                Records=records, Seen=new List<Clock>() };
            foreach(var pair in clocks) snapshot.Seen.Add(new Clock { Device=pair.Key,Counter=pair.Value });
            return snapshot;
        }
        private void Validate(string space)
        {
            if((Version!=2&&Version!=3) || String.IsNullOrEmpty(space) || Space!=space || Sequence<1 ||
                String.IsNullOrWhiteSpace(Writer) || Writer.Length>256 || Records==null || Seen==null || Seen.Count>256)
                throw new InvalidDataException("Invalid reminder snapshot.");
            if(Writer.StartsWith("inbox-control:",StringComparison.Ordinal)&&!Control)
                throw new InvalidDataException("Invalid control writer.");
            if(Version==2 && (Gate!=null||Control)) throw new InvalidDataException("Invalid legacy snapshot gate.");
            if(Version==3)
            {
                if(Gate==null||!ReminderSyncSeries.CanonicalEpoch(Gate.Id)||String.IsNullOrWhiteSpace(Gate.Leader)||
                    Gate.Leader.Length>256||Gate.Leader.StartsWith("inbox-control:",StringComparison.Ordinal)||Gate.Proof==null||
                    (Gate.Phase!="prepared"&&Gate.Phase!="active")||Gate.Proof.Count>512)
                    throw new InvalidDataException("Invalid Inbox gate.");
                string prev=null;
                var proofOwners=new HashSet<string>(StringComparer.Ordinal);
                foreach(var name in Gate.Proof)
                {
                    long seq;
                    if(!IsName(name)||(prev!=null&&String.CompareOrdinal(prev,name)>=0)||
                        !proofOwners.Add(Owner(name,out seq))||Owner(name,out seq)==Hash("inbox-control:"+Space))
                        throw new InvalidDataException("Invalid Inbox proof.");
                    prev=name;
                }
                if(Control)
                {
                    if(Records.Count!=0||Seen.Count!=0||Gate.Ready||
                        (Gate.Phase=="prepared"?Sequence!=1:Sequence!=2)||
                        (Gate.Phase=="active"&&!proofOwners.Contains(Hash(Gate.Leader))))
                        throw new InvalidDataException("Invalid control body.");
                }
                else if(Gate.Proof.Count!=0||(Gate.Phase=="active"&&Gate.Ready))
                    throw new InvalidDataException("Invalid peer gate.");
            }
            var ids=new HashSet<string>(StringComparer.Ordinal);
            foreach(var clock in Seen)
                if(clock==null || String.IsNullOrWhiteSpace(clock.Device) || clock.Counter<1 || !ids.Add(clock.Device))
                    throw new InvalidDataException("Invalid snapshot clock.");
            ids.Clear();
            foreach(var entry in Records)
            {
                if(entry==null || !ids.Add(entry.ObjectName()) || (entry.SchemaVersion==2&&(Version==2||Gate.Phase!="active"))) throw new InvalidDataException("Duplicate revision.");
                if(entry.Payload==null) continue;
                if(entry.Collection=="reminders")
                    ReminderFieldMerge.Revisions(entry,ReminderSyncPayload.DecodeSeries(entry));
                else if(ReminderSlotAction.Decode(entry)==null)
                    throw new InvalidDataException("Invalid occurrence in snapshot.");
            }
        }
        internal string Encode()
        {
            Validate(Space);
            using(var stream=new MemoryStream())
            {
                Serializer().WriteObject(stream,this);
                if(stream.Length>Limit) throw new InvalidDataException("Reminder snapshot too large.");
                return Utf8.GetString(stream.ToArray());
            }
        }
        private static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(ReminderSnapshotV2),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph=300000 });
        }
        internal static ReminderSnapshotV2 Decode(string space,string name,string body)
        {
            if(body==null || Utf8.GetByteCount(body)>Limit || !IsName(name) ||
                !name.EndsWith("-"+Hash(body)+".json",StringComparison.Ordinal))
                throw new InvalidDataException("Snapshot checksum mismatch.");
            var bytes=Utf8.GetBytes(body);
            // DataContract permits missing optional fields. In this protocol, in
            // particular, a *missing* payload must never be decoded as deletion.
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(bytes,System.Xml.XmlDictionaryReaderQuotas.Max))
            {
                reader.MoveToContent();
                ReadStrictObject(reader,new Dictionary<string,string> {
                    {"v","number"},{"space","string"},{"writer","string"},{"seq","number"},
                    {"records","records"},{"seen","clocks"},{"gate","gate?"} });
                if(reader.MoveToContent()!=System.Xml.XmlNodeType.None) throw new InvalidDataException("Trailing snapshot data.");
            }
            ReminderSnapshotV2 value;
            using(var stream=new MemoryStream(bytes)) value=(ReminderSnapshotV2)Serializer().ReadObject(stream);
            if(value==null) throw new InvalidDataException("Missing snapshot.");
            value.Validate(space);
            if(value.Name(body)!=name) throw new InvalidDataException("Snapshot identity mismatch.");
            return value;
        }
        private static void ReadStrictObject(System.Xml.XmlDictionaryReader reader,Dictionary<string,string> allowed)
        {
            if(reader.GetAttribute("type")!="object") throw new InvalidDataException("Expected object.");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            reader.ReadStartElement();
            while(reader.MoveToContent()==System.Xml.XmlNodeType.Element)
            {
                string key=reader.LocalName, rule, type=reader.GetAttribute("type");
                if(!allowed.TryGetValue(key,out rule)||!seen.Add(key)) throw new InvalidDataException("Unexpected or duplicate snapshot property.");
                if(rule=="gate?")
                    ReadStrictObject(reader,new Dictionary<string,string>{{"id","string"},{"phase","string"},{"leader","string"},{"ready","boolean"},{"proof","proof"}});
                else if(rule=="records"||rule=="clocks"||rule=="proof")
                {
                    if(type!="array") throw new InvalidDataException("Expected array.");
                    reader.ReadStartElement();
                    while(reader.MoveToContent()==System.Xml.XmlNodeType.Element)
                    {
                        if(rule=="records") ReadStrictObject(reader,new Dictionary<string,string>{{"collection","string"},{"recordId","string"},{"deviceId","string"},{"counter","number"},{"schemaVersion","number"},{"payload","payload"}});
                        else if(rule=="clocks") ReadStrictObject(reader,new Dictionary<string,string>{{"device","string"},{"counter","number"}});
                        else { if(reader.GetAttribute("type")!="string") throw new InvalidDataException("Invalid proof name."); reader.ReadElementContentAsString(); }
                    }
                    reader.ReadEndElement();
                }
                else
                {
                    if(type!=rule&&!(rule=="payload"&&(type=="null"||type=="string"))) throw new InvalidDataException("Invalid snapshot field type.");
                    string value=reader.ReadElementContentAsString();
                    long n;
                    if(rule=="number"&&(!Int64.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out n)||n.ToString(CultureInfo.InvariantCulture)!=value||n<1))
                        throw new InvalidDataException("Invalid snapshot integer.");
                }
            }
            reader.ReadEndElement();
            foreach(var field in allowed) if(!field.Value.EndsWith("?")&&!seen.Contains(field.Key))
                throw new InvalidDataException("Missing snapshot field.");
        }

        internal sealed class Coverage
        {
            private readonly Dictionary<string,ReminderSyncEnvelope> byAuthor=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            private readonly HashSet<string> deleted=new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string,string> closed=new Dictionary<string,string>(StringComparer.Ordinal);
            private readonly HashSet<string> slots=new HashSet<string>(StringComparer.Ordinal);
            // Max-counter revisions for a particular occurrence, regardless
            // of writer. A tie with differing semantics is not proof.
            private readonly Dictionary<string,List<ReminderSyncEnvelope>> latestSlots=
                new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);

            private static string Key(ReminderSyncEnvelope row)
            {
                return row.Collection+"\n"+row.RecordId+"\n"+row.DeviceId;
            }
            private static bool Past(ReminderSlotAction slot)
            {
                DateTime d;
                return slot!=null && (slot.State=="completed"||slot.State=="skipped") &&
                    ReminderStore.TryParse(slot.Original,out d)&&d.Date<DateTime.Today &&
                    ReminderStore.TryParse(slot.Effective??slot.Original,out d)&&d.Date<DateTime.Today;
            }
            internal Coverage(IEnumerable<ReminderSyncEnvelope> records)
            {
                foreach(var row in records)
                {
                    ReminderSyncEnvelope previous;
                    if(!byAuthor.TryGetValue(Key(row),out previous)||ReminderSyncClient.Compare(row,previous)>0)
                        byAuthor[Key(row)]=row;
                    if(row.Collection=="reminders")
                    {
                        if(row.Payload==null) deleted.Add(row.RecordId);
                        continue;
                    }
                    slots.Add(row.RecordId);
                    List<ReminderSyncEnvelope> latest;
                    if(!latestSlots.TryGetValue(row.RecordId,out latest))
                        latestSlots.Add(row.RecordId,latest=new List<ReminderSyncEnvelope>());
                    if(latest.Count!=0&&row.Counter>latest[0].Counter) latest.Clear();
                    if(latest.Count==0||row.Counter==latest[0].Counter) latest.Add(row);
                    var slot=ReminderSlotAction.Decode(row);
                    string prior;
                    if(Past(slot)&&(!closed.TryGetValue(slot.GenerationKey,out prior)||String.CompareOrdinal(slot.Original,prior)>0))
                        closed[slot.GenerationKey]=slot.Original;
                }
            }
            internal bool Retired(ReminderSyncEnvelope row)
            {
                if(slots.Contains(row.RecordId)) return false;
                var slot=ReminderSlotAction.Decode(row);
                if(slot==null) return false;
                string last;
                return deleted.Contains(slot.Series) || (Past(slot) &&
                    closed.TryGetValue(slot.GenerationKey,out last)&&String.CompareOrdinal(last,slot.Original)>0);
            }
            private bool EquivalentTerminalHistory(ReminderSyncEnvelope row,ReminderSlotAction slot)
            {
                List<ReminderSyncEnvelope> latest;
                if(!Past(slot)||!latestSlots.TryGetValue(row.RecordId,out latest)||
                    latest.Count==0||latest[0].Counter<=row.Counter) return false;
                // Strictly later cross-author terminal history is sufficient to
                // explain why compaction dropped this exact old journal entry.
                // It is not a receipt or proof of a new edit. The author-local
                // timestamp is metadata; the causal origin must match exactly.
                foreach(var replacement in latest)
                {
                    if(replacement.DeviceId==row.DeviceId||replacement.SchemaVersion!=row.SchemaVersion) return false;
                    var other=ReminderSlotAction.Decode(replacement);
                    if(!Past(other)||!ReminderSlotAction.Same(slot,other)||
                        slot.BaseCounter!=other.BaseCounter||slot.BaseDevice!=other.BaseDevice) return false;
                }
                return true;
            }

            internal bool EquivalentTerminalHistory(ReminderSyncEnvelope row)
            {
                return row.Collection=="reminder_occurrences"&&
                    EquivalentTerminalHistory(row,ReminderSlotAction.Decode(row));
            }

            internal bool Replaces(ReminderSyncEnvelope row,bool receipt,bool allowEquivalentTerminalHistory=true)
            {
                ReminderSyncEnvelope replacement;
                if(byAuthor.TryGetValue(Key(row),out replacement) &&
                    (row.SameEnvelope(replacement)||ReminderSyncClient.Compare(replacement,row)>0)) return true;
                if(row.Collection=="reminders") return !receipt && deleted.Contains(row.RecordId);
                var slot=ReminderSlotAction.Decode(row);
                if(slot==null) return false;
                return deleted.Contains(slot.Series) || (!receipt &&
                    (Retired(row)||(allowEquivalentTerminalHistory&&EquivalentTerminalHistory(row,slot))));
            }
        }

        internal static List<ReminderSyncEnvelope> Compact(IEnumerable<ReminderSyncEnvelope> input,DateTime today,
            HashSet<string> held)
        {
            var unique=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            var groups=new Dictionary<string,Dictionary<string,ReminderSyncEnvelope>>(StringComparer.Ordinal);
            var fullGroups=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
            var deleted=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            var recurring=new HashSet<string>(StringComparer.Ordinal);
            var moved=new HashSet<string>(StringComparer.Ordinal);
            foreach(var e in input)
            {
                string key=e.Collection+"\n"+e.RecordId, name=e.ObjectName();
                ReminderSyncEnvelope old;
                if(unique.TryGetValue(name,out old))
                {
                    if(!old.SameEnvelope(e)) throw new InvalidDataException("Conflicting snapshot revision.");
                    continue;
                }
                unique.Add(name,e);
                List<ReminderSyncEnvelope> full;
                if(!fullGroups.TryGetValue(key,out full)) fullGroups.Add(key,full=new List<ReminderSyncEnvelope>());
                full.Add(e);
                Dictionary<string,ReminderSyncEnvelope> group;
                if(!groups.TryGetValue(key,out group)) groups.Add(key,group=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal));
                if(!group.TryGetValue(e.DeviceId,out old)||ReminderSyncClient.Compare(e,old)>0) group[e.DeviceId]=e;
                if(e.Collection=="reminder_occurrences" && e.Payload!=null)
                {
                    var action=ReminderSlotAction.Decode(e);
                    if(action==null) throw new InvalidDataException("Invalid occurrence.");
                    if(action.State=="moved"||action.State=="snoozed") moved.Add(e.RecordId);
                }
            }
            var result=new List<ReminderSyncEnvelope>();
            foreach(var group in groups.Values)
            {
                var latest=ReminderFieldMerge.Latest(group.Values);
                if(latest.Collection!="reminders") continue;
                if(latest.Payload==null) { deleted.Add(latest.RecordId,latest); result.Add(latest); continue; }
                if(ReminderSyncPayload.DecodeSeries(latest).Repeat!="once") recurring.Add(latest.RecordId);
                result.AddRange(group.Values);
            }
            var closed=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
            var latestUnresolved=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var group in groups.Values)
            {
                var latest=ReminderFieldMerge.Latest(group.Values);
                if(latest.Collection!="reminder_occurrences") continue;
                var slot=ReminderSlotAction.Decode(latest);
                if(slot==null)
                {
                    foreach(var e in group.Values) if((slot=ReminderSlotAction.Decode(e))!=null) break;
                }
                if(slot!=null&&deleted.ContainsKey(slot.Series)) continue;
                var retainedProof=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
                foreach(var e in group.Values) retainedProof[e.ObjectName()]=e;
                var full=fullGroups[latest.Collection+"\n"+latest.RecordId];
                var confirmedProof=new HashSet<string>(StringComparer.Ordinal);
                // Preserve exactly one actual terminal-to-terminal pair for a
                // confirmed legacy slot, even when the latest equivalent row
                // or a newer closed slot would otherwise prune the proof.
                if(slot!=null&&recurring.Contains(slot.Series))
                {
                    var witness=SqliteReminderStore.MatchingTerminalWitness(latest,full);
                    if(witness!=null)
                    {
                        var parent=SqliteReminderStore.MatchingTerminalParent(witness,full);
                        retainedProof[parent.ObjectName()]=parent; retainedProof[witness.ObjectName()]=witness;
                        confirmedProof.Add(parent.ObjectName()); confirmedProof.Add(witness.ObjectName());
                    }
                }
                foreach(var terminal in group.Values)
                {
                    var intent=ReminderSlotAction.Decode(terminal);
                    if(intent==null||(intent.State!="skipped"&&intent.State!="completed")) continue;
                    foreach(var rival in group.Values)
                    {
                        if(ReminderSlotAction.Same(intent,ReminderSlotAction.Decode(rival))) continue;
                        var path=SqliteReminderStore.TerminalWitnessPath(rival,terminal,full);
                        if(path!=null) foreach(var e in path) retainedProof[e.ObjectName()]=e;
                    }
                }
                // Keep unresolved semantic terminal variants until explicitly
                // adjudicated; a later cycle alone cannot settle their intent.
                bool unresolvedTerminal=slot!=null&&(slot.State=="completed"||slot.State=="skipped")&&
                    new List<ReminderSyncEnvelope>(group.Values).Exists(e=>!ReminderSlotAction.Same(slot,ReminderSlotAction.Decode(e))&&
                        !SqliteReminderStore.TerminalBranchCovered(e,latest,full));
                DateTime original,effective;
                if(slot!=null && latest.Payload!=null && recurring.Contains(slot.Series) &&
                    !held.Contains(slot.Series) && !held.Contains(slot.Id) && !moved.Contains(slot.Id) &&
                    (slot.State=="completed"||slot.State=="skipped") &&
                    ReminderStore.TryParse(slot.Original,out original) && original.Date<today.Date &&
                    ReminderStore.TryParse(slot.Effective??slot.Original,out effective) && effective.Date<today.Date)
                {
                    // Keep exact divergent per-author variants and required
                    // witness paths; only unrelated proved historical cycles
                    // remain eligible for ordinary latest-slot pruning.
                    var proof=new Coverage(group.Values);
                    var retained=new List<ReminderSyncEnvelope>{latest};
                    foreach(var row in retainedProof.Values)
                        if(!latest.SameEnvelope(row)&&(confirmedProof.Contains(row.ObjectName())||!proof.EquivalentTerminalHistory(row)||
                            !group.ContainsKey(row.DeviceId)||!group[row.DeviceId].SameEnvelope(row)))
                            retained.Add(row);
                    if(confirmedProof.Count!=0&&!unresolvedTerminal) result.AddRange(retained);
                    else if(unresolvedTerminal)
                    {
                        result.AddRange(retained);
                        string previousUnresolved;
                        if(!latestUnresolved.TryGetValue(slot.GenerationKey,out previousUnresolved)||
                            String.CompareOrdinal(previousUnresolved,slot.Original)<0)
                            latestUnresolved[slot.GenerationKey]=slot.Original;
                    }
                    else
                    {
                        List<ReminderSyncEnvelope> prior;
                        if(!closed.TryGetValue(slot.GenerationKey,out prior) ||
                            String.CompareOrdinal(ReminderSlotAction.Decode(prior[0]).Original,slot.Original)<0)
                            closed[slot.GenerationKey]=retained;
                    }
                }
                else result.AddRange(retainedProof.Values);
            }
            foreach(var retained in closed.Values)
            {
                var chosen=ReminderSlotAction.Decode(retained[0]);
                string laterUnresolved;
                if(!latestUnresolved.TryGetValue(chosen.GenerationKey,out laterUnresolved)||
                    String.CompareOrdinal(laterUnresolved,chosen.Original)<=0) result.AddRange(retained);
            }
            result.Sort(delegate(ReminderSyncEnvelope a,ReminderSyncEnvelope b) {
                int order=a.Counter.CompareTo(b.Counter);
                return order!=0?order:StringComparer.Ordinal.Compare(a.DeviceId,b.DeviceId);
            });
            return result;
        }
    }

    internal sealed partial class SqliteReminderStore
    {
        private static bool HasSnapshotTable(ReminderSqlConnection db)
        {
            using(var q=db.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sync_v2'"))
                return q.Next();
        }

        private static string GateValue(ReminderSqlConnection db,string key)
        {
            if(!HasSnapshotTable(db)) return null;
            using(var q=db.Prepare("SELECT data FROM sync_v2 WHERE k=?1"))
            { q.Bind(1,key); return q.Next()?q.StringValue(0):null; }
        }

        private static bool Bound(ReminderSqlConnection db)
        {
            if(!SyncTablesExist(db)) return false;
            using(var q=db.Prepare("SELECT space_id FROM sync_connection WHERE id=1"))
                return q.Next()&&!String.IsNullOrEmpty(q.StringValue(0));
        }

        private static bool CanEditInbox(ReminderSqlConnection db)
        {
            return !Bound(db)||(GateValue(db,"inbox.activeVerified")=="true"&&GateValue(db,"inbox.active")!=null&&GateValue(db,"inbox.blocked")==null&&
                GateValue(db,"inbox.ready")!="true");
        }

        internal bool CanEditInbox()
        {
            lock(gate) using(var db=new ReminderSqlConnection(path,1)) return CanEditInbox(db);
        }

        internal bool CanEditReminder()
        {
            lock(gate) using(var db=new ReminderSqlConnection(path,1))
                return GateValue(db,"inbox.ready")!="true"&&GateValue(db,"inbox.withdraw")!="true"&&GateValue(db,"inbox.blocked")==null;
        }

        private static bool InboxHeld(ReminderSqlConnection db,string id)
        {
            if(GateValue(db,"inbox.active")!=null) return false;
            using(var t=db.Prepare("SELECT 1 FROM sqlite_master WHERE name='sync_inbox_held' AND type='table'"))
                if(!t.Next()) return false;
            using(var q=db.Prepare("SELECT 1 FROM sync_inbox_held WHERE id=?1"))
            { q.Bind(1,id); return q.Next(); }
        }

        private static bool InboxHeld(ReminderSqlConnection db,ReminderSyncEnvelope row)
        {
            if(row.Collection=="reminders") return InboxHeld(db,row.RecordId);
            var slot=ReminderSlotAction.Decode(row);
            return slot!=null&&InboxHeld(db,slot.Series);
        }

        private static List<ReminderSyncEnvelope> Publishable(ReminderSqlConnection db,IList<ReminderSyncEnvelope> all)
        {
            var held=new HashSet<string>(StringComparer.Ordinal);
            if(GateValue(db,"inbox.active")==null)
            {
                bool hasTable;
                using(var t=db.Prepare("SELECT 1 FROM sqlite_master WHERE name='sync_inbox_held' AND type='table'")) hasTable=t.Next();
                if(hasTable) using(var q=db.Prepare("SELECT id FROM sync_inbox_held"))
                    while(q.Next()) held.Add(q.StringValue(0));
            }
            if(held.Count==0) return new List<ReminderSyncEnvelope>(all);
            var rows=new List<ReminderSyncEnvelope>();
            foreach(var row in all)
            {
                var action=row.Collection=="reminder_occurrences"?ReminderSlotAction.Decode(row):null;
                if(!held.Contains(row.RecordId)&&(action==null||!held.Contains(action.Series))) rows.Add(row);
            }
            return rows;
        }

        internal int NormalPendingCount()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                var count=Publishable(db,journal.Pending(Int32.MaxValue)).Count;
                db.Exec("COMMIT;");
                return count;
            }
        }

        internal void VerifyInboxReady(string space,bool ready)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(space);
                if(ready&&(Publishable(db,journal.Pending(Int32.MaxValue)).Count!=0||journal.Conflicts().Count!=0||journal.SeriesConflicts().Count!=0||
                    GateValue(db,"target")!=null||GateValue(db,"retire")!=null||GateValue(db,"inbox.blocked")!=null))
                    throw new InvalidOperationException("Reminder changes are not settled.");
                if(ready)
                {
                    long rev;
                    var document=ReadDocument(db,out rev);
                    foreach(var row in document.Reminders)
                    {
                        DateTime due;
                        if(!ReminderStore.IsInbox(row)&&(row.PendingAlert||
                            row.Active&&ReminderStore.TryParse(row.DueLocal,out due)&&due<=DateTime.Now))
                            throw new InvalidOperationException("Settle due reminders before readiness.");
                    }
                }
                V2Set(db,"inbox.ready",ready?"true":"false");
                V2Set(db,"inbox.withdraw",ready?"false":"true");
                db.Exec("COMMIT;");
            }
        }

        internal void FinishInboxWithdrawal(string space)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db); journal.RequireSpace(space);
                string own=GateValue(db,"own");
                if(own!=null&&GateValue(db,"target")==null)
                {
                    string body=GateValue(db,own);
                    var exact=ReminderSnapshotV2.Decode(space,own,body);
                    if(exact.Version==3&&!exact.Gate.Ready&&GateValue(db,"inbox.ready")!="true")
                        V2Set(db,"inbox.withdraw","false");
                }
                db.Exec("COMMIT;");
            }
        }

        internal string MakeInboxBackup()
        {
            string destination=path+".activation-"+Guid.NewGuid().ToString("N")+".sqlite";
            CreateSnapshot(destination);
            return destination;
        }

        internal bool SnapshotEnabled()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
                return HasSnapshotTable(db);
        }

        // An incomplete legacy read needs an explicit retry, even after restart.
        // Once a publication is frozen, PublishFrozen can safely verify its
        // exact contents and receipts without starting the import over.
        internal bool SnapshotReadyForAutomaticSync()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                if(!HasSnapshotTable(db)) return false;
                using(var q=db.Prepare("SELECT 1 FROM sync_v2 WHERE k='phase' AND "+
                    "(data IN ('join','active') OR (data='import' AND "+
                    "EXISTS(SELECT 1 FROM sync_v2 WHERE k='target' AND length(data)>0)))"))
                    return q.Next();
            }
        }

        // Kept with the reminder journal, including the frozen upload and the
        // exact outbox rows it represents. No credentials or sidecar files.
        internal void BeginSnapshots(string space,string backup,bool importLegacy)
        {
            lock(gate)
            {
                if(SnapshotEnabled()) return;
                long rev=CreateSnapshot(backup);
                using(var db=new ReminderSqlConnection(path,2))
                {
                    db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                    int version; string boundary;
                    if(Metadata(db,out version,out boundary)!=rev) throw new ReminderHistoryRevisionException();
                    var journal=new ReminderSqlSyncJournal(db);
                    journal.RequireSpace(space);
                    db.Exec("CREATE TABLE sync_v2 (k TEXT PRIMARY KEY, data TEXT NOT NULL);");
                    db.Exec("CREATE TABLE sync_v2_base (id TEXT PRIMARY KEY, revisions TEXT NOT NULL);");
                    V2Set(db,"space",space);
                    V2Set(db,"writer",journal.Device());
                    V2Set(db,"phase",importLegacy?"import":"join");
                    db.Exec("COMMIT;");
                }
            }
        }

        private static void V2Set(ReminderSqlConnection db,string key,string value)
        {
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_v2(k,data) VALUES(?1,?2)"))
            { write.Bind(1,key); write.Bind(2,value); write.Run(); }
        }

        internal Dictionary<string,string> LoadSnapshots(string space)
        {
            var data=new Dictionary<string,string>(StringComparer.Ordinal);
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            using(var q=db.Prepare("SELECT k,data FROM sync_v2"))
                while(q.Next()) data.Add(q.StringValue(0),q.StringValue(1));
            if(data["space"]!=space || String.IsNullOrWhiteSpace(data["writer"])) throw new InvalidDataException();
            return data;
        }

        // All mutations in a pass are serialized by SyncGate. Check the profile
        // again because the user can switch accounts while a request is running.
        internal void SaveSnapshots(Dictionary<string,string> data,IList<ReminderSyncEnvelope> receipts)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(data["space"]);
                using(var q=db.Prepare("SELECT data FROM sync_v2 WHERE k='writer'"))
                    if(!q.Next()||q.StringValue(0)!=data["writer"]) throw new IOException("Snapshot profile changed.");
                if(GateValue(db,"inbox.ready")=="false"&&data.ContainsKey("inbox.ready")&&data["inbox.ready"]=="true")
                    data["inbox.ready"]="false";
                if(GateValue(db,"inbox.withdraw")=="true") data["inbox.withdraw"]="true";
                db.Exec("DELETE FROM sync_v2;");
                foreach(var p in data) V2Set(db,p.Key,p.Value);
                if(receipts!=null)
                    foreach(var row in receipts)
                    {
                        journal.Acknowledge(row);
                        if(row.Collection=="reminders"&&row.Payload==null&&row.SameEnvelope(journal.Current(row.Collection,row.RecordId)))
                            RetirePendingActions(journal,row.RecordId,row);
                    }
                db.Exec("COMMIT;");
            }
        }
    }

    internal sealed partial class ReminderSyncClient
    {
        private readonly IReminderSnapshotFolder snapshotRoot;
        internal void PrepareSnapshotTransition(string backup, bool importLegacy)
        {
            lock(SyncGate)
            {
                if(snapshotRoot==null) throw new InvalidOperationException();
                var space=Local(delegate(SqliteReminderStore active){ return active.ReadSyncBinding(); });
                CheckSnapshotSpace(space);
                Local<object>(delegate(SqliteReminderStore active){ active.BeginSnapshots(space,backup,importLegacy); return null; });
            }
        }

        private void CheckSnapshotSpace(string space)
        {
            if(String.IsNullOrEmpty(space) ||
                ReminderSyncSpace.Decode(snapshotRoot.Read(ReminderSyncSpace.ObjectName)).SpaceId!=space)
                throw new InvalidDataException("Snapshot binding changed.");
        }

        private void PersistSnapshotState(Dictionary<string,string> data,IList<ReminderSyncEnvelope> receipts)
        {
            Local<object>(delegate(SqliteReminderStore active){ active.SaveSnapshots(data,receipts); return null; });
        }

        internal static Dictionary<string,string> SelectHeads(IList<string> names,Dictionary<string,string> data)
        {
            if(names==null||names.Count>512) throw new InvalidDataException("Invalid snapshot inventory size.");
            var heads=new Dictionary<string,string>(StringComparer.Ordinal);
            var positions=new HashSet<string>(StringComparer.Ordinal);
            foreach(var name in names)
            {
                long n,prior;
                string owner=ReminderSnapshotV2.Owner(name,out n);
                if(!positions.Add(owner+"-"+n.ToString(CultureInfo.InvariantCulture))) throw new InvalidDataException("Forked snapshot.");
                string previous;
                if(heads.TryGetValue(owner,out previous))
                {
                    ReminderSnapshotV2.Owner(previous,out prior);
                    if(n<prior) continue;
                }
                heads[owner]=name;
            }
            if(data!=null)
                foreach(var key in data.Keys)
                {
                    if(!key.StartsWith("ph2-",StringComparison.Ordinal)) continue;
                    long last,current;
                    string owner=ReminderSnapshotV2.Owner(key,out last), latest;
                    if(!heads.TryGetValue(owner,out latest)) throw new IOException("Missing reminder snapshot.");
                    ReminderSnapshotV2.Owner(latest,out current);
                    if(current<last || (last==current && key!=latest)) throw new IOException("Reminder snapshot rollback.");
                }
            return heads;
        }

        private static ReminderSnapshotV2 ValidateInboxGate(IReminderSnapshotFolder folder,string space,
            IList<string> names,Dictionary<string,string> heads,Dictionary<string,string> state,bool verifyNoGatePeers=false)
        {
            string controlOwner=ReminderSnapshotV2.Hash("inbox-control:"+space);
            ReminderSnapshotV2 prep=null, active=null;
            string prepName=null,activeName=null;
            foreach(string name in names)
            {
                long seq;
                if(ReminderSnapshotV2.Owner(name,out seq)!=controlOwner) continue;
                var marker=ReminderSnapshotV2.Decode(space,name,folder.Read(name));
                if(!marker.Control||marker.Version!=3) throw new InvalidDataException("Invalid Inbox marker.");
                if(seq==1&&prep==null) { prep=marker; prepName=name; }
                else if(seq==2&&active==null) { active=marker; activeName=name; }
                else throw new InvalidDataException("Conflicting Inbox control.");
            }
            heads.Remove(controlOwner);
            string pinned;
            if(state!=null&&state.TryGetValue("inbox.prepare",out pinned)&&pinned!=prepName ||
                state!=null&&state.TryGetValue("inbox.active",out pinned)&&pinned!=activeName)
                throw new InvalidDataException("Missing or replaced Inbox control.");
            if(prep==null)
            {
                if(active!=null) throw new InvalidDataException("Inbox prepare marker missing.");
                if(verifyNoGatePeers) foreach(string name in heads.Values)
                    if(ReminderSnapshotV2.Decode(space,name,folder.Read(name)).Version!=2)
                        throw new InvalidDataException("Inbox snapshot without control.");
                return null;
            }
            if(active!=null && (active.Gate.Id!=prep.Gate.Id||active.Gate.Leader!=prep.Gate.Leader))
                throw new InvalidDataException("Conflicting Inbox identity.");
            var proof=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string name in (active??prep).Gate.Proof)
            {
                long seq;
                proof.Add(ReminderSnapshotV2.Owner(name,out seq),name);
            }
            foreach(string name in prep.Gate.Proof)
            {
                long seq;
                string owner=ReminderSnapshotV2.Owner(name,out seq);
                long currentSeq;
                if(!heads.ContainsKey(owner)||(active!=null&&!proof.ContainsKey(owner)))
                    throw new InvalidDataException("Known device missing from Inbox proof.");
                ReminderSnapshotV2.Owner(heads[owner],out currentSeq);
                if(currentSeq<seq||currentSeq==seq&&heads[owner]!=name) throw new InvalidDataException("Baseline rolled back.");
            }
            foreach(var pair in proof)
            {
                string current;
                long proofSeq,currentSeq;
                ReminderSnapshotV2.Owner(pair.Value,out proofSeq);
                if(!heads.TryGetValue(pair.Key,out current)) throw new InvalidDataException("Missing proven device.");
                ReminderSnapshotV2.Owner(current,out currentSeq);
                if(currentSeq<proofSeq||currentSeq==proofSeq&&current!=pair.Value)
                    throw new InvalidDataException("Inbox readiness rolled back.");
            }
            foreach(var head in heads)
            {
                string peerBody=folder.Read(head.Value);
                var value=ReminderSnapshotV2.Decode(space,head.Value,peerBody);
                if(value.Version==2)
                {
                    if(active!=null)
                    {
                        if(state!=null) state["inbox.blocked.legacy."+head.Value]=peerBody;
                        throw new InvalidDataException("Old reminder client found after Inbox activation.");
                    }
                    continue;
                }
                if(value.Control||value.Gate.Id!=prep.Gate.Id||value.Gate.Leader!=prep.Gate.Leader)
                    throw new InvalidDataException("Unexpected Inbox gate.");
                if(active==null&&value.Gate.Phase!="prepared") throw new InvalidDataException("Inbox activated without marker.");
                if(active!=null&&value.Gate.Phase=="prepared")
                {
                    string expected;
                    if(!value.Gate.Ready||!proof.TryGetValue(head.Key,out expected)||expected!=head.Value)
                        throw new InvalidDataException("Stale readiness snapshot after Inbox activation.");
                }
            }
            if(state!=null)
            {
                state["inbox.prepare"]=prepName; state["inbox.leader"]=prep.Gate.Leader;
                if(active!=null) { state["inbox.active"]=activeName; state["inbox.ready"]="false"; }
                if(state.ContainsKey("inbox.blocked"))
                    throw new InvalidDataException("Inbox gate blocked; recovery review required.");
            }
            return active??prep;
        }

        private ReminderSnapshotV2 CheckInboxGate(IReminderSnapshotFolder folder,Dictionary<string,string> state,
            out Dictionary<string,string> heads,bool mutation=false,IList<string> observedNames=null,bool reserveSlot=false)
        {
            try
            {
                var names=observedNames??folder.ListNames();
                if(names.Count>512||(reserveSlot&&names.Count>=512))
                    throw new IOException("Reminder snapshot inventory capacity exceeded.");
                heads=SelectHeads(names,state);
                var marker=ValidateInboxGate(folder,state["space"],names,heads,state,mutation);
                if(marker!=null) PersistSnapshotState(state,null);
                return marker;
            }
            catch(Exception error)
            {
                // Do not erase queues or frozen bytes; first observation of incompatibility freezes edits.
                if((state.ContainsKey("inbox.prepare")||state.ContainsKey("inbox.active"))&&
                    (error is InvalidDataException||error is FileNotFoundException||error.Message=="Missing reminder snapshot."||
                     error.Message=="Reminder snapshot rollback."))
                {
                    state["inbox.blocked"]="true";
                    state["inbox.blocked.reason"]=error.Message;
                    PersistSnapshotState(state,null);
                }
                throw;
            }
        }

        private static ReminderSnapshotV2.InboxGate PeerGate(ReminderSnapshotV2 marker,bool ready)
        {
            return new ReminderSnapshotV2.InboxGate { Id=marker.Gate.Id,Leader=marker.Gate.Leader,
                Phase=marker.Gate.Phase,Ready=marker.Gate.Phase=="prepared"&&ready,Proof=new List<string>() };
        }

        // Read-only UI capability flags: check=1, prepare=2, ready=4,
        // withdraw/cancel=8, activate=16, explicit safety recovery=32.
        internal int GetInboxGateActions()
        {
            string space=Local(delegate(SqliteReminderStore store){return store.ReadSyncBinding();});
            if(space==null||snapshotRoot==null||
                !Local(delegate(SqliteReminderStore store){return store.SnapshotEnabled();})) return 0;
            var state=Local(delegate(SqliteReminderStore store){return store.LoadSnapshots(space);});
            if(state.ContainsKey("inbox.blocked")) return 32;
            if(state.ContainsKey("inbox.active")) return 1;
            if(!state.ContainsKey("inbox.prepare"))
                return 1|2|(state.ContainsKey("inbox.control.attempted")&&state["inbox.control.attempted"]=="false"?8:0);
            bool ready=state.ContainsKey("inbox.ready")&&state["inbox.ready"]=="true";
            if(state.ContainsKey("inbox.withdraw")&&state["inbox.withdraw"]=="true") return 1;
            int actions=1|(ready?8:4);
            if(ready&&state.ContainsKey("inbox.leader")&&state["inbox.leader"]==state["writer"])
            {
                bool allReady=true; int peers=0;
                foreach(var pair in state)
                {
                    if(!ReminderSnapshotV2.IsName(pair.Key)) continue;
                    var peer=ReminderSnapshotV2.Decode(space,pair.Key,pair.Value);
                    if(peer.Control) continue;
                    peers++;
                    if(peer.Version!=3||!peer.Gate.Ready||peer.Gate.Phase!="prepared") allReady=false;
                }
                if(allReady&&peers>0) actions|=16;
            }
            return actions;
        }

        internal string GetInboxGateStatus()
        {
            string space=Local(delegate(SqliteReminderStore active){return active.ReadSyncBinding();});
            if(space==null) return "Inbox available locally.";
            if(snapshotRoot==null||!Local(delegate(SqliteReminderStore store){return store.SnapshotEnabled();})) return "Inbox requires snapshot synchronization.";
            var state=Local(delegate(SqliteReminderStore active){return active.LoadSnapshots(space);});
            if(state.ContainsKey("inbox.blocked")) return "Inbox blocked: incompatible or missing device/control. Local data and queued changes are retained; update all devices and retry the safety check.";
            if(state.ContainsKey("inbox.active")) return state.ContainsKey("inbox.activeVerified")&&state["inbox.activeVerified"]=="true"?
                "Inbox active.":"Inbox activated; final reconciliation pending.";
            if(state.ContainsKey("inbox.prepare"))
            {
                int peers=0, ready=0;
                foreach(var entry in state)
                {
                    if(!ReminderSnapshotV2.IsName(entry.Key)) continue;
                    var body=ReminderSnapshotV2.Decode(space,entry.Key,entry.Value);
                    if(body.Control) continue;
                    peers++;
                    if(body.Version==3 && body.Gate.Ready) ready++;
                }
                int normal=Local(delegate(SqliteReminderStore db){return db.NormalPendingCount();});
                int total=Local(delegate(SqliteReminderStore db){return db.PendingChangeCount();});
                return "Inbox readiness: "+ready+"/"+peers+". Pending ordinary: "+normal+", held: "+(total-normal)+
                    (state.ContainsKey("target")||state.ContainsKey("retire")?". Publication unsettled.":".");
            }
            int known=0;
            foreach(var pair in state) if(ReminderSnapshotV2.IsName(pair.Key)) known++;
            int pending=Local(delegate(SqliteReminderStore store){return store.NormalPendingCount();});
            int all=Local(delegate(SqliteReminderStore store){return store.PendingChangeCount();});
            int conflicts=Local(delegate(SqliteReminderStore store){return store.ReadSyncConflicts().Count;});
            string last;
            state.TryGetValue("inbox.lastSync",out last);
            return "Inbox not activated. Devices: "+known+" (application versions not verified). Pending ordinary: "+pending+
                ", held: "+(all-pending)+", conflicts: "+conflicts+". Last successful sync: "+(last??"unknown")+
                (state.ContainsKey("target")||state.ContainsKey("retire")?". Publication unsettled.":".");
        }

        private void AbandonUnsentControl(Dictionary<string,string> state)
        {
            string attempted;
            if(!state.TryGetValue("inbox.control.attempted",out attempted)||attempted!="false")
                throw new InvalidOperationException("Prior control write may have reached the cloud; retain exact plan.");
            string name=state["inbox.control.name"];
            state["inbox.abandoned.control."+name]=state["inbox.control.body"];
            state.Remove("inbox.control.name"); state.Remove("inbox.control.body"); state.Remove("inbox.control.attempted");
            PersistSnapshotState(state,null);
        }

        private void ChangeInboxControl(bool activate)
        {
            lock(SyncGate)
            {
                if(snapshotRoot==null) throw new InvalidOperationException("Snapshot synchronization required.");
                string space=Local(delegate(SqliteReminderStore active){return active.ReadSyncBinding();});
                CheckSnapshotSpace(space);
                var state=Local(delegate(SqliteReminderStore active){return active.LoadSnapshots(space);});
                var folder=snapshotRoot.SnapshotFolder();
                Dictionary<string,string> heads;
                var marker=CheckInboxGate(folder,state,out heads);
                string plan;
                if(state.TryGetValue("inbox.control.body",out plan))
                {
                    string planned=state["inbox.control.name"];
                    var exact=ReminderSnapshotV2.Decode(space,planned,plan);
                    if(exact.Gate.Phase!=(activate?"active":"prepared")||exact.Gate.Leader!=state["writer"])
                        throw new InvalidOperationException("Recover existing Inbox control plan first.");
                    if(marker==null||marker.Name(marker.Encode())!=planned)
                    {
                        // Exact bytes preserved; retry only if the known heads are unchanged.
                        var currentNames=new List<string>(heads.Values); currentNames.Sort(StringComparer.Ordinal);
                        if(String.Join("\n",currentNames)!=String.Join("\n",exact.Gate.Proof))
                        {
                            string attempted;
                            if(state.TryGetValue("inbox.control.attempted",out attempted)&&attempted=="false")
                            {
                                AbandonUnsentControl(state);
                                ChangeInboxControl(activate);
                                return;
                            }
                            throw new InvalidDataException("Inbox control plan inventory changed.");
                        }
                        if(activate&&(!state.ContainsKey("inbox.ready")||state["inbox.ready"]!="true"||
                            state.ContainsKey("inbox.withdraw")&&state["inbox.withdraw"]=="true"||
                            Local(delegate(SqliteReminderStore store){return store.NormalPendingCount()!=0;})))
                            throw new InvalidOperationException("Inbox readiness changed; review retained activation plan.");
                        Dictionary<string,string> retryHeads;
                        var retryMarker=CheckInboxGate(folder,state,out retryHeads,true,null,true);
                        currentNames=new List<string>(retryHeads.Values); currentNames.Sort(StringComparer.Ordinal);
                        if(String.Join("\n",currentNames)!=String.Join("\n",exact.Gate.Proof)||
                            activate&&(retryMarker==null||retryMarker.Sequence!=1||retryMarker.Gate.Id!=exact.Gate.Id)||
                            !activate&&retryMarker!=null)
                            throw new InvalidDataException("Inbox control plan inventory changed.");
                        state["inbox.control.attempted"]="true";
                        PersistSnapshotState(state,null);
                        if(activate&&(!state.ContainsKey("inbox.ready")||state["inbox.ready"]!="true"))
                            throw new IOException("Inbox readiness changed; retained activation plan.");
                        folder.CreateIfAbsent(planned,plan);
                    }
                    if(folder.Read(planned)!=plan) throw new IOException("Inbox control verification failed.");
                    CheckInboxGate(folder,state,out heads);
                    state.Remove("inbox.control.body"); state.Remove("inbox.control.name"); state.Remove("inbox.control.attempted");
                    PersistSnapshotState(state,null);
                    return;
                }
                if(activate ? marker==null||marker.Sequence!=1||marker.Gate.Leader!=state["writer"] : marker!=null)
                    throw new InvalidOperationException("Inbox control stage does not permit this action.");
                if(!activate)
                {
                    var pass=SynchronizeLocked();
                    if(Local(delegate(SqliteReminderStore store){return store.NormalPendingCount();})!=0||pass.ConflictCount!=0||pass.SkippedOccurrences!=0||pass.MorePending) throw new InvalidOperationException("Settle reminder sync first.");
                    Local(delegate(SqliteReminderStore store){return store.MakeInboxBackup();});
                    state=Local(delegate(SqliteReminderStore store){return store.LoadSnapshots(space);});
                    marker=CheckInboxGate(folder,state,out heads);
                    if(marker!=null) throw new InvalidOperationException("Another device prepared Inbox.");
                }
                if(state.ContainsKey("target")||state.ContainsKey("retire")||
                    activate&&(!state.ContainsKey("inbox.ready")||state["inbox.ready"]!="true"||
                        state.ContainsKey("inbox.withdraw")&&state["inbox.withdraw"]=="true")||
                    Local(delegate(SqliteReminderStore store){return store.NormalPendingCount()!=0||store.ReadSyncConflicts().Count!=0;}))
                    throw new InvalidOperationException("Settle reminder synchronization first.");
                var proof=new List<string>(heads.Values); proof.Sort(StringComparer.Ordinal);
                if(folder.ListNames().Count>(activate?511:510)) throw new InvalidOperationException("Insufficient snapshot capacity.");
                foreach(string name in proof)
                {
                    var peer=ReminderSnapshotV2.Decode(space,name,folder.Read(name));
                    if(activate ? peer.Version!=3||peer.Gate.Phase!="prepared"||!peer.Gate.Ready : peer.Version!=2)
                        throw new InvalidOperationException("Not all devices are ready.");
                }
                var control=ReminderSnapshotV2.Create(space,"inbox-control:"+space,activate?2:1,new List<ReminderSyncEnvelope>());
                control.Version=3;
                control.Gate=new ReminderSnapshotV2.InboxGate { Id=activate?marker.Gate.Id:Guid.NewGuid().ToString("D"),
                    Phase=activate?"active":"prepared",Leader=state["writer"],Ready=false,Proof=proof };
                string body=control.Encode(), target=control.Name(body);
                state["inbox.control.body"]=body; state["inbox.control.name"]=target;
                state["inbox.control.attempted"]="false";
                PersistSnapshotState(state,null);
                Dictionary<string,string> finalHeads;
                var finalMarker=CheckInboxGate(folder,state,out finalHeads,true,null,true);
                var finalProof=new List<string>(finalHeads.Values); finalProof.Sort(StringComparer.Ordinal);
                if(String.Join("\n",finalProof)!=String.Join("\n",proof)||
                    activate&&(finalMarker==null||finalMarker.Sequence!=1||finalMarker.Gate.Id!=control.Gate.Id)||
                    !activate&&finalMarker!=null)
                    throw new IOException("Inbox inventory changed; retain control plan for review.");
                if(activate&&(!state.ContainsKey("inbox.ready")||state["inbox.ready"]!="true"||
                    state.ContainsKey("inbox.withdraw")&&state["inbox.withdraw"]=="true"||
                    Local(delegate(SqliteReminderStore store){return store.NormalPendingCount()!=0;})))
                    throw new IOException("Inbox readiness changed; retain activation plan.");
                state["inbox.control.attempted"]="true";
                PersistSnapshotState(state,null);
                if(activate&&(!state.ContainsKey("inbox.ready")||state["inbox.ready"]!="true"))
                {
                    // Definitively no CreateIfAbsent invocation in this branch.
                    state["inbox.control.attempted"]="false";
                    PersistSnapshotState(state,null);
                    throw new IOException("Inbox readiness changed; retry after reconciling.");
                }
                folder.CreateIfAbsent(target,body);
                if(folder.Read(target)!=body) throw new IOException("Inbox control verification failed.");
                CheckInboxGate(folder,state,out heads);
                state.Remove("inbox.control.body"); state.Remove("inbox.control.name"); state.Remove("inbox.control.attempted");
                PersistSnapshotState(state,null);
            }
        }

        // Only an explicit, separately approved recovery can revalidate a blocked
        // gate. No outbox rows, control files, receipts or frozen bytes are removed.
        internal void ReviewInboxRecovery()
        {
            lock(SyncGate)
            {
                string space=Local(delegate(SqliteReminderStore store){return store.ReadSyncBinding();});
                CheckSnapshotSpace(space);
                var state=Local(delegate(SqliteReminderStore store){return store.LoadSnapshots(space);});
                if(!state.ContainsKey("inbox.blocked")) return;
                var folder=snapshotRoot.SnapshotFolder();
                var names=folder.ListNames();
                var heads=SelectHeads(names,state);
                var review=new Dictionary<string,string>(state,StringComparer.Ordinal);
                review.Remove("inbox.blocked"); review.Remove("inbox.activeVerified");
                var marker=ValidateInboxGate(folder,space,names,heads,review,true);
                if(marker==null) throw new InvalidDataException("Missing Inbox marker.");
                // Verify exact current bodies and all causal conflicts; no local merge yet.
                var current=ReadHeads(folder,space,heads,review,null,true);
                var exact=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
                foreach(var record in current) exact.Add(record.ObjectName(),record);
                foreach(var pair in state)
                {
                    const string prefix="inbox.blocked.legacy.";
                    if(!pair.Key.StartsWith(prefix,StringComparison.Ordinal)) continue;
                    var late=ReminderSnapshotV2.Decode(space,pair.Key.Substring(prefix.Length),pair.Value);
                    foreach(var record in late.Records)
                    {
                        ReminderSyncEnvelope evidence;
                        if(!exact.TryGetValue(record.ObjectName(),out evidence)||!record.SameEnvelope(evidence))
                            throw new InvalidDataException("Old-client changes cannot yet be proven preserved. Keep all devices updated; controlled recovery required. Local data and queues remain intact.");
                    }
                }
                review.Remove("inbox.blocked.reason");
                PersistSnapshotState(review,null);
                SynchronizeLocked();
            }
        }

        internal void PrepareInboxActivation() { ChangeInboxControl(false); }
        internal void ActivateInbox() { ChangeInboxControl(true); Synchronize(); }
        internal void MarkInboxReady() { SetInboxReady(true); }
        internal void WithdrawInboxReadiness() { SetInboxReady(false); }
        private void SetInboxReady(bool ready)
        {
            lock(SyncGate)
            {
                string space=Local(delegate(SqliteReminderStore active){return active.ReadSyncBinding();});
                CheckSnapshotSpace(space);
                var state=Local(delegate(SqliteReminderStore active){return active.LoadSnapshots(space);});
                Dictionary<string,string> heads;
                var marker=CheckInboxGate(snapshotRoot.SnapshotFolder(),state,out heads);
                if(!ready&&marker==null&&state.ContainsKey("inbox.control.body"))
                {
                    AbandonUnsentControl(state);
                    return;
                }
                if(marker==null||marker.Sequence!=1) throw new InvalidOperationException("Inbox is not preparing.");
                if(ready)
                {
                    var settled=SynchronizeLocked();
                    if(settled.ConflictCount!=0||settled.SkippedOccurrences!=0||settled.MorePending)
                        throw new InvalidOperationException("Settle reminder synchronization before readiness.");
                }
                Local<object>(delegate(SqliteReminderStore store){store.VerifyInboxReady(space,ready); return null;});
                SynchronizeLocked();
            }
        }

        private static List<ReminderSyncEnvelope> ReadHeads(IReminderSnapshotFolder folder,string space,
            Dictionary<string,string> heads,Dictionary<string,string> data,
            ReminderFieldMerge.Views views=null,bool gateVerified=false)
        {
            var all=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            if(views==null) views=new ReminderFieldMerge.Views();
            foreach(var name in heads.Values)
            {
                // Names are content-addressed, but a provider may replace a file
                // under an unchanged name. Read each current head once per pass.
                // This remains bounded by the device count, not action history.
                string body=folder.Read(name);
                var snapshot=ReminderSnapshotV2.Decode(space,name,body);
                if(snapshot.Control||(snapshot.Version==3&&!gateVerified)) throw new InvalidDataException("Unexpected Inbox gate in peer list.");
                ReminderTransferMetrics.Emit("downloaded",1);
                views.ObserveTerminalHead(snapshot);
                foreach(var e in snapshot.Records)
                {
                    views.Observe(snapshot.Writer,e);
                    string id=e.ObjectName();
                    ReminderSyncEnvelope prior;
                    if(all.TryGetValue(id,out prior)&&!prior.SameEnvelope(e)) throw new InvalidDataException("Conflicting snapshot records.");
                    all[id]=e;
                }
                if(data!=null) data[name]=body;
            }
            if(data!=null)
                foreach(var key in new List<string>(data.Keys))
                    if(key.StartsWith("ph2-",StringComparison.Ordinal)&&!heads.ContainsValue(key)) data.Remove(key);
            views.CheckIndependentAuthors(all.Values,data==null?null:data["writer"]);
            return new List<ReminderSyncEnvelope>(all.Values);
        }

        private IList<ReminderSyncEnvelope> ReadInitialInventory(ReminderSyncSpace identity,out bool legacy)
        {
            legacy=false;
            if(snapshotRoot!=null)
            {
                var folder=snapshotRoot.SnapshotFolder();
                var names=folder.ListIfPresent();
                if(names!=null && names.Count!=0)
                {
                    if(identity==null) throw new InvalidDataException("Missing cloud marker.");
                    var heads=SelectHeads(names,null);
                    var marker=ValidateInboxGate(folder,identity.SpaceId,names,heads,null);
                    return ReadHeads(folder,identity.SpaceId,heads,null,null,marker!=null);
                }
                // The preview and confirmation read the same legacy objects as
                // the transition. Retry a transient failure at that object only.
                legacy=true;
                return transport.ReadListedWithReceipts(snapshotRoot.ListNames(),
                    identity==null?null:identity.SpaceId,null,true);
            }
            legacy=true;
            return transport.ReadAll();
        }

        private void CleanSnapshot(IReminderSnapshotFolder folder,Dictionary<string,string> data)
        {
            string old;
            if(!data.TryGetValue("retire",out old)) return;
            long seq,next;
            var owner=ReminderSnapshotV2.Owner(old,out seq);
            if(owner!=ReminderSnapshotV2.Hash(data["writer"]) ||
                ReminderSnapshotV2.Owner(data["own"],out next)!=owner || next!=checked(seq+1) ||
                !data.ContainsKey(data["own"])) throw new InvalidDataException("Unverified snapshot retirement.");
            Dictionary<string,string> gateHeads;
            CheckInboxGate(folder,data,out gateHeads,true);
            folder.Retire(old);
            CheckInboxGate(folder,data,out gateHeads,true);
            data.Remove("retire");
            PersistSnapshotState(data,null);
        }

        private int PublishFrozen(IReminderSnapshotFolder folder,Dictionary<string,string> data,bool alreadyListed)
        {
            var body=data["frozen"];
            var name=data["target"];
            var exact=ReminderSnapshotV2.Decode(data["space"],name,body);
            var coverage=new ReminderSnapshotV2.Coverage(exact.Records);
            if(exact.Writer!=data["writer"]) throw new InvalidDataException("Wrong writer.");
            var receipts=new List<ReminderSyncEnvelope>();
            foreach(var line in data["receipts"].Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries))
            {
                int index=line.IndexOf(' ');
                if(index<=0) throw new InvalidDataException();
                var receipt=ReminderSyncEnvelope.Decode(line.Substring(0,index),line.Substring(index+1));
                if(!coverage.Replaces(receipt,true)) throw new InvalidDataException("Snapshot lacks pending change.");
                receipts.Add(receipt);
            }
            Dictionary<string,string> before;
            var marker=CheckInboxGate(folder,data,out before,true,null,!alreadyListed);
            if(marker!=null&&!(marker.Sequence==1&&exact.Version==2&&alreadyListed)&&
                !(marker.Sequence==2&&alreadyListed&&exact.Version==3&&exact.Gate.Ready&&
                    exact.Gate.Phase=="prepared"&&exact.Gate.Id==marker.Gate.Id&&marker.Gate.Proof.Contains(name))&&
                (exact.Version!=3||exact.Gate.Id!=marker.Gate.Id||exact.Gate.Phase!=marker.Gate.Phase))
                throw new IOException("Frozen snapshot must be reconciled with Inbox gate.");
            if(exact.Version==3&&exact.Gate.Ready&&!alreadyListed&&
                Local(delegate(SqliteReminderStore store){var local=store.LoadSnapshots(data["space"]); return local.ContainsKey("inbox.withdraw")&&local["inbox.withdraw"]=="true";}))
                throw new InvalidOperationException("Readiness invalidated by a local change.");
            if(!alreadyListed)
            {
                string earlierAttempt;
                bool definitelyUnsent=data.TryGetValue("inbox.targetAttempted",out earlierAttempt)&&earlierAttempt=="false";
                data["inbox.targetAttempted"]="true";
                PersistSnapshotState(data,null);
                if(exact.Version==3&&exact.Gate.Ready&&data.ContainsKey("inbox.ready")&&data["inbox.ready"]!="true")
                {
                    // No provider invocation has occurred within this branch.
                    if(definitelyUnsent) data["inbox.targetAttempted"]="false";
                    PersistSnapshotState(data,null);
                    throw new InvalidOperationException("Readiness invalidated before publication.");
                }
                folder.CreateIfAbsent(name,body);
            }
            ReminderTransferMetrics.Emit("verify",0);
            if(folder.Read(name)!=body) throw new IOException("Snapshot confirmation failed.");
            Dictionary<string,string> after;
            var postMarker=CheckInboxGate(folder,data,out after,true);
            string listedHead;
            after.TryGetValue(ReminderSnapshotV2.Hash(data["writer"]),out listedHead);
            bool listedExact=listedHead==name;
            if(marker!=null||postMarker!=null)
            {
                // A gated publication must be visible in the same verified
                // inventory before receipts can acknowledge local changes.
                if(!listedExact||marker==null||postMarker==null||
                    marker.Sequence!=postMarker.Sequence||marker.Gate.Id!=postMarker.Gate.Id||
                    marker.Gate.Leader!=postMarker.Gate.Leader)
                    throw new IOException("Inbox publication inventory changed; retry exact verification.");
            }
            else if(!listedExact)
            {
                // Existing v2 replicas may list the previous own head despite
                // exact successful PUT+GET. Preserve the proven receipt but
                // never retire its predecessor until the listing is fresh.
                string previous;
                data.TryGetValue("own",out previous);
                if(listedHead!=previous) throw new IOException("Unexpected writer head after publication.");
            }
            string old;
            if(data.TryGetValue("own",out old))
            {
                data["retire"]=old;
                data.Remove(old);
            }
            data["own"]=name;
            data[name]=body;
            data["phase"]="active";
            data.Remove("target"); data.Remove("frozen"); data.Remove("receipts"); data.Remove("inbox.targetAttempted");
            PersistSnapshotState(data,receipts);
            ReminderTransferMetrics.Emit("uploaded",receipts.Count);
            if(listedExact) CleanSnapshot(folder,data);
            return receipts.Count;
        }

        private void RequireLegacyProfile()
        {
            if(Local(delegate(SqliteReminderStore active){ return active.SnapshotEnabled(); }))
                throw new IOException("Legacy exchange disabled for a snapshot profile.");
        }

        private IList<ReminderSyncEnvelope> VerifiedInventory(string space,string expectedHeads=null)
        {
            if(snapshotRoot==null) { RequireLegacyProfile(); spaces.RequireBound(space); return transport.ReadAll(); }
            CheckSnapshotSpace(space);
            var folder=snapshotRoot.SnapshotFolder();
            var state=Local(delegate(SqliteReminderStore active){ return active.LoadSnapshots(space); });
            if(state.ContainsKey("target")) throw new IOException("Finish pending snapshot verification first.");
            Dictionary<string,string> heads;
            var marker=CheckInboxGate(folder,state,out heads,true);
            var fresh=new Dictionary<string,string>(StringComparer.Ordinal) { { "writer",state["writer"] } };
            var records=ReadHeads(folder,space,heads,fresh,null,marker!=null);
            Dictionary<string,string> checkedHeads;
            var checkedMarker=CheckInboxGate(folder,state,out checkedHeads,true);
            var actualNames=new List<string>(heads.Values); actualNames.Sort(StringComparer.Ordinal);
            var checkedNames=new List<string>(checkedHeads.Values); checkedNames.Sort(StringComparer.Ordinal);
            string actual=String.Join("\n",actualNames);
            if(actual!=String.Join("\n",checkedNames)||
                (marker==null?checkedMarker!=null:checkedMarker==null||checkedMarker.Gate.Id!=marker.Gate.Id||checkedMarker.Sequence!=marker.Sequence))
                throw new IOException("Cloud inventory changed; retry.");
            if(expectedHeads!=null&&expectedHeads!=actual) return null;
            if(state["phase"]=="import")
                records.AddRange(transport.ReadListedWithReceipts(spaces.ListBound(space),space,null,true));
            return records;
        }

        private ReminderSyncPassResult SynchronizeSnapshots(string space)
        {
            var data=Local(delegate(SqliteReminderStore active){ return active.LoadSnapshots(space); });
            try { CheckSnapshotSpace(space); }
            catch(Exception error)
            {
                if((data.ContainsKey("inbox.prepare")||data.ContainsKey("inbox.active"))&&
                    (error is InvalidDataException||error is FileNotFoundException||
                    (error is ReminderWebDavException&&((ReminderWebDavException)error).Status==404)||
                    error.Message=="Yandex Disk HTTP 404."))
                { data["inbox.blocked"]="true"; PersistSnapshotState(data,null); }
                throw;
            }
            var folder=snapshotRoot.SnapshotFolder();
            var names=folder.ListIfPresent();
            if(names==null)
            {
                if(data["phase"]=="active"||data.ContainsKey("target"))
                {
                    if(data.ContainsKey("inbox.prepare")||data.ContainsKey("inbox.active"))
                    { data["inbox.blocked"]="true"; PersistSnapshotState(data,null); }
                    throw new IOException("Missing snapshot directory.");
                }
                folder.EnsureFolder();
                names=folder.ListNames();
            }
            Dictionary<string,string> heads;
            var inboxMarker=CheckInboxGate(folder,data,out heads,false,names);
            string writer=data["writer"], owner=ReminderSnapshotV2.Hash(writer), mine;
            heads.TryGetValue(owner,out mine);
            if(mine!=null && !(data.ContainsKey("own") && data["own"]==mine) &&
                !(data.ContainsKey("target") && data["target"]==mine))
                throw new IOException("Another installation is using this snapshot identity.");
            int uploaded=0;
            bool terminalPassSettled=!data.ContainsKey("target")&&!data.ContainsKey("retire")&&
                !data.ContainsKey("inbox.control.body")&&!data.ContainsKey("inbox.blocked")&&
                !(data.ContainsKey("inbox.withdraw")&&data["inbox.withdraw"]=="true")&&
                !(data.ContainsKey("inbox.ready")&&data["inbox.ready"]=="true");
            if(data.ContainsKey("target"))
            {
                var frozen=ReminderSnapshotV2.Decode(space,data["target"],data["frozen"]);
                bool phaseChanged=inboxMarker!=null&&(frozen.Version!=3||frozen.Gate.Id!=inboxMarker.Gate.Id||
                    frozen.Gate.Phase!=inboxMarker.Gate.Phase);
                bool withdrawn=frozen.Version==3&&frozen.Gate.Ready&&data.ContainsKey("inbox.ready")&&data["inbox.ready"]!="true";
                string attempted;
                if(mine!=data["target"]&&(phaseChanged||withdrawn)&&
                   data.TryGetValue("inbox.targetAttempted",out attempted)&&attempted=="false")
                {
                    // Preserve the obsolete exact plan for audit; no network write was attempted,
                    // and the full outbox remains intact for a new snapshot under the current gate.
                    string key="inbox.abandoned."+data["target"];
                    data[key+".body"]=data["frozen"]; data[key+".receipts"]=data["receipts"];
                    data.Remove("target"); data.Remove("frozen"); data.Remove("receipts"); data.Remove("inbox.targetAttempted");
                    PersistSnapshotState(data,null);
                }
                if(data.ContainsKey("target"))
                {
                    uploaded=PublishFrozen(folder,data,mine==data["target"]);
                    heads[owner]=data["own"];
                }
            }
            var pending=Local(delegate(SqliteReminderStore active){ return active.ReadSnapshotPendingChanges(); });
            ReminderTransferMetrics.Emit("found",heads.Count);
            var views=new ReminderFieldMerge.Views();
            // A prepared or migrating space, unverified activation, frozen
            // upload or pending retirement cannot establish settled proof.
            if(terminalPassSettled&&data["phase"]=="active"&&!data.ContainsKey("target")&&!data.ContainsKey("retire")&&
                (inboxMarker==null||(inboxMarker.Sequence==2&&data.ContainsKey("inbox.activeVerified")&&
                    data["inbox.activeVerified"]=="true")))
            {
                views.PrepareTerminalQueue(pending);
                views.PrepareDeletedTerminalQueue(pending);
                views.PrepareHistoricalCloud();
            }
            bool refreshed=false;
            foreach(var head in heads.Values) if(!data.ContainsKey(head)) refreshed=true;
            List<ReminderSyncEnvelope> rows;
            try { rows=ReadHeads(folder,space,heads,data,views,inboxMarker!=null); }
            catch(InvalidDataException error)
            {
                if(inboxMarker!=null&&error.Message!="Resolve conflicting reminder fields on an editing device."&&
                    error.Message!="Conflicting Inbox activation and schedule.")
                { data["inbox.blocked"]="true"; PersistSnapshotState(data,null); }
                throw;
            }
            if(inboxMarker==null)
                foreach(var row in rows) if(row.SchemaVersion!=1) throw new InvalidDataException("Generation requires active Inbox gate.");
            // A failed retirement can leave a second, still valid generation.
            // Verify the newer one again before retrying its predecessor's removal.
            CleanSnapshot(folder,data);
            bool migrating=data["phase"]=="import";
            if(migrating)
            {
                var legacy=spaces.ListBound(space);
                rows.AddRange(transport.ReadListedWithReceipts(legacy,space,pending,true));
            }
            var held=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in pending) held.Add(item.RecordId);
            ReminderTransferMetrics.Emit("merge",0);
            bool hasHistoricalCloud=views.HasHistoricalCloudCandidate(rows);
            var choices=new List<ReminderSyncEnvelope>(rows); choices.AddRange(pending);
            var choiceRules=new Dictionary<string,List<ReminderSyncSeries>>(StringComparer.Ordinal);
            foreach(var entry in choices)
            {
                if(entry.Collection!="reminders"||entry.Payload==null) continue;
                List<ReminderSyncSeries> rules;
                if(!choiceRules.TryGetValue(entry.RecordId,out rules)) choiceRules.Add(entry.RecordId,rules=new List<ReminderSyncSeries>());
                rules.Add(ReminderSyncPayload.DecodeSeries(entry));
            }
            bool choiceEvidence=choices.Exists(e=> {
                var action=e.Collection=="reminder_occurrences"?ReminderSlotAction.Decode(e):null;
                List<ReminderSyncSeries> rules;
                DateTime original;
                if(action==null||!action.HasOrigin||(action.State!="skipped"&&action.State!="completed")||
                    !choiceRules.TryGetValue(action.Series,out rules)||!ReminderStore.TryParse(action.Original,out original)) return false;
                return rules.Exists(rule=> {
                    if(rule.IsInbox||rule.ScheduleEpoch!=action.ScheduleEpoch) return false;
                    var candidate=rule.ToLocalCandidate(); candidate.DueLocal=rule.DueLocal;
                    return !ReminderSlotAction.Scheduled(candidate,original);
                });
            });
            if(!choiceEvidence)
                foreach(var rules in choiceRules.Values)
                    if(rules.Count>1&&rules.Exists(rule=>!ReminderFieldMerge.SameContent(rule,rules[0])&&
                        (rule.DueLocal!=rules[0].DueLocal||rule.Repeat!=rules[0].Repeat||rule.RepeatWeekdays!=rules[0].RepeatWeekdays||
                         rule.RepeatDay!=rules[0].RepeatDay||rule.RepeatMonth!=rules[0].RepeatMonth||rule.ScheduleEpoch!=rules[0].ScheduleEpoch||
                         rule.HourInterval!=rules[0].HourInterval||rule.QuietStartHour!=rules[0].QuietStartHour||rule.QuietEndHour!=rules[0].QuietEndHour)))
                    { choiceEvidence=true; break; }
            if(inboxMarker!=null||views.InspectingTerminalQueue||views.InspectingDeletedTerminalQueue||hasHistoricalCloud||views.InspectingHistoricalCloud||choiceEvidence)
            {
                Dictionary<string,string> checkedHeads;
                var check=CheckInboxGate(folder,data,out checkedHeads,true);
                if((inboxMarker==null?check!=null:check==null||check.Gate.Id!=inboxMarker.Gate.Id||
                    check.Sequence!=inboxMarker.Sequence)||
                    checkedHeads.Count!=heads.Count) throw new IOException("Inbox inventory changed; retry.");
                foreach(var pair in heads)
                {
                    string name;
                    if(!checkedHeads.TryGetValue(pair.Key,out name)||name!=pair.Value) throw new IOException("Inbox inventory changed; retry.");
                }
                // This proof is for an exact causal terminal action, not for
                // historical retirement. After a frozen plan is finished
                // and the current head set is rechecked, safe closure can
                // proceed even while an older snapshot awaits cleanup.
                views.VerifiedChoiceInventory=data["phase"]=="active"&&!data.ContainsKey("target")&&
                    !data.ContainsKey("inbox.blocked")&&!(data.ContainsKey("inbox.ready")&&data["inbox.ready"]=="true")&&
                    !(data.ContainsKey("inbox.withdraw")&&data["inbox.withdraw"]=="true")&&
                    (inboxMarker==null||inboxMarker.Sequence==2&&data.ContainsKey("inbox.activeVerified")&&data["inbox.activeVerified"]=="true");
                views.VerifiedActiveInboxInventory=views.VerifiedChoiceInventory&&inboxMarker!=null&&inboxMarker.Sequence==2;
            }
            var applied=Local(delegate(SqliteReminderStore active){ return active.ApplyRemoteSeries(rows,space,views); });
            ReminderTransferMetrics.Emit("applied",applied.Applied);
            ReminderTransferMetrics.Emit("conflicts",applied.Conflicts.Count);
            foreach(var c in applied.Conflicts) held.Add(c.RecordId);
            var selected=applied.UploadBatch;
            bool more=false;
            var receipts=new List<ReminderSyncEnvelope>();
            foreach(var e in selected)
            {
                receipts.Add(e);
                held.Add(e.RecordId);
            }
            rows.AddRange(receipts);
            var compact=ReminderSnapshotV2.Compact(rows,DateTime.Now,held);
            bool cleanup=false;
            long seq=0;
            if(data.ContainsKey("own"))
            {
                string previous=data["own"];
                var old=ReminderSnapshotV2.Decode(space,previous,data[previous]);
                seq=old.Sequence;
                var kept=new HashSet<string>(StringComparer.Ordinal);
                foreach(var e in compact) kept.Add(e.ObjectName());
                // A superseded title in this peer's older view is harmless.
                // Only publish on read for actual deletion or retirement of slots.
                var deleted=new HashSet<string>(StringComparer.Ordinal);
                foreach(var e in compact) if(e.Collection=="reminders"&&e.Payload==null) deleted.Add(e.RecordId);
                cleanup=old.Records.Exists(e=>!kept.Contains(e.ObjectName()) &&
                    (e.Collection=="reminder_occurrences" || deleted.Contains(e.RecordId)));
            }
            if(applied.Conflicts.Exists(c=>c.Code.StartsWith("fields-",StringComparison.Ordinal)))
            {
                // Publishing a peer's disputed version would falsely imply
                // that it was observed before this device made its edit.
                if(refreshed) PersistSnapshotState(data,null);
                more=false;
            }
            else if(receipts.Count!=0 || seq==0 || cleanup ||
                inboxMarker!=null&&(seq==0||ReminderSnapshotV2.Decode(space,data["own"],data[data["own"]]).Version!=3||
                    ReminderSnapshotV2.Decode(space,data["own"],data[data["own"]]).Gate.Phase!=inboxMarker.Gate.Phase||
                    ReminderSnapshotV2.Decode(space,data["own"],data[data["own"]]).Gate.Ready!=(data.ContainsKey("inbox.ready")&&data["inbox.ready"]=="true")))
            {
                var next=ReminderSnapshotV2.Create(space,writer,checked(seq+1),compact);
                if(inboxMarker!=null)
                {
                    next.Version=3;
                    next.Gate=PeerGate(inboxMarker,data.ContainsKey("inbox.ready")&&data["inbox.ready"]=="true"&&receipts.Count==0&&applied.Conflicts.Count==0);
                }
                var coverage=new ReminderSnapshotV2.Coverage(compact);
                foreach(var row in receipts)
                    if(!coverage.Replaces(row,true)) throw new InvalidDataException("Unrepresented pending row.");
                var body=next.Encode();
                data["target"]=next.Name(body);
                data["inbox.targetAttempted"]="false";
                data["frozen"]=body;
                var exact=new StringBuilder();
                foreach(var e in receipts) exact.Append(e.ObjectName()).Append(' ').Append(e.Encode()).Append('\n');
                data["receipts"]=exact.ToString();
                PersistSnapshotState(data,null);
                uploaded+=PublishFrozen(folder,data,false);
            }
            else if(refreshed) PersistSnapshotState(data,null);
            if(inboxMarker!=null&&inboxMarker.Sequence==2&&applied.Conflicts.Count==0&&
                !data.ContainsKey("target")&&!data.ContainsKey("retire")&&
                Local(delegate(SqliteReminderStore store){return store.PendingChangeCount();})==0)
            {
                data["inbox.activeVerified"]="true";
                PersistSnapshotState(data,null);
            }
            var pass=new ReminderSyncPassResult {
                Applied=applied.Applied, Uploaded=uploaded, PendingCount=Local(delegate(SqliteReminderStore active){return active.PendingChangeCount();}),
                PublishedSpace=uploaded>0?space:null, MorePending=more, SkippedOccurrences=applied.SkippedOccurrences
            };
            if(applied.Conflicts.Count==0&&applied.SkippedOccurrences==0&&
                Local(delegate(SqliteReminderStore store){return store.NormalPendingCount();})==0&&
                !data.ContainsKey("target")&&!data.ContainsKey("retire"))
            {
                data["inbox.lastSync"]=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);
                PersistSnapshotState(data,null);
            }
            if(inboxMarker!=null)
                Local<object>(delegate(SqliteReminderStore store){store.FinishInboxWithdrawal(space); return null;});
            pass.Conflicts.AddRange(applied.Conflicts);
            return pass;
        }
    }


    internal static class ReminderSyncWire
    {
        private static readonly System.Text.RegularExpressions.Regex Format =
            new System.Text.RegularExpressions.Regex("^ph1-[0-9a-f]{64}-[1-9][0-9]*\\.json$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        internal static bool IsChangeName(string name) { return name != null && Format.IsMatch(name); }
    }

    internal sealed class ReminderMigrationReadException : IOException
    {
        internal ReminderMigrationReadException(IOException error) : base(error.Message,error) { }
    }

    internal sealed class ReminderCloudHistoryException : IOException
    {
        internal const string Code="SYNC_HISTORY_INCOMPLETE";
        internal ReminderCloudHistoryException() : base("Cloud history is incomplete or does not match the local journal.") { }
        internal static bool Is(Exception error)
        {
            for(var current=error;current!=null;current=current.InnerException)
                if(current is ReminderCloudHistoryException) return true;
            return false;
        }
    }

    internal sealed class ReminderImmutableSyncTransport
    {
        private readonly IReminderSyncObjectStore store;
        internal ReminderImmutableSyncTransport(IReminderSyncObjectStore store) { this.store = store; }

        internal IList<ReminderSyncEnvelope> ReadAll()
        {
            return ReadListed(store.ListNames(), null);
        }

        internal IList<ReminderSyncEnvelope> ReadListed(IList<string> names, string spaceId)
        {
            return ReadListedWithReceipts(names,spaceId,null);
        }

        internal IList<ReminderSyncEnvelope> ReadListedWithReceipts(IList<string> names, string spaceId,
            IList<ReminderSyncEnvelope> pending, bool migration=false)
        {
            ReminderTransferMetrics.Emit("read", 0);
            var result = new List<ReminderSyncEnvelope>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (name == ReminderSyncSpace.ObjectName) continue;
                if (!ReminderSyncWire.IsChangeName(name)) continue;
                if (!seen.Add(name)) throw new InvalidDataException("Duplicate sync object name.");
            }
            ReminderTransferMetrics.Emit("found", seen.Count);
            var receipts=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            if(pending!=null)
                foreach(var item in pending) receipts.Add(item.ObjectName(),item);
            var adapter = store as IReminderInventoryStore;
            var cache = adapter == null || spaceId == null ? null : new ReminderHistoryCache(spaceId, adapter.CacheScope);
            if (cache != null) cache.CheckListing(seen);
            try
            {
                foreach (string name in names)
                {
                    if (!seen.Contains(name)) continue;
                    ReminderSyncEnvelope existing;
                    // A missing PUT reply is not permission to write twice.
                    // Verify the current object directly, never from cache.
                    if (receipts.TryGetValue(name,out existing))
                    {
                        ReadMigrationObject(delegate { VerifyImmutable(existing); return true; },migration);
                        ReminderTransferMetrics.Emit("downloaded",1);
                        result.Add(existing);
                    }
                    else if (cache != null) result.Add(ReadMigrationObject(delegate { return cache.Get(name, adapter); },migration));
                    else
                    {
                        var body = ReadMigrationObject(delegate { return store.Read(name); },migration);
                        ReminderTransferMetrics.Emit("downloaded", 1);
                        result.Add(ReminderSyncEnvelope.Decode(name, body));
                    }
                }
            }
            finally { if (cache != null) cache.Flush(); }
            foreach(var entry in result) if(entry.SchemaVersion!=1) throw new InvalidDataException("Invalid legacy generation.");
            return result.AsReadOnly();
        }

        private static T ReadMigrationObject<T>(Func<T> read, bool migration)
        {
            for(int attempt=0;;attempt++)
            {
                try { return read(); }
                catch(IOException error)
                {
                    if(!migration || (error.Message!="Cloud request timed out." &&
                         error.Message!="Cloud network request failed.")) throw;
                    if(attempt>=2) throw new ReminderMigrationReadException(error);
                    System.Threading.Thread.Sleep(250*(attempt+1));
                }
            }
        }

        internal void PutImmutable(ReminderSyncEnvelope envelope)
        {
            if(envelope.SchemaVersion!=1) throw new InvalidDataException("Inbox generations require active snapshot transport.");
            string name = envelope.ObjectName();
            store.CreateIfAbsent(name, envelope.Encode());
            VerifyImmutable(envelope);
        }

        private void VerifyImmutable(ReminderSyncEnvelope envelope)
        {
            if(envelope.SchemaVersion!=1) throw new InvalidDataException("Invalid legacy generation.");
            string name = envelope.ObjectName();
            ReminderTransferMetrics.Emit("verify", 0);
            if (!store.Read(name).Equals(envelope.Encode(), StringComparison.Ordinal))
                throw new InvalidDataException("Conflicting immutable cloud object.");
        }
    }

    [DataContract]
    internal sealed class ReminderSyncSpace
    {
        internal const string ObjectName = "ph-space-v1.json";
        [DataMember(Name = "schemaVersion")] public int SchemaVersion = 1;
        [DataMember(Name = "spaceId")] public string SpaceId;

        private static void Validate(string id)
        {
            Guid parsed;
            if (String.IsNullOrWhiteSpace(id) || !Guid.TryParseExact(id, "D", out parsed) ||
                parsed.ToString("D") != id)
                throw new InvalidDataException("Invalid cloud space identity.");
        }

        internal static ReminderSyncSpace Decode(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > 1024) throw new InvalidDataException("Invalid space marker.");
            var value = (ReminderSyncSpace)new DataContractJsonSerializer(typeof(ReminderSyncSpace))
                .ReadObject(new MemoryStream(new UTF8Encoding(false, true).GetBytes(json)));
            if (value == null || value.SchemaVersion != 1) throw new InvalidDataException("Unsupported space marker.");
            Validate(value.SpaceId);
            return value;
        }

        internal string Encode()
        {
            Validate(SpaceId);
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(ReminderSyncSpace)).WriteObject(stream, this);
                return new UTF8Encoding(false, true).GetString(stream.ToArray());
            }
        }
    }

    internal sealed class ReminderSyncSpaceStore
    {
        private readonly IReminderSyncObjectStore store;
        internal ReminderSyncSpaceStore(IReminderSyncObjectStore store) { this.store = store; }

        internal ReminderSyncSpace Inspect()
        {
            var names = store.ListNames();
            if (!names.Contains(ReminderSyncSpace.ObjectName)) return null;
            return ReminderSyncSpace.Decode(store.Read(ReminderSyncSpace.ObjectName));
        }

        internal ReminderSyncSpace Confirm(ReminderSyncSpace expected)
        {
            var current = Inspect();
            if (!Same(current, expected)) throw new IOException("Cloud space changed; preview again.");
            if (current != null) return current;
            var proposed = new ReminderSyncSpace { SpaceId = Guid.NewGuid().ToString("D") };
            store.CreateIfAbsent(ReminderSyncSpace.ObjectName, proposed.Encode());
            var confirmed = ReminderSyncSpace.Decode(store.Read(ReminderSyncSpace.ObjectName));
            if (!Same(confirmed, proposed)) throw new IOException("Cloud space was connected elsewhere; preview again.");
            return confirmed;
        }

        internal void RequireBound(string spaceId)
        {
            ListBound(spaceId);
        }

        internal IList<string> ListBound(string spaceId)
        {
            var names = store.ListNames();
            var current = names.Contains(ReminderSyncSpace.ObjectName)
                ? ReminderSyncSpace.Decode(store.Read(ReminderSyncSpace.ObjectName)) : null;
            if (current == null || !String.Equals(current.SpaceId, spaceId, StringComparison.Ordinal))
                throw new IOException("Cloud space identity changed or is missing.");
            return names;
        }

        private static bool Same(ReminderSyncSpace left, ReminderSyncSpace right)
        {
            if (left == null || right == null) return left == right;
            return String.Equals(left.SpaceId, right.SpaceId, StringComparison.Ordinal);
        }
    }

    internal sealed class ReminderSyncFirstPreview
    {
        internal readonly ReminderInitialSeriesSync Plan;
        internal readonly ReminderSyncSpace ObservedSpace;
        internal readonly string BackupPath;
        internal int LocalAdditions { get { return Plan.Preview.DownloadIds.Count; } }
        internal int RemoteAdditions { get { return Plan.Preview.UploadIds.Count; } }
        internal int Matching { get { return Plan.Preview.MatchingIds.Count; } }
        internal int RemoteDeletions;
        internal int RemoteOccurrences;
        internal IList<string> Conflicts { get { return Plan.Preview.Conflicts; } }
        internal bool CanProceed { get { return Plan.Preview.CanProceed; } }

        internal ReminderSyncFirstPreview(ReminderInitialSeriesSync plan, ReminderSyncSpace observed, string backup)
        {
            Plan = plan; ObservedSpace = observed; BackupPath = backup;
        }
    }

    internal sealed class ReminderSyncConflict
    {
        internal string RecordId, Code, Reason;
        internal ReminderSyncConflict(string id,string code,string reason) { RecordId=id; Code=code; Reason=reason; }
    }

    internal sealed class ReminderSyncConflictException : Exception
    {
        internal readonly string Code;
        internal ReminderSyncConflictException(string code,string message) : base(message) { Code=code; }
    }

    // Current pass only, no history/statistics and never uploaded.
    internal sealed class ReminderUnmatchedDetail
    {
        internal string Id,Series,Title,Original,State,Effective,Reason;
    }

    internal sealed class ReminderSyncApplyResult
    {
        // Only revisions validated against this exact inventory may leave the writer.
        internal IList<ReminderSyncEnvelope> UploadBatch;
        internal readonly HashSet<string> CheckedSlots=new HashSet<string>(StringComparer.Ordinal);
        internal readonly List<ReminderUnmatchedDetail> Unmatched=new List<ReminderUnmatchedDetail>();
        internal int Applied, Added, Updated, Deleted, SkippedOccurrences;
        internal readonly List<ReminderSyncConflict> Conflicts = new List<ReminderSyncConflict>();
        internal bool Changed { get { return Applied > 0; } }
    }

    internal sealed class ReminderSyncPassResult
    {
        internal int PendingCount = -1;
        internal int Applied, Uploaded;
        internal string PublishedSpace;
        internal bool MorePending;
        internal int SkippedOccurrences;
        internal int ConflictCount { get { return Conflicts.Count; } }
        internal readonly List<ReminderSyncConflict> Conflicts = new List<ReminderSyncConflict>();
    }

    internal sealed class ReminderSyncResolveResult
    {
        // resolved, stale, missing or unsupported
        internal string Status;
        internal ReminderSyncPassResult Pass;
    }

    // Synchronous, UI-independent client. The caller owns the background
    // thread and user confirmation; this class never creates a space by itself.
    internal sealed partial class ReminderSyncClient
    {
        private readonly SqliteReminderStore store;
        private readonly ReminderImmutableSyncTransport transport;
        private readonly ReminderSyncSpaceStore spaces;
        private static readonly object SyncGate = new object();
        private readonly Func<Func<SqliteReminderStore,object>,object> localOperation;

        internal ReminderSyncClient(SqliteReminderStore store, IReminderSyncObjectStore objects,
            Func<Func<SqliteReminderStore,object>,object> localOperation = null)
        {
            if (store == null || objects == null) throw new ArgumentNullException();
            this.store = store;
            this.localOperation = localOperation;
            snapshotRoot = objects as IReminderSnapshotFolder;
            transport = new ReminderImmutableSyncTransport(objects);
            spaces = new ReminderSyncSpaceStore(objects);
        }

        private T Local<T>(Func<SqliteReminderStore,T> operation)
        {
            if (localOperation == null) return operation(store);
            return (T)localOperation(delegate(SqliteReminderStore active) {
                if (!Object.ReferenceEquals(store, active))
                    throw new IOException("Reminder profile changed during sync.");
                return operation(active);
            });
        }

        internal ReminderSyncFirstPreview PrepareFirstSync(string backupPath)
        {
            lock (SyncGate) { return PrepareFirstSyncLocked(backupPath); }
        }

        private ReminderSyncFirstPreview PrepareFirstSyncLocked(string backupPath)
        {
            if (String.IsNullOrWhiteSpace(backupPath)) throw new ArgumentException("backupPath");
            if (store.HasSyncBinding()) throw new InvalidOperationException("This reminder database is already connected to a cloud space.");
            var observed = spaces.Inspect();
            bool legacy;
            var inventory = ReadInitialInventory(observed,out legacy);
            if(snapshotRoot==null)
            {
                long currentRevision;
                var local=store.ReadSnapshot(out currentRevision);
                if(local.Reminders.Exists(row=>ReminderStore.IsInbox(row)||row.ScheduleEpoch!=null))
                    throw new InvalidOperationException("Inbox requires snapshot transport.");
            }
            var plan = ReminderInitialSeriesSync.Prepare(store, backupPath, inventory);
            int occurrences = 0, deletions = 0;
            var latest = new Dictionary<string, ReminderSyncEnvelope>(StringComparer.Ordinal);
            foreach (var entry in inventory)
            {
                string key = entry.Collection + "\n" + entry.RecordId;
                ReminderSyncEnvelope old;
                if (!latest.TryGetValue(key, out old) || Compare(entry, old) > 0) latest[key] = entry;
            }
            foreach (var entry in latest.Values)
            {
                if (entry.Collection == "reminder_occurrences") occurrences++;
                else if (entry.Payload == null) deletions++;
            }
            var preview = new ReminderSyncFirstPreview(plan, observed, Path.GetFullPath(backupPath));
            preview.RemoteOccurrences = occurrences;
            preview.RemoteDeletions = deletions;
            return preview;
        }

        internal ReminderDocument ConfirmFirstSync(ReminderSyncFirstPreview preview)
        {
            lock (SyncGate) { return ConfirmFirstSyncLocked(preview); }
        }

        private ReminderDocument ConfirmFirstSyncLocked(ReminderSyncFirstPreview preview)
        {
            if (preview == null || !Object.ReferenceEquals(preview.Plan.Store, store))
                throw new InvalidOperationException("The preview belongs to another database.");
            if (!preview.CanProceed) throw new InvalidOperationException("Resolve preview conflicts first.");
            var identity = spaces.Confirm(preview.ObservedSpace);
            bool legacy;
            var inventory = ReadInitialInventory(identity,out legacy);
            var result = preview.Plan.Confirm(store, inventory, identity.SpaceId);
            if(snapshotRoot!=null) PrepareSnapshotTransition(preview.BackupPath + ".v2.sqlite",legacy);
            return result;
        }

        internal ReminderSyncPassResult Synchronize()
        {
            lock (SyncGate) { return SynchronizeLocked(); }
        }

        private ReminderSyncPassResult SynchronizeLocked()
        {
            string spaceId = Local(delegate(SqliteReminderStore active) { return active.ReadSyncBinding(); });
            if (String.IsNullOrEmpty(spaceId)) throw new InvalidOperationException("Confirm first sync before exchange.");
            if(snapshotRoot!=null) return SynchronizeSnapshots(spaceId);
            RequireLegacyProfile();
            var pending = Local(delegate(SqliteReminderStore active) { return active.ReadPendingChanges(Int32.MaxValue); });
            var inventory = transport.ReadListedWithReceipts(spaces.ListBound(spaceId), spaceId, pending);
            ReminderTransferMetrics.Emit("merge",0);
            var applied = Local(delegate(SqliteReminderStore active) { return active.ApplyRemoteSeries(inventory, spaceId); });
            ReminderTransferMetrics.Emit("applied",applied.Applied);
            ReminderTransferMetrics.Emit("conflicts",applied.Conflicts.Count);
            var uploadable = applied.UploadBatch;
            bool morePending = uploadable.Count > 100;
            if (morePending)
            {
                var batch = new List<ReminderSyncEnvelope>(100);
                for (int i = 0; i < 100; i++) batch.Add(uploadable[i]);
                uploadable = batch;
            }
            int uploaded = 0;
            foreach (var envelope in uploadable)
            {
                ReminderTransferMetrics.Emit("upload",0);
                transport.PutImmutable(envelope);
                Local<object>(delegate(SqliteReminderStore active) { active.AcknowledgePending(envelope); return null; });
                uploaded++;
                ReminderTransferMetrics.Emit("uploaded",1);
            }
            var pass = new ReminderSyncPassResult
            {
                Applied = applied.Applied,
                Uploaded = uploaded,
                PendingCount = Local(delegate(SqliteReminderStore active) { return active.PendingChangeCount(); }),
                PublishedSpace = uploaded > 0 ? spaceId : null,
                MorePending = morePending,
                SkippedOccurrences = applied.SkippedOccurrences
            };
            pass.Conflicts.AddRange(applied.Conflicts);
            return pass;
        }

        // Explicit user decision for one occurrence conflict. Both sides are
        // verified against the fresh cloud inventory before anything changes.
        internal ReminderSyncResolveResult ResolveConflict(string recordId, bool keepLocal, string expectedRemoteObject, SqliteReminderStore.ReminderSyncConflictDisplay expected=null,
            string historicalChoice=null)
        {
            lock (SyncGate)
            {
                string spaceId = Local(delegate(SqliteReminderStore active) { return active.ReadSyncBinding(); });
                if (String.IsNullOrEmpty(spaceId)) throw new InvalidOperationException("Confirm first sync before exchange.");
                var inventory = VerifiedInventory(spaceId,expected==null?null:expected.InventoryHeads);
                if(inventory==null) return new ReminderSyncResolveResult { Status="stale",Pass=SynchronizeLocked() };
                string status = Local(delegate(SqliteReminderStore active) {
                    return active.ResolveOccurrenceConflict(inventory, spaceId, recordId, keepLocal, expectedRemoteObject,expected,historicalChoice);
                });
                var result = new ReminderSyncResolveResult { Status = status };
                if (status == "resolved" || status == "stale") result.Pass = SynchronizeLocked();
                return result;
            }
        }

        internal ReminderSyncResolveResult ResolveSeriesConflict(string recordId, bool keepLocal, string expectedRemoteObject, SqliteReminderStore.ReminderSyncConflictDisplay expected=null)
        {
            lock (SyncGate)
            {
                string spaceId = Local(delegate(SqliteReminderStore active) { return active.ReadSyncBinding(); });
                if (String.IsNullOrEmpty(spaceId)) throw new InvalidOperationException("Confirm first sync before exchange.");
                var inventory = VerifiedInventory(spaceId,expected==null?null:expected.InventoryHeads);
                if(inventory==null) return new ReminderSyncResolveResult { Status="stale",Pass=SynchronizeLocked() };
                string status = Local(delegate(SqliteReminderStore active) {
                    return active.ResolveSeriesConflict(inventory, spaceId, recordId, keepLocal, expectedRemoteObject,expected);
                });
                var result = new ReminderSyncResolveResult { Status = status };
                if (status == "resolved" || status == "stale") result.Pass = SynchronizeLocked();
                return result;
            }
        }

        internal static int Compare(ReminderSyncEnvelope left, ReminderSyncEnvelope right)        {
            // Series IDs are never reused; an immutable deletion wins over any live revision.
            // Occurrence tombstones retain ordinary revision semantics (a slot may be edited again).
            if (left.Collection == "reminders" && right.Collection == "reminders" &&
                left.RecordId == right.RecordId && (left.Payload == null) != (right.Payload == null))
                return left.Payload == null ? 1 : -1;
            int order = left.Counter.CompareTo(right.Counter);
            return order != 0 ? order : StringComparer.Ordinal.Compare(left.DeviceId, right.DeviceId);
        }

        private static bool Blocked(IList<ReminderSyncConflict> conflicts, ReminderSyncEnvelope envelope)
        {
            if(conflicts==null) return false;
            if(envelope.Collection!="reminders"&&envelope.Collection!="reminder_occurrences") return false;
            foreach(var conflict in conflicts)
                if(String.Equals(conflict.RecordId,envelope.RecordId,StringComparison.Ordinal)) return true;
            return false;
        }

        // SQLite returns rows in counter order. A blocked row must not hide a
        // later uploadable change behind the batch limit.
        internal static IList<ReminderSyncEnvelope> SelectUploadBatch(IList<ReminderSyncEnvelope> pending,
            IList<ReminderSyncConflict> conflicts,int limit,HashSet<string> checkedSlots=null)
        {
            if(limit<1) throw new ArgumentOutOfRangeException("limit");
            var selected=new List<ReminderSyncEnvelope>();
            if(pending==null) return selected;
            foreach(var envelope in pending)
            {
                if(envelope.UnreviewedDelete||Blocked(conflicts,envelope)) continue;
                if(checkedSlots!=null&&envelope.Collection=="reminder_occurrences"&&envelope.Payload!=null&&
                    !checkedSlots.Contains(envelope.RecordId)) continue;
                selected.Add(envelope);
                if(selected.Count>=limit) break;
            }
            return selected;
        }
    }

    // First sync confirmation token: bound to the exact database instance,
    // verified local backup and immutable remote inventory.
    internal sealed class ReminderInitialSeriesSync
    {
        private readonly SqliteReminderStore owner;
        private readonly Dictionary<string,ReminderSyncEnvelope> inventory;
        internal readonly ReminderFirstSyncSeriesPreview Preview;
        private readonly ReminderDocument local;
        internal SqliteReminderStore Store { get { return owner; } }

        private ReminderInitialSeriesSync(SqliteReminderStore owner,
            Dictionary<string,ReminderSyncEnvelope> inventory,ReminderFirstSyncSeriesPreview preview,ReminderDocument local)
        {
            this.owner=owner; this.inventory=inventory; Preview=preview; this.local=local;
        }

        private static Dictionary<string,ReminderSyncEnvelope> Capture(IEnumerable<ReminderSyncEnvelope> records)
        {
            if(records==null) throw new ArgumentNullException("records");
            var copy=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            foreach(var entry in records)
            {
                if(entry==null) throw new InvalidDataException("Missing immutable envelope.");
                string name=entry.ObjectName();
                var exact=ReminderSyncEnvelope.Decode(name,entry.Encode());
                if(exact.Collection=="reminders"&&exact.Payload!=null) ReminderSyncPayload.DecodeSeries(exact);
                ReminderSyncEnvelope old;
                if(copy.TryGetValue(name,out old)&&!old.SameEnvelope(exact))
                    throw new InvalidDataException("Conflicting immutable revision.");
                copy[name]=exact;
            }
            return copy;
        }

        private static Dictionary<string,ReminderSyncEnvelope> LatestSeries(Dictionary<string,ReminderSyncEnvelope> all,
            HashSet<string> derivedIds)
        {
            var groups=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
            foreach(var entry in all.Values)
            {
                if(entry.Collection!="reminders") continue;
                List<ReminderSyncEnvelope> group;
                if(!groups.TryGetValue(entry.RecordId,out group)) groups[entry.RecordId]=group=new List<ReminderSyncEnvelope>();
                group.Add(entry);
            }
            var result=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            foreach(var group in groups)
            {
                bool derived;
                result[group.Key]=ReminderFieldMerge.Merge(group.Value,out derived);
                if(derived&&derivedIds!=null) derivedIds.Add(group.Key);
            }
            return result;
        }

        internal static ReminderInitialSeriesSync Prepare(SqliteReminderStore store,string backup,
            IEnumerable<ReminderSyncEnvelope> records)
        {
            var all=Capture(records);
            var live=new List<ReminderSyncSeries>();
            var deleted=new List<string>();
            int occurrences=0;
            foreach(var entry in all.Values)
                if(entry.Collection=="reminder_occurrences"&&entry.Payload!=null&&
                    ReminderSlotAction.Decode(entry)==null) occurrences++;
            foreach(var entry in LatestSeries(all,null).Values)
            {
                if(entry.Payload==null) deleted.Add(entry.RecordId);
                else live.Add(ReminderSyncPayload.DecodeSeries(entry));
            }
            var preview=ReminderFirstSyncSeriesPreview.Prepare(store,backup,live,deleted,occurrences);
            long revision;
            var local=SqliteReminderStore.ReadVerifiedDatabase(preview.BackupPath,out revision);
            if(revision!=preview.Revision||store.ReadRevision()!=revision)
                throw new IOException("Preview backup changed.");
            return new ReminderInitialSeriesSync(store,all,preview,local);
        }

        internal static bool SameDocument(ReminderDocument a,ReminderDocument b)
        {
            if(a.Version!=b.Version||a.HistoryStartedLocal!=b.HistoryStartedLocal||a.Reminders.Count!=b.Reminders.Count)
                return false;
            for(int i=0;i<a.Reminders.Count;i++)
                if(!a.Reminders[i].SameState(b.Reminders[i])) return false;
            return true;
        }

        internal ReminderDocument Confirm(SqliteReminderStore store,IEnumerable<ReminderSyncEnvelope> currentRecords)
        {
            if(!Object.ReferenceEquals(store,owner)||!Preview.CanProceed)
                throw new InvalidOperationException("First sync requires an unambiguous preview for this database.");
            return Confirm(store,currentRecords,Guid.NewGuid().ToString("D"));
        }

        internal ReminderDocument Confirm(SqliteReminderStore store,IEnumerable<ReminderSyncEnvelope> currentRecords,
            string spaceId)
        {
            if(!Object.ReferenceEquals(store,owner)||!Preview.CanProceed)
                throw new InvalidOperationException("First sync requires an unambiguous preview for this database.");
            var current=Capture(currentRecords);
            if(current.Count!=inventory.Count) throw new IOException("Remote inventory changed; preview again.");
            foreach(var pair in inventory)
            {
                ReminderSyncEnvelope found;
                if(!current.TryGetValue(pair.Key,out found)||!pair.Value.SameEnvelope(found))
                    throw new IOException("Remote inventory changed; preview again.");
            }
            long backupRevision;
            ReminderDocument backedUp=SqliteReminderStore.ReadVerifiedDatabase(Preview.BackupPath,out backupRevision);
            if(backupRevision!=Preview.Revision||!SameDocument(backedUp,local))
                throw new IOException("Backup changed; preview again.");
            var derivedIds=new HashSet<string>(StringComparer.Ordinal);
            var latest=LatestSeries(inventory,derivedIds);
            long observed=0;
            foreach(var entry in inventory.Values) observed=Math.Max(observed,entry.Counter);
            return store.CommitInitialSeries(Preview.Revision,local,latest,spaceId,derivedIds,observed);
        }
    }

    internal sealed class ReminderSqlException : IOException
    {
        internal readonly int ResultCode;
        internal ReminderSqlException(int code,string message) : base(message) { ResultCode=code; }
        internal bool IsPhysicalCorruption { get { return (ResultCode&255)==11||(ResultCode&255)==26; } }
    }

    internal sealed class ReminderSqlConnection : IDisposable
    {
        private const string Dll = "winsqlite3.dll";
        private IntPtr handle;
        internal IntPtr Handle { get { return handle; } }
        internal const int Row=100, Done=101;

        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_close(IntPtr db);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr sqlite3_errmsg(IntPtr db);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_exec(IntPtr db,byte[] sql,IntPtr callback,IntPtr arg,IntPtr error);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int bytes,out IntPtr stmt,IntPtr tail);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_bind_text(IntPtr stmt,int index,byte[] text,int bytes,IntPtr destroy);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_bind_int64(IntPtr stmt,int index,long value);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_bind_null(IntPtr stmt,int index);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_bind_blob(IntPtr stmt,int index,byte[] value,int bytes,IntPtr destroy);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern long sqlite3_column_int64(IntPtr stmt,int column);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr sqlite3_column_text(IntPtr stmt,int column);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr sqlite3_column_blob(IntPtr stmt,int column);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int sqlite3_column_bytes(IntPtr stmt,int column);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr sqlite3_backup_init(IntPtr dest,byte[] destName,IntPtr source,byte[] sourceName);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_backup_step(IntPtr backup,int pages);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_backup_finish(IntPtr backup);
        internal void CopyTo(ReminderSqlConnection destination)
        {
            IntPtr backup=sqlite3_backup_init(destination.Handle,Utf8("main"),handle,Utf8("main"));
            if(backup==IntPtr.Zero) throw new IOException("SQLite backup init: "+Text(sqlite3_errmsg(destination.Handle),-1));
            int rc=0, finish;
            try { rc=sqlite3_backup_step(backup,-1); }
            finally { finish=sqlite3_backup_finish(backup); }
            destination.Check(rc,Done);
            destination.Check(finish);
        }
        internal static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s+"\0"); }
        internal static string Text(IntPtr p,int length)
        {
            if(p==IntPtr.Zero) return null;
            if(length<0) { length=0; while(Marshal.ReadByte(p,length)!=0) length++; }
            byte[] bytes=new byte[length]; Marshal.Copy(p,bytes,0,length);
            return Encoding.UTF8.GetString(bytes);
        }
        internal void Check(int rc,int expected=0)
        {
            if(rc!=expected) throw new ReminderSqlException(rc,"SQLite "+rc+": "+(handle==IntPtr.Zero?"":Text(sqlite3_errmsg(handle),-1)));
        }
        internal ReminderSqlConnection(string path,int flags)
        {
            int rc=sqlite3_open_v2(Utf8(path),out handle,flags,IntPtr.Zero);
            if(rc!=0) { try { Check(rc); } finally { Dispose(); } }
            try { Exec("PRAGMA busy_timeout=1000;"); }
            catch { Dispose(); throw; }
        }
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_get_autocommit(IntPtr db);
        internal void RequireTransaction()
        {
            if(sqlite3_get_autocommit(handle)!=0)
                throw new InvalidOperationException("Sync journal requires an enclosing SQLite transaction.");
        }
        internal void Exec(string sql) { Check(sqlite3_exec(handle,Utf8(sql),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)); }
        internal ReminderSqlStatement Prepare(string sql) { return new ReminderSqlStatement(this,sql); }
        public void Dispose()
        {
            if(handle!=IntPtr.Zero) { int rc=sqlite3_close(handle); Check(rc); handle=IntPtr.Zero; }
        }
    }

    internal sealed class ReminderSqlStatement : IDisposable
    {
        private readonly ReminderSqlConnection db;
        private IntPtr stmt;
        private static readonly IntPtr Transient=new IntPtr(-1);
        internal ReminderSqlStatement(ReminderSqlConnection db,string sql)
        {
            this.db=db;
            db.Check(ReminderSqlConnection.sqlite3_prepare_v2(db.Handle,ReminderSqlConnection.Utf8(sql),-1,out stmt,IntPtr.Zero));
        }
        internal void Bind(int i,string s)
        {
            if(s==null) db.Check(ReminderSqlConnection.sqlite3_bind_null(stmt,i));
            else { byte[] b=ReminderSqlConnection.Utf8(s); db.Check(ReminderSqlConnection.sqlite3_bind_text(stmt,i,b,b.Length-1,Transient)); }
        }
        internal void Bind(int i,long n) { db.Check(ReminderSqlConnection.sqlite3_bind_int64(stmt,i,n)); }
        internal void Bind(int i,byte[] b) { db.Check(ReminderSqlConnection.sqlite3_bind_blob(stmt,i,b,b.Length,Transient)); }
        internal bool Next()
        {
            int rc=ReminderSqlConnection.sqlite3_step(stmt);
            if(rc==ReminderSqlConnection.Row) return true;
            db.Check(rc,ReminderSqlConnection.Done); return false;
        }
        internal void Run()
        {
            db.Check(ReminderSqlConnection.sqlite3_step(stmt),ReminderSqlConnection.Done);
            db.Check(ReminderSqlConnection.sqlite3_reset(stmt));
        }
        internal long Number(int i) { return ReminderSqlConnection.sqlite3_column_int64(stmt,i); }
        internal string StringValue(int i)
        {
            IntPtr p=ReminderSqlConnection.sqlite3_column_text(stmt,i);
            return ReminderSqlConnection.Text(p,ReminderSqlConnection.sqlite3_column_bytes(stmt,i));
        }
        internal byte[] Blob(int i)
        {
            IntPtr p=ReminderSqlConnection.sqlite3_column_blob(stmt,i);
            int n=ReminderSqlConnection.sqlite3_column_bytes(stmt,i);
            if(p==IntPtr.Zero||n<=0) throw new InvalidDataException("Empty reminder payload.");
            byte[] b=new byte[n]; Marshal.Copy(p,b,0,n); return b;
        }
        public void Dispose() { if(stmt!=IntPtr.Zero) { ReminderSqlConnection.sqlite3_finalize(stmt); stmt=IntPtr.Zero; } }
    }

    // Transaction-scoped sync journal. All writes share the enclosing SQLite
    // transaction with the domain mutation; this class never commits on its own.
    internal sealed class ReminderSyncRecordRow
    {
        internal string Collection, RecordId, DeviceId, Payload;
        internal long Counter;
        internal int SchemaVersion;
    }

    internal sealed class ReminderSqlSyncJournal
    {
        private readonly ReminderSqlConnection db;
        internal ReminderSqlSyncJournal(ReminderSqlConnection db)
        {
            this.db=db;
            db.RequireTransaction();
            db.Exec("CREATE TABLE IF NOT EXISTS sync_clock(id INTEGER PRIMARY KEY CHECK(id=1),device_id TEXT NOT NULL,counter INTEGER NOT NULL CHECK(counter>=0));"+
                "CREATE TABLE IF NOT EXISTS sync_records(collection TEXT NOT NULL,record_id TEXT NOT NULL,device_id TEXT NOT NULL,counter INTEGER NOT NULL,schema_version INTEGER NOT NULL,payload TEXT,PRIMARY KEY(collection,record_id));"+
                "CREATE TABLE IF NOT EXISTS sync_outbox(device_id TEXT NOT NULL,counter INTEGER NOT NULL,collection TEXT NOT NULL,record_id TEXT NOT NULL,schema_version INTEGER NOT NULL,payload TEXT,PRIMARY KEY(device_id,counter));"+
                "CREATE TABLE IF NOT EXISTS sync_connection(id INTEGER PRIMARY KEY CHECK(id=1),space_id TEXT NOT NULL);"+
                "CREATE TABLE IF NOT EXISTS sync_conflicts(record_id TEXT PRIMARY KEY,local_payload TEXT NOT NULL,local_device TEXT NOT NULL,local_counter INTEGER NOT NULL,remote_payload TEXT,remote_device TEXT NOT NULL,remote_counter INTEGER NOT NULL,remote_object TEXT NOT NULL,detected INTEGER NOT NULL);"+
                "CREATE TABLE IF NOT EXISTS sync_series_conflicts(record_id TEXT PRIMARY KEY,kind TEXT NOT NULL,local_payload TEXT,remote_payload TEXT,remote_device TEXT NOT NULL,remote_counter INTEGER NOT NULL,remote_object TEXT NOT NULL,local_device TEXT,local_counter INTEGER,detected INTEGER NOT NULL);");
        }

        // A detected occurrence conflict kept locally for an explicit user
        // decision. It is never uploaded and never hides the pending action.
        internal sealed class ReminderSyncConflictRow
        {
            internal string RecordId,LocalPayload,LocalDevice,RemoteDevice,RemotePayload,RemoteObject;
            internal string HistoricalChoices; // local-only, removed on decision
            internal long LocalCounter,RemoteCounter,Detected;
        }

        private bool HasHistoricalChoicesColumn()
        {
            using(var read=db.Prepare("PRAGMA table_info(sync_conflicts)"))
                while(read.Next()) if(read.StringValue(1)=="historical_choices") return true;
            return false;
        }

        internal IList<ReminderSyncConflictRow> Conflicts()
        {
            db.RequireTransaction();
            var result=new List<ReminderSyncConflictRow>();
            string historical=HasHistoricalChoicesColumn()?",historical_choices":",NULL";
            using(var read=db.Prepare("SELECT record_id,local_payload,local_device,local_counter,remote_payload,remote_device,remote_counter,remote_object,detected"+historical+" FROM sync_conflicts ORDER BY record_id"))
            while(read.Next())
                result.Add(new ReminderSyncConflictRow {
                    RecordId=read.StringValue(0),LocalPayload=read.StringValue(1),LocalDevice=read.StringValue(2),
                    LocalCounter=read.Number(3),RemotePayload=read.StringValue(4),RemoteDevice=read.StringValue(5),
                    RemoteCounter=read.Number(6),RemoteObject=read.StringValue(7),Detected=read.Number(8),HistoricalChoices=read.StringValue(9)
                });
            return result.AsReadOnly();
        }

        internal ReminderSyncConflictRow FindConflict(string recordId)
        {
            foreach(ReminderSyncConflictRow row in Conflicts())
                if(row.RecordId==recordId) return row;
            return null;
        }

        internal void SaveConflict(ReminderSyncConflictRow row)
        {
            db.RequireTransaction();
            if(row==null||String.IsNullOrEmpty(row.RecordId)||String.IsNullOrEmpty(row.LocalPayload)||
                String.IsNullOrEmpty(row.LocalDevice)||String.IsNullOrEmpty(row.RemoteDevice))
                throw new InvalidDataException("Invalid reminder conflict.");
            bool historical=HasHistoricalChoicesColumn();
            if(row.HistoricalChoices!=null&&!historical)
            {
                db.Exec("ALTER TABLE sync_conflicts ADD COLUMN historical_choices TEXT;");
                historical=true;
            }
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_conflicts(record_id,local_payload,local_device,local_counter,remote_payload,remote_device,remote_counter,remote_object,detected"+(historical?",historical_choices":"")+") VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9"+(historical?",?10":"")+")"))
            {
                write.Bind(1,row.RecordId); write.Bind(2,row.LocalPayload); write.Bind(3,row.LocalDevice);
                write.Bind(4,row.LocalCounter); write.Bind(5,row.RemotePayload); write.Bind(6,row.RemoteDevice);
                write.Bind(7,row.RemoteCounter); write.Bind(8,row.RemoteObject??""); write.Bind(9,row.Detected);
                if(historical) write.Bind(10,row.HistoricalChoices);
                write.Run();
            }
        }

        internal void StoreUnmatched(IEnumerable<ReminderUnmatchedDetail> rows)
        {
            db.RequireTransaction();
            db.Exec("CREATE TABLE IF NOT EXISTS sync_unmatched(id TEXT PRIMARY KEY,series TEXT,title TEXT,original TEXT,state TEXT,effective TEXT,reason TEXT NOT NULL); DELETE FROM sync_unmatched;");
            foreach(var row in rows)
                using(var write=db.Prepare("INSERT OR REPLACE INTO sync_unmatched(id,series,title,original,state,effective,reason) VALUES(?1,?2,?3,?4,?5,?6,?7)"))
                {
                    write.Bind(1,row.Id); write.Bind(2,row.Series); write.Bind(3,row.Title); write.Bind(4,row.Original);
                    write.Bind(5,row.State); write.Bind(6,row.Effective); write.Bind(7,row.Reason); write.Run();
                }
        }
        internal List<ReminderUnmatchedDetail> Unmatched()
        {
            var rows=new List<ReminderUnmatchedDetail>();
            using(var t=db.Prepare("SELECT 1 FROM sqlite_master WHERE name='sync_unmatched' AND type='table'"))
                if(!t.Next()) return rows;
            using(var read=db.Prepare("SELECT id,series,title,original,state,effective,reason FROM sync_unmatched ORDER BY title,original,id"))
                while(read.Next()) rows.Add(new ReminderUnmatchedDetail {Id=read.StringValue(0),Series=read.StringValue(1),
                    Title=read.StringValue(2),Original=read.StringValue(3),State=read.StringValue(4),
                    Effective=read.StringValue(5),Reason=read.StringValue(6)});
            return rows;
        }
        internal void DeleteConflict(string recordId)
        {
            using(var delete=db.Prepare("DELETE FROM sync_conflicts WHERE record_id=?1"))
            { delete.Bind(1,recordId); delete.Run(); }
        }

        internal void DeleteOutboxEntry(string collection,string recordId)
        {
            using(var delete=db.Prepare("DELETE FROM sync_outbox WHERE collection=?1 AND record_id=?2"))
            { delete.Bind(1,collection); delete.Bind(2,recordId); delete.Run(); }
            if(collection=="reminders") ReleaseBase(recordId);
        }

        private void ReleaseBase(string id)
        {
            if(!UsesSnapshots()) return;
            using(var q=db.Prepare("DELETE FROM sync_v2_base WHERE id=?1 AND NOT EXISTS (SELECT 1 FROM sync_outbox WHERE collection='reminders' AND record_id=?1)"))
            { q.Bind(1,id); q.Run(); }
        }

        internal string[] FieldBase(string id)
        {
            using(var q=db.Prepare("SELECT revisions FROM sync_v2_base WHERE id=?1"))
            { q.Bind(1,id); return q.Next()?q.StringValue(0).Split(';'):new string[0]; }
        }

        internal void RememberBase(ReminderSyncEnvelope previous)
        {
            var clocks=ReminderFieldMerge.Revisions(previous,ReminderSyncPayload.DecodeSeries(previous));
            using(var q=db.Prepare("INSERT OR IGNORE INTO sync_v2_base VALUES(?1,?2)"))
            { q.Bind(1,previous.RecordId); q.Bind(2,String.Join(";",clocks)); q.Run(); }
        }

        internal void DeleteRecord(string collection,string recordId)
        {
            using(var delete=db.Prepare("DELETE FROM sync_records WHERE collection=?1 AND record_id=?2"))
            { delete.Bind(1,collection); delete.Bind(2,recordId); delete.Run(); }
        }

        internal string SlotBase(string id)
        {
            using(var table=db.Prepare("SELECT 1 FROM sqlite_master WHERE name='sync_slot_base' AND type='table'"))
                if(!table.Next()) return null;
            using(var q=db.Prepare("SELECT remote FROM sync_slot_base WHERE id=?1"))
            { q.Bind(1,id);return q.Next()?q.StringValue(0):null; }
        }

        internal void SetSlotBase(string recordId,string remoteObject)
        {
            db.Exec("CREATE TABLE IF NOT EXISTS sync_slot_base(id TEXT PRIMARY KEY,remote TEXT NOT NULL);");
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_slot_base(id,remote) VALUES(?1,?2)"))
            { write.Bind(1,recordId); write.Bind(2,remoteObject??""); write.Run(); }
        }

        internal void ForgetCoveredSlot(string id)
        {
            using(var q=db.Prepare("SELECT 1 FROM sync_outbox WHERE collection='reminder_occurrences' AND record_id=?1 "+
                "UNION ALL SELECT 1 FROM reminders WHERE id=?1 UNION ALL SELECT 1 FROM sync_conflicts WHERE record_id=?1"))
            { q.Bind(1,id); if(q.Next()) return; }
            DeleteRecord("reminder_occurrences",id);
            using(var q=db.Prepare("DELETE FROM sync_slot_base WHERE id=?1"))
            { q.Bind(1,id); q.Run(); }
        }

        internal sealed class ReminderSeriesConflictRow
        {
            internal string RecordId,Kind,LocalPayload,RemotePayload,RemoteDevice,RemoteObject,LocalDevice;
            internal long RemoteCounter,LocalCounter,Detected;
        }

        internal IList<ReminderSeriesConflictRow> SeriesConflicts()
        {
            db.RequireTransaction();
            var result=new List<ReminderSeriesConflictRow>();
            using(var read=db.Prepare("SELECT record_id,kind,local_payload,remote_payload,remote_device,remote_counter,remote_object,local_device,local_counter,detected FROM sync_series_conflicts ORDER BY record_id"))
            while(read.Next())
                result.Add(new ReminderSeriesConflictRow {
                    RecordId=read.StringValue(0),Kind=read.StringValue(1),LocalPayload=read.StringValue(2),
                    RemotePayload=read.StringValue(3),RemoteDevice=read.StringValue(4),RemoteCounter=read.Number(5),
                    RemoteObject=read.StringValue(6),LocalDevice=read.StringValue(7),LocalCounter=read.Number(8),
                    Detected=read.Number(9)
                });
            return result.AsReadOnly();
        }

        internal ReminderSeriesConflictRow FindSeriesConflict(string recordId)
        {
            foreach(var row in SeriesConflicts())
                if(row.RecordId==recordId) return row;
            return null;
        }

        internal void SaveSeriesConflict(ReminderSeriesConflictRow row)
        {
            db.RequireTransaction();
            if(row==null||String.IsNullOrEmpty(row.RecordId)||String.IsNullOrEmpty(row.Kind)||
                String.IsNullOrEmpty(row.RemoteDevice)) throw new InvalidDataException("Invalid series conflict.");
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_series_conflicts(record_id,kind,local_payload,remote_payload,remote_device,remote_counter,remote_object,local_device,local_counter,detected) VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10)"))
            {
                write.Bind(1,row.RecordId); write.Bind(2,row.Kind); write.Bind(3,row.LocalPayload);
                write.Bind(4,row.RemotePayload); write.Bind(5,row.RemoteDevice); write.Bind(6,row.RemoteCounter);
                write.Bind(7,row.RemoteObject??""); write.Bind(8,row.LocalDevice); write.Bind(9,row.LocalCounter);
                write.Bind(10,row.Detected); write.Run();
            }
        }

        internal void DeleteSeriesConflict(string recordId)
        {
            using(var delete=db.Prepare("DELETE FROM sync_series_conflicts WHERE record_id=?1"))
            { delete.Bind(1,recordId); delete.Run(); }
        }

        internal string BoundSpaceId()
        {
            db.RequireTransaction();
            using(var read=db.Prepare("SELECT space_id FROM sync_connection WHERE id=1"))
                return read.Next()?read.StringValue(0):null;
        }

        internal void BindSpace(string spaceId)
        {
            db.RequireTransaction();
            Guid parsed;
            if(String.IsNullOrWhiteSpace(spaceId)||!Guid.TryParseExact(spaceId,"D",out parsed)||
                parsed.ToString("D")!=spaceId)
                throw new InvalidDataException("Invalid cloud space identity.");
            using(var write=db.Prepare("INSERT INTO sync_connection(id,space_id) VALUES(1,?1)"))
            { write.Bind(1,spaceId); write.Run(); }
        }

        internal void RequireSpace(string spaceId)
        {
            if(!String.Equals(BoundSpaceId(),spaceId,StringComparison.Ordinal))
                throw new IOException("Database is not bound to this cloud space.");
        }

        internal void EnsureClock()
        {
            db.RequireTransaction();
            string deviceId; long counter=Clock(out deviceId);
            WriteClock(deviceId,counter);
        }

        internal string Device()
        {
            string device;
            Clock(out device);
            return device;
        }

        internal bool AuthoredHere(ReminderSyncEnvelope value)
        {
            string device;
            Clock(out device);
            return device==value.DeviceId;
        }

        internal bool HasHistory()
        {
            using(var read=db.Prepare("SELECT (SELECT COUNT(*) FROM sync_clock)+(SELECT COUNT(*) FROM sync_records)+(SELECT COUNT(*) FROM sync_outbox)"))
                return !read.Next()||read.Number(0)!=0;
        }

        internal void ObserveCounter(long counter)
        {
            db.RequireTransaction();
            if(counter<1) throw new InvalidDataException("Invalid remote revision.");
            string deviceId; long clock=Clock(out deviceId);
            WriteClock(deviceId,Math.Max(clock,counter));
        }

        internal bool UsesSnapshots()
        {
            using(var q=db.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sync_v2'"))
                return q.Next();
        }

        internal IList<ReminderSyncRecordRow> Records()
        {
            db.RequireTransaction();
            var result=new List<ReminderSyncRecordRow>();
            using(var read=db.Prepare("SELECT collection,record_id,device_id,counter,schema_version,payload FROM sync_records ORDER BY collection,record_id"))
            while(read.Next())
                result.Add(new ReminderSyncRecordRow {
                    Collection=read.StringValue(0),RecordId=read.StringValue(1),DeviceId=read.StringValue(2),
                    Counter=read.Number(3),SchemaVersion=checked((int)read.Number(4)),Payload=read.StringValue(5)
                });
            return result.AsReadOnly();
        }

        private static ReminderSyncEnvelope Read(ReminderSqlStatement row)
        {
            var value=new ReminderSyncEnvelope { Collection=row.StringValue(0),RecordId=row.StringValue(1),
                DeviceId=row.StringValue(2),Counter=row.Number(3),SchemaVersion=checked((int)row.Number(4)),Payload=row.StringValue(5) };
            value.ObjectName(); // Reject invalid persisted entries.
            return value;
        }

        internal ReminderSyncEnvelope Current(string collection,string id)
        {
            using(var read=db.Prepare("SELECT collection,record_id,device_id,counter,schema_version,payload FROM sync_records WHERE collection=?1 AND record_id=?2"))
            {
                read.Bind(1,collection); read.Bind(2,id);
                return read.Next()?Read(read):null;
            }
        }

        private long Clock(out string deviceId)
        {
            using(var read=db.Prepare("SELECT device_id,counter FROM sync_clock WHERE id=1"))
            {
                if(read.Next())
                {
                    deviceId=read.StringValue(0);
                    long value=read.Number(1);
                    if(String.IsNullOrWhiteSpace(deviceId)||value<0)
                        throw new InvalidDataException("Invalid sync clock.");
                    return value;
                }
            }
            deviceId=Guid.NewGuid().ToString("D");
            return 0;
        }

        private void WriteClock(string deviceId,long counter)
        {
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_clock(id,device_id,counter) VALUES(1,?1,?2)"))
            { write.Bind(1,deviceId); write.Bind(2,counter); write.Run(); }
        }

        private void WriteRecord(ReminderSyncEnvelope value,bool enqueue)
        {
            value.ObjectName();
            using(var write=db.Prepare("INSERT OR REPLACE INTO sync_records(collection,record_id,device_id,counter,schema_version,payload) VALUES(?1,?2,?3,?4,?5,?6)"))
                BindAndRun(write,value);
            if(!enqueue) return;
            // Older writers name their columns explicitly. Their deletes must
            // remain unverified even when they reopen an upgraded database.
            if(value.Payload==null&&!HasDeleteReviewColumn())
                db.Exec("ALTER TABLE sync_outbox ADD COLUMN reviewed_delete INTEGER NOT NULL DEFAULT 0;");
            string columns=value.Payload==null?",reviewed_delete":"";
            string values=value.Payload==null?",1":"";
            using(var write=db.Prepare("INSERT INTO sync_outbox(collection,record_id,device_id,counter,schema_version,payload"+
                columns+") VALUES(?1,?2,?3,?4,?5,?6"+values+")"))
                BindAndRun(write,value);
        }

        private bool HasDeleteReviewColumn()
        {
            using(var read=db.Prepare("PRAGMA table_info(sync_outbox)"))
                while(read.Next()) if(read.StringValue(1)=="reviewed_delete") return true;
            return false;
        }

        private static void BindAndRun(ReminderSqlStatement write,ReminderSyncEnvelope value)
        {
            write.Bind(1,value.Collection); write.Bind(2,value.RecordId); write.Bind(3,value.DeviceId);
            write.Bind(4,value.Counter); write.Bind(5,value.SchemaVersion); write.Bind(6,value.Payload); write.Run();
        }

        internal static int PayloadSchema(string payload)
        {
            if(payload==null) return 1;
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(new UTF8Encoding(false,true).GetBytes(payload),System.Xml.XmlDictionaryReaderQuotas.Max))
                while(reader.Read()) if(reader.Depth==1&&reader.NodeType==System.Xml.XmlNodeType.Element&&reader.LocalName=="scheduleEpoch")
                    return 2;
            return 1;
        }

        internal ReminderSyncEnvelope RecordLocal(string collection,string id,string payload,bool stampFields=false,
            bool forceSchedule=false)
        {
            db.RequireTransaction();
            string deviceId;
            long clock=Clock(out deviceId);
            ReminderSyncEnvelope previous=Current(collection,id);
            if(collection=="reminders" && previous!=null && previous.Payload!=null && UsesSnapshots())
                RememberBase(previous);
            long next=checked(Math.Max(clock,previous==null?0:previous.Counter)+1);
            var value=new ReminderSyncEnvelope { Collection=collection,RecordId=id,DeviceId=deviceId,
                Counter=next,SchemaVersion=PayloadSchema(payload),Payload=payload };
            if(stampFields&&payload!=null) value.Payload=ReminderFieldMerge.Stamp(value,previous,forceSchedule);
            value.ObjectName();
            WriteClock(deviceId,next);
            WriteRecord(value,true);
            return value;
        }

        // Returns false for stale or identical replay. The caller's domain
        // mutation is executed only for a newer change, without an outbox echo.
        internal bool ApplyRemote(ReminderSyncEnvelope incoming,Action mutation)
        {
            db.RequireTransaction(); incoming.ObjectName();
            ReminderSyncEnvelope previous=Current(incoming.Collection,incoming.RecordId);
            int order=previous==null?1:incoming.Counter.CompareTo(previous.Counter);
            if(previous!=null&&order==0) order=StringComparer.Ordinal.Compare(incoming.DeviceId,previous.DeviceId);
            if(order==0&&!incoming.SameEnvelope(previous))
                throw new InvalidDataException("Conflicting immutable revision.");
            if(previous!=null) order=ReminderSyncClient.Compare(incoming,previous);
            string deviceId; long clock=Clock(out deviceId);
            WriteClock(deviceId,Math.Max(clock,incoming.Counter));
            if(order<=0) return false;
            mutation();
            WriteRecord(incoming,false);
            return true;
        }

        internal IList<ReminderSyncEnvelope> Pending(int limit)
        {
            if(limit<1) throw new ArgumentOutOfRangeException("limit");
            var result=new List<ReminderSyncEnvelope>();
            string reviewed=HasDeleteReviewColumn()?"reviewed_delete":"0";
            using(var read=db.Prepare("SELECT collection,record_id,device_id,counter,schema_version,payload,"+
                reviewed+" FROM sync_outbox ORDER BY counter,device_id LIMIT ?1"))
            {
                read.Bind(1,limit);
                while(read.Next())
                {
                    var entry=Read(read);
                    entry.UnreviewedDelete=entry.Payload==null&&read.Number(6)!=1;
                    result.Add(entry);
                }
            }
            return result.AsReadOnly();
        }

        // Only acknowledge the exact persisted envelope after successful
        // provider read-back. A lost response leaves the row durable.
        internal void Acknowledge(ReminderSyncEnvelope receipt)
        {
            RemoveExactPending(receipt);
        }

        internal bool RemoveExactPending(ReminderSyncEnvelope receipt)
        {
            db.RequireTransaction(); receipt.ObjectName();
            ReminderSyncEnvelope stored;
            using(var read=db.Prepare("SELECT collection,record_id,device_id,counter,schema_version,payload FROM sync_outbox WHERE device_id=?1 AND counter=?2"))
            {
                read.Bind(1,receipt.DeviceId); read.Bind(2,receipt.Counter);
                stored=read.Next()?Read(read):null;
            }
            if(stored==null) return false;
            if(!stored.SameEnvelope(receipt)) throw new InvalidDataException("Receipt does not match outbox.");
            using(var delete=db.Prepare("DELETE FROM sync_outbox WHERE device_id=?1 AND counter=?2"))
            { delete.Bind(1,receipt.DeviceId); delete.Bind(2,receipt.Counter); delete.Run(); }
            if(receipt.Collection=="reminders") ReleaseBase(receipt.RecordId);
            return true;
        }
    }

    internal sealed partial class SqliteReminderStore : IReminderStore
    {
        private const string Schema="CREATE TABLE metadata(id INTEGER PRIMARY KEY CHECK(id=1),schema_version INTEGER NOT NULL,revision INTEGER NOT NULL,document_version INTEGER NOT NULL,history_started TEXT);"+
            "CREATE TABLE reminders(id TEXT PRIMARY KEY NOT NULL,ordinal INTEGER NOT NULL,due TEXT,status INTEGER NOT NULL,series TEXT,payload BLOB NOT NULL);"+
            "CREATE INDEX reminders_due ON reminders(due,status); CREATE INDEX reminders_series ON reminders(series,due);";
        private readonly string path;
        private readonly object gate=new object();
        private Dictionary<string,Entry> snapshot;
        private long revision;
        private int version;
        private string boundary;
        internal bool IsInitialRevision { get { lock(gate) return snapshot!=null&&revision==1; } }
        private sealed class Entry
        {
            internal readonly ReminderItem Item;
            internal readonly int Ordinal;
            internal Entry(ReminderItem item,int ordinal) { Item=item.Copy(); Ordinal=ordinal; }
        }
        internal SqliteReminderStore(string path) { this.path=Path.GetFullPath(path); }

        private static int Status(ReminderItem item) { return item.TaskSkipped?2:ReminderStore.IsTaskCompleted(item)?1:0; }
        private static string Series(ReminderItem item) { return !String.IsNullOrEmpty(item.ParentId)?item.ParentId:item.Repeat=="once"?null:item.Id; }
        private static void PromoteDocument(ReminderDocument document)
        {
            if(document.Reminders.Exists(row=>ReminderStore.IsInbox(row)||row.ScheduleEpoch!=null)) document.Version=2;
        }
        private static Dictionary<string,Entry> Capture(ReminderDocument document,Dictionary<string,Entry> previous)
        {
            if(document==null||document.Reminders==null||(document.Version!=1&&document.Version!=2)||!ReminderStore.ValidHistoryBoundary(document))
                throw new InvalidDataException("Unsupported reminder document.");
            var entries=new Dictionary<string,Entry>(document.Reminders.Count,StringComparer.Ordinal);
            for(int i=0;i<document.Reminders.Count;i++)
            {
                ReminderItem item=document.Reminders[i];
                if(!ReminderStore.IsValid(item)||entries.ContainsKey(item.Id)||
                    (document.Version==1&&(ReminderStore.IsInbox(item)||item.ScheduleEpoch!=null)))
                    throw new InvalidDataException("Invalid or duplicate reminder ID.");
                Entry old;
                entries.Add(item.Id,previous!=null&&previous.TryGetValue(item.Id,out old)&&old.Ordinal==i&&old.Item.SameState(item)
                    ?old:new Entry(item,i));
            }
            return entries;
        }
        private static byte[] Serialize(ReminderItem item,DataContractJsonSerializer serializer)
        {
            using(var stream=new MemoryStream()) { serializer.WriteObject(stream,item); return stream.ToArray(); }
        }
        private static ReminderItem Deserialize(byte[] bytes,DataContractJsonSerializer serializer)
        {
            using(var stream=new MemoryStream(bytes,false)) return (ReminderItem)serializer.ReadObject(stream);
        }
        private static void WriteChanges(ReminderSqlConnection db,Dictionary<string,Entry> previous,Dictionary<string,Entry> next)
        {
            if(previous!=null)
            using(var delete=db.Prepare("DELETE FROM reminders WHERE id=?1"))
            foreach(var pair in previous)
            {
                if(next.ContainsKey(pair.Key)) continue;
                delete.Bind(1,pair.Key); delete.Run();
            }
            var serializer=new DataContractJsonSerializer(typeof(ReminderItem));
            // INSERT OR REPLACE is supported by old Windows SQLite versions.
            using(var write=db.Prepare("INSERT OR REPLACE INTO reminders(id,ordinal,due,status,series,payload) VALUES(?1,?2,?3,?4,?5,?6)"))
            foreach(var pair in next)
            {
                Entry old;
                if(previous!=null&&previous.TryGetValue(pair.Key,out old)&&Object.ReferenceEquals(old,pair.Value)) continue;
                var item=pair.Value.Item;
                write.Bind(1,item.Id); write.Bind(2,pair.Value.Ordinal); write.Bind(3,item.DueLocal);
                write.Bind(4,Status(item)); write.Bind(5,Series(item)); write.Bind(6,Serialize(item,serializer)); write.Run();
            }
        }
        private static long Metadata(ReminderSqlConnection db,out int documentVersion,out string history)
        {
            using(var read=db.Prepare("SELECT schema_version,revision,document_version,history_started FROM metadata WHERE id=1"))
            {
                if(!read.Next()||(read.Number(0)!=1&&read.Number(0)!=2)||read.Number(1)<1||(read.Number(2)!=1&&read.Number(2)!=2))
                    throw new InvalidDataException("Unsupported reminder database schema.");
                long rev=read.Number(1); documentVersion=(int)read.Number(2); history=read.StringValue(3);
                return rev;
            }
        }
        private static ReminderDocument ReadDocument(ReminderSqlConnection db,out long rev)
        {
            int v; string h; rev=Metadata(db,out v,out h);
            var document=new ReminderDocument { Version=v,HistoryStartedLocal=h,StoreRevision=rev };
            var serializer=new DataContractJsonSerializer(typeof(ReminderItem));
            using(var read=db.Prepare("SELECT id,ordinal,due,status,series,payload FROM reminders ORDER BY ordinal"))
            while(read.Next())
            {
                ReminderItem item=Deserialize(read.Blob(5),serializer);
                if(!ReminderStore.IsValid(item)||item.Id!=read.StringValue(0)||read.Number(1)!=document.Reminders.Count||
                    item.DueLocal!=read.StringValue(2)||Status(item)!=read.Number(3)||Series(item)!=read.StringValue(4))
                    throw new InvalidDataException("Reminder database row is inconsistent.");
                document.Reminders.Add(item);
            }
            return document;
        }

        // Explicit preparation only. No implicit creation, deletion or fallback
        // when a database already exists or a JSON source cannot be read safely.
        internal static void CreateFromJson(string jsonPath,string dbPath)
        {
            string warning; bool safe;
            if(!File.Exists(jsonPath)) throw new FileNotFoundException("Migration source missing.",jsonPath);
            ReminderDocument document=new JsonReminderStore(jsonPath).Load(out warning,out safe);
            if(!safe) throw new InvalidDataException(warning);
            Create(dbPath,document);
        }
        internal static void Create(string dbPath,ReminderDocument document)
        {
            Create(dbPath,document,1);
        }
        internal static void Create(string dbPath,ReminderDocument document,long initialRevision)
        {
            if(initialRevision<1) throw new ArgumentOutOfRangeException("initialRevision");
            var entries=Capture(document,null);
            dbPath=Path.GetFullPath(dbPath);
            if(File.Exists(dbPath)) throw new IOException("Reminder database already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath));
            string temp=dbPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var db=new ReminderSqlConnection(temp,6))
                {
                    db.Exec("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                    db.Exec(Schema);
                    using(var write=db.Prepare("INSERT INTO metadata VALUES(1,2,?1,?2,?3)"))
                    { write.Bind(1,initialRevision); write.Bind(2,document.Version); write.Bind(3,document.HistoryStartedLocal); write.Run(); }
                    WriteChanges(db,null,entries); db.Exec("COMMIT;");
                }
                using(var verify=new ReminderSqlConnection(temp,1))
                {
                    long rev; var loaded=ReadDocument(verify,out rev);
                    Capture(loaded,null);
                    if(rev!=initialRevision||loaded.Version!=document.Version||loaded.HistoryStartedLocal!=document.HistoryStartedLocal||
                        loaded.Reminders.Count!=document.Reminders.Count) throw new InvalidDataException("Migration verification failed.");
                    for(int i=0;i<loaded.Reminders.Count;i++)
                        if(!loaded.Reminders[i].SameState(document.Reminders[i])) throw new InvalidDataException("Migration row differs.");
                    using(var integrity=verify.Prepare("PRAGMA integrity_check"))
                        if(!integrity.Next()||integrity.StringValue(0)!="ok"||integrity.Next()) throw new InvalidDataException("Migration integrity check failed.");
                }
                // No overwrite even if another process created the destination.
                File.Move(temp,dbPath);
            }
            finally
            {
                foreach(string suffix in new[]{"","-journal","-wal","-shm"})
                    try { if(File.Exists(temp+suffix)) File.Delete(temp+suffix); } catch(Exception e) { ConfigStore.Log(e); }
            }
        }
        private void MigrateInboxSchema()
        {
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                long schema;
                using(var q=db.Prepare("SELECT schema_version FROM metadata WHERE id=1"))
                { if(!q.Next()) throw new InvalidDataException("Missing schema."); schema=q.Number(0); }
                if(schema==2) { db.Exec("COMMIT;"); return; }
                if(schema!=1) throw new InvalidDataException("Unsupported schema.");
                long revisionBefore;
                var original=ReadDocument(db,out revisionBefore);
                Capture(original,null);
                string backup=path+".before-inbox-"+Guid.NewGuid().ToString("N")+".sqlite";
                if(CreateSnapshot(backup)!=revisionBefore) throw new InvalidDataException("Migration backup mismatch.");
                db.Exec("CREATE TABLE reminders_v2(id TEXT PRIMARY KEY NOT NULL,ordinal INTEGER NOT NULL,due TEXT,status INTEGER NOT NULL,series TEXT,payload BLOB NOT NULL);"+
                    "INSERT INTO reminders_v2 SELECT id,ordinal,due,status,series,payload FROM reminders;"+
                    "DROP TABLE reminders; ALTER TABLE reminders_v2 RENAME TO reminders;"+
                    "CREATE INDEX reminders_due ON reminders(due,status); CREATE INDEX reminders_series ON reminders(series,due);"+
                    "UPDATE metadata SET schema_version=2 WHERE id=1;");
                long revisionAfter;
                var migrated=ReadDocument(db,out revisionAfter);
                Capture(migrated,null);
                if(revisionAfter!=revisionBefore||!ReminderInitialSeriesSync.SameDocument(original,migrated))
                    throw new InvalidDataException("Migration changed reminders.");
                using(var q=db.Prepare("PRAGMA integrity_check"))
                    if(!q.Next()||q.StringValue(0)!="ok"||q.Next()) throw new InvalidDataException("Migration integrity failed.");
                db.Exec("COMMIT;");
            }
        }

        public ReminderDocument Load(out string warning,out bool safeToSave)
        {
            lock(gate)
            {
                snapshot=null; warning=null; safeToSave=false;
                try
                {
                    MigrateInboxSchema();
                    using(var db=new ReminderSqlConnection(path,1))
                    {
                        db.Exec("BEGIN;");
                        long rev; var document=ReadDocument(db,out rev);
                        var loaded=Capture(document,null);
                        db.Exec("COMMIT;");
                        revision=rev; version=document.Version; boundary=document.HistoryStartedLocal;
                        snapshot=loaded; safeToSave=true; return document;
                    }
                }
                catch(Exception e)
                {
                    snapshot=null; safeToSave=false; ConfigStore.Log(e);
                    warning=UiLanguage.T("Не удалось прочитать SQLite. Запись запрещена. ","Could not read SQLite. Saving is disabled. ")+e.Message;
                    return new ReminderDocument();
                }
            }
        }
        // Portable backup readers must never refresh the writer's expected
        // revision or clear its cached state. Read on a separate connection.
        internal long ReadRevision()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                int v; string h;
                return Metadata(db,out v,out h);
            }
        }

        internal ReminderDocument ReadSnapshot(out long snapshotRevision)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                db.Exec("BEGIN;");
                var document=ReadDocument(db,out snapshotRevision);
                Capture(document,null);
                db.Exec("COMMIT;");
                return document;
            }
        }

        internal static ReminderDocument ReadVerifiedDatabase(string filename,out long snapshotRevision)
        {
            using(var db=new ReminderSqlConnection(filename,1))
            {
                db.Exec("BEGIN;");
                var document=ReadDocument(db,out snapshotRevision);
                Capture(document,null);
                using(var integrity=db.Prepare("PRAGMA integrity_check"))
                    if(!integrity.Next()||integrity.StringValue(0)!="ok"||integrity.Next())
                        throw new InvalidDataException("Reminder snapshot integrity check failed.");
                db.Exec("COMMIT;");
                return document;
            }
        }

        // A standalone, validated SQLite snapshot, not a raw copy of an open
        // database. Never overwrite an existing backup or the live database.
        internal long CreateSnapshot(string destination)
        {
            destination=Path.GetFullPath(destination);
            if(String.Equals(destination,path,StringComparison.OrdinalIgnoreCase)||File.Exists(destination))
                throw new IOException("Reminder snapshot destination already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temp=Path.Combine(Path.GetDirectoryName(destination),Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                lock(gate)
                {
                    long expected;
                    using(var source=new ReminderSqlConnection(path,1))
                    {
                        source.Exec("BEGIN;");
                        int v; string h;
                        expected=Metadata(source,out v,out h);
                        using(var target=new ReminderSqlConnection(temp,6))
                        {
                            target.Exec("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;");
                            source.CopyTo(target);
                            // Ensure a standalone rollback-journal database even
                            // if a future source uses WAL.
                            target.Exec("PRAGMA journal_mode=DELETE;");
                        }
                        source.Exec("COMMIT;");
                    }
                    long actual;
                    ReadVerifiedDatabase(temp,out actual);
                    if(actual!=expected) throw new InvalidDataException("Reminder snapshot revision mismatch.");
                    if(File.Exists(temp+"-wal")||File.Exists(temp+"-shm")||File.Exists(temp+"-journal"))
                        throw new IOException("Reminder snapshot has unresolved sidecar files.");
                    File.Move(temp,destination);
                    return actual;
                }
            }
            finally
            {
                foreach(string suffix in new[]{"","-journal","-wal","-shm"})
                    try { if(File.Exists(temp+suffix)) File.Delete(temp+suffix); } catch(Exception e) { ConfigStore.Log(e); }
            }
        }

        // The initial sync preview must be built from the exact verified
        // backup, never independently read from a moving live database.
        // No cloud access or write to the live profile occurs here.
        internal ReminderDocument PrepareFirstSyncSnapshot(string destination,out long snapshotRevision)
        {
            lock(gate)
            {
                long captured=CreateSnapshot(destination);
                ReminderDocument document=ReadVerifiedDatabase(destination,out snapshotRevision);
                if(snapshotRevision!=captured||ReadRevision()!=captured)
                    throw new IOException("Reminder database changed during sync preparation. Preview again.");
                return document;
            }
        }

        // Restore logical data through the current writer transaction. Do not
        // replace the live database file or rewind its revision: other loaded
        // writers must continue to detect stale state after rollback.
        internal void RestoreSnapshot(string filename,bool rollback=false)
        {
            filename=Path.GetFullPath(filename);
            if(String.Equals(filename,path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Cannot restore a database from itself.");
            lock(gate)
            using(var probe=new ReminderSqlConnection(path,2))
            {
                probe.Exec("BEGIN IMMEDIATE;");
                bool connected=SyncTablesExist(probe)&&new ReminderSqlSyncJournal(probe).HasHistory();
                probe.Exec("COMMIT;");
                if(connected) throw new IOException("Full restore is unavailable while cloud sync is connected. Use the connected device to restore individual reminders.");
            }
            long ignored;
            ReminderDocument restored=ReadVerifiedDatabase(filename,out ignored);
            // This is an explicitly verified restore into an unbound profile,
            // not an edit based on a stale live snapshot. The active writer
            // still checks its own current revision and advances it on commit.
            restored.StoreRevision=null;
            if(!rollback) restored.HoldRestoredReminders(ReadSyncBinding()!=null);
            Save(restored);
        }

        // Add-only first sync. Remote domain rows, local bootstrap and
        // tombstone/receipt state are all committed in the same transaction.
        // This is not called by the live application yet.
        internal ReminderDocument CommitInitialSeries(long expectedRevision,ReminderDocument expected,
            IDictionary<string,ReminderSyncEnvelope> latest,string spaceId,HashSet<string> derivedIds,long observed)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                long actualRevision;
                ReminderDocument current=ReadDocument(db,out actualRevision);
                if(actualRevision!=expectedRevision||!ReminderInitialSeriesSync.SameDocument(current,expected))
                    throw new IOException("Local data changed; preview again.");
                var journal=new ReminderSqlSyncJournal(db);
                if(journal.HasHistory()||journal.BoundSpaceId()!=null)
                    throw new InvalidOperationException("Initial sync has already been recorded.");
                var byId=new Dictionary<string,ReminderItem>(StringComparer.Ordinal);
                foreach(var item in current.Reminders) byId.Add(item.Id,item);
                var additions=new List<ReminderItem>();
                if(observed>0) journal.ObserveCounter(observed);
                foreach(var entry in latest.Values)
                {
                    if(entry.Collection!="reminders") throw new InvalidDataException("Unsupported initial sync collection.");
                    ReminderItem existing;
                    byId.TryGetValue(entry.RecordId,out existing);
                    if(entry.Payload==null)
                    {
                        // Reconnecting must not undo an explicit "keep here" decision.
                        if(existing!=null&&(!existing.SyncLocalOnly||!String.IsNullOrEmpty(existing.ParentId)))
                            throw new InvalidDataException("Deletion conflicts with local reminder.");
                    }
                    else
                    {
                        ReminderSyncSeries series=ReminderSyncPayload.DecodeSeries(entry);
                        ReminderItem candidate=series.ToLocalCandidate();
                        if(existing!=null)
                        {
                            // Preserve exact local state and delivery cursor.
                            if(ReminderSyncSeries.Project(existing).Encode()!=ReminderSyncSeries.Project(candidate).Encode())
                                throw new InvalidDataException("Same-ID conflict.");
                        }
                        else additions.Add(candidate);
                    }
                    if(derivedIds.Contains(entry.RecordId)) journal.RecordLocal(entry.Collection,entry.RecordId,entry.Payload);
                    else journal.ApplyRemote(entry,delegate { });
                }
                foreach(var row in current.Reminders)
                {
                    if(!String.IsNullOrEmpty(row.ParentId)||ReminderStore.IsTaskClosed(row)||
                        ReminderSyncSeries.IsLocalOnly(row)||latest.ContainsKey(row.Id))
                        continue;
                    ReminderSyncSeries series=ReminderSyncSeries.Project(row);
                    series.ToLocalCandidate();
                    journal.RecordLocal("reminders",row.Id,series.Encode(),true);
                    if(series.WireSchema==2)
                    {
                        db.Exec("CREATE TABLE IF NOT EXISTS sync_inbox_held(id TEXT PRIMARY KEY NOT NULL);");
                        using(var hold=db.Prepare("INSERT INTO sync_inbox_held VALUES(?1)"))
                        { hold.Bind(1,row.Id); hold.Run(); }
                    }
                }
                journal.EnsureClock();
                journal.BindSpace(spaceId);
                ReminderDocument merged=current.Stage();
                additions.Sort(delegate(ReminderItem a,ReminderItem b) { return StringComparer.Ordinal.Compare(a.Id,b.Id); });
                merged.Reminders.AddRange(additions);
                var previous=Capture(current,null);
                PromoteDocument(merged); var next=Capture(merged,previous);
                WriteChanges(db,previous,next);
                long newRevision=checked(actualRevision+1);
                using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
                { update.Bind(1,newRevision); update.Bind(2,merged.Version); update.Run(); }
                db.Exec("COMMIT;");
                snapshot=next; revision=newRevision; version=merged.Version; boundary=merged.HistoryStartedLocal;
                merged.MarkPersisted(newRevision);
                return merged;
            }
        }

        // Write the series first so an action can reference a newly created rule.
        // A legacy writer could persist a local move before assigning its
        // first revision. Recover only its last matching ownership marker on
        // rollover. Never import an event list or re-export a peer's edits.
        private static bool RecoverLegacyMove(ReminderSqlConnection db, string id, string space,
            string due, ReminderSlotAction action)
        {
            Guid parsed;
            if(!Guid.TryParseExact(space,"D",out parsed)||parsed.ToString("D")!=space) return false;
            using(var read=db.Prepare("SELECT payload FROM reminders WHERE id=?1"))
            {
                read.Bind(1,id);
                if(!read.Next()) return false;
                var payload=new System.Xml.XmlDocument { XmlResolver=null };
                using(var reader=JsonReaderWriterFactory.CreateJsonReader(read.Blob(0),System.Xml.XmlDictionaryReaderQuotas.Max))
                    payload.Load(reader);
                var row=payload.DocumentElement;
                if(row["timeAuditKey"]!=null || row["timeAuditSpace"]!=null || row["timeChanges"]==null) return false;
                var last=row["timeChanges"].LastChild as System.Xml.XmlElement;
                DateTime stamp,from;
                if(last==null || last["captureSpace"]==null || last["captureSpace"].InnerText!=space ||
                    last["kind"]==null || last["kind"].InnerText!=action.State ||
                    last["toLocal"]==null || last["toLocal"].InnerText!=due ||
                    last["fromLocal"]==null || !ReminderStore.TryParse(last["fromLocal"].InnerText,out from) ||
                    last["fromLocal"].InnerText==due || last["changedLocal"]==null ||
                    !ReminderStore.TryParse(last["changedLocal"].InnerText,out stamp)) return false;
                action.ChangedLocal=last["changedLocal"].InnerText;
                return true;
            }
        }

        private static void JournalLocalChanges(ReminderSqlConnection db, ReminderSqlSyncJournal journal,
            Dictionary<string,Entry> previous,Dictionary<string,Entry> next)
        {
            foreach(var pair in previous)
            {
                if(next.ContainsKey(pair.Key)) continue;
                if(!String.IsNullOrEmpty(pair.Value.Item.ParentId)) continue;
                var existing=journal.Current("reminders",pair.Key);
                if(existing!=null&&existing.Payload!=null)
                    journal.RecordLocal("reminders",pair.Key,null);
            }
            foreach(var pair in next)
            {
                ReminderItem item=pair.Value.Item;
                if(!String.IsNullOrEmpty(item.ParentId)||item.SyncLocalOnly) continue;
                if(ReminderStore.IsTaskClosed(item)||ReminderSyncSeries.IsLocalOnly(item))
                {
                    // One-offs share their row with the occurrence. Keep the
                    // known anchor and never infer activation from delivery.
                    Entry old;
                    if(item.Repeat!="once"||!previous.TryGetValue(pair.Key,out old)) continue;
                    bool open=!ReminderStore.IsTaskClosed(item)||item.SkipReason=="dayEnded";
                    bool title=open&&old.Item.Title!=item.Title;
                    bool active=open&&item.ExplicitlyActive.HasValue&&old.Item.ExplicitlyActive!=item.ExplicitlyActive;
                    if(!title&&!active&&old.Item.Favorite==item.Favorite) continue;
                    var known=journal.Current("reminders",item.Id);
                    if(known==null||known.Payload==null) continue;
                    var schedule=ReminderSyncPayload.DecodeSeries(known);
                    if(schedule.Repeat!="once") continue;
                    if(title) schedule.Title=item.Title;
                    if(active) schedule.Active=item.ExplicitlyActive.Value;
                    schedule.Favorite=item.Favorite;
                    if(ReminderFieldMerge.SameContent(ReminderSyncPayload.DecodeSeries(known),schedule)) continue;
                    schedule.FieldRevisions=null;
                    journal.RecordLocal("reminders",item.Id,schedule.Encode(),true);
                    continue;
                }
                string payload;
                try { payload=ReminderSyncSeries.Project(item).Encode(); }
                catch(InvalidDataException) { continue; }
                ReminderSyncEnvelope current=journal.Current("reminders",item.Id);
                if(current!=null&&(current.Payload==null||ReminderFieldMerge.SameContent(
                    ReminderSyncPayload.DecodeSeries(current),ReminderSyncSeries.Project(item)))) continue;
                journal.RecordLocal("reminders",item.Id,payload,true);
            }
            // Project only changed rows in the very same transaction. A timer
            // tick, later action or midnight rollover must not erase a user's
            // intent before the next successful inventory read.
            string changed=ReminderStore.ToValue(DateTime.Now);
            // Preserve the v1 ordering of counters for multi-row commands.
            var changes=new SortedDictionary<string,ReminderSlotAction>(StringComparer.Ordinal);
            foreach(var pair in next)
            {
                Entry old,root;
                var item=pair.Value.Item;
                if(item.Repeat!="once"||item.SyncLocalOnly||
                    (previous.TryGetValue(pair.Key,out old)&&Object.ReferenceEquals(old,pair.Value))) continue;
                bool once=String.IsNullOrEmpty(item.ParentId);
                if(!next.TryGetValue(once?item.Id:item.ParentId,out root)||root.Item.SyncLocalOnly) continue;
                DateTime slot;
                if(!ReminderStore.TryParse(item.OriginalDueLocal??(once?item.SyncAnchorLocal??item.DueLocal:null),out slot)||
                    slot.Second!=0) continue;
                var action=ReminderSlotAction.Project(item,root.Item,slot);
                if(action==null&&item.SkipReason=="dayEnded"&&old!=null&&!old.Item.AwaitingRestoreCheck&&
                    !root.Item.AwaitingRestoreCheck&&!old.Item.SyncLocalOnly&&old.Item.ParentId==item.ParentId&&
                    !ReminderStore.IsTaskClosed(old.Item)&&old.Item.OriginalDueLocal!=null&&
                    old.Item.OriginalDueLocal==item.OriginalDueLocal)
                {
                    action=ReminderSlotAction.Project(old.Item,root.Item,slot);
                    if(action==null || journal.Current("reminder_occurrences",action.Id)!=null ||
                        journal.FindConflict(action.Id)!=null ||
                        !RecoverLegacyMove(db,item.Id,journal.BoundSpaceId(),old.Item.DueLocal,action)) continue;
                }
                if(action==null) continue;
                var rule=journal.Current("reminders",root.Item.Id);
                if(rule==null||rule.Payload==null) continue;
                changes[action.Id]=action;
            }
            foreach(var action in changes.Values)
            {
                var prior=journal.Current("reminder_occurrences",action.Id);
                if(!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(prior)))
                    journal.RecordLocal("reminder_occurrences",action.Id,action.WithOrigin(prior,action.ChangedLocal??changed).Encode());
            }
        }

        internal bool HasSyncBinding()
        {
            return ReadSyncBinding()!=null;
        }

        private static bool SyncTablesExist(ReminderSqlConnection db)
        {
            using(var read=db.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sync_connection' LIMIT 1"))
                return read.Next();
        }

        internal string ReadSyncBinding()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                if(!SyncTablesExist(db)) return null;
                using(var read=db.Prepare("SELECT space_id FROM sync_connection WHERE id=1"))
                    return read.Next()?read.StringValue(0):null;
            }
        }

        // A space owns its own history and clock. Do not copy its tombstones or
        // device identity into a new account. No remote or domain rows are deleted.
        internal bool DisconnectSync(string expectedSpace, Action clearCredentials)
        {
            if(String.IsNullOrEmpty(expectedSpace)) throw new InvalidOperationException();
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(expectedSpace);
                if(SnapshotEnabled())
                    using(var pending=db.Prepare("SELECT 1 FROM sync_v2 WHERE k IN ('target','retire')"))
                        if(pending.Next()) return false;
                long currentRevision;
                if(journal.Pending(1).Count!=0||HasUnsharedSlot(ReadDocument(db,out currentRevision),journal))
                { db.Exec("ROLLBACK;"); return false; }
                db.Exec("DROP TABLE IF EXISTS sync_v2_base; DROP TABLE IF EXISTS sync_v2; DROP TABLE IF EXISTS sync_inbox_held; DELETE FROM sync_connection; DELETE FROM sync_records; DELETE FROM sync_clock; "+
                    "DROP TABLE IF EXISTS sync_slot_base; DROP TABLE IF EXISTS sync_unmatched; DELETE FROM sync_conflicts; DELETE FROM sync_series_conflicts;");
                clearCredentials();
                db.Exec("COMMIT;");
                return true;
            }
        }

        internal int PendingChangeCount()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                if(!SyncTablesExist(db)) return 0;
                using(var read=db.Prepare("SELECT COUNT(*) FROM sync_outbox"))
                {
                    if(!read.Next()) throw new InvalidDataException("Missing pending count.");
                    return checked((int)read.Number(0));
                }
            }
        }

        internal IList<ReminderSyncEnvelope> ReadPendingChanges(int limit)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                IList<ReminderSyncEnvelope> pending=journal.Pending(limit);
                db.Exec("COMMIT;");
                return pending;
            }
        }

        internal IList<ReminderSyncEnvelope> ReadSnapshotPendingChanges()
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                IList<ReminderSyncEnvelope> result=Publishable(db,journal.Pending(Int32.MaxValue));
                db.Exec("COMMIT;");
                return result;
            }
        }

        internal bool HasPendingChanges()
        {
            return ReadPendingChanges(1).Count!=0;
        }

        internal void AcknowledgePending(ReminderSyncEnvelope receipt)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                var journal=new ReminderSqlSyncJournal(db);
                journal.Acknowledge(receipt);
                if(receipt.Collection=="reminders"&&receipt.Payload==null&&!receipt.UnreviewedDelete&&
                    receipt.SameEnvelope(journal.Current(receipt.Collection,receipt.RecordId)))
                    RetirePendingActions(journal,receipt.RecordId,receipt);
                db.Exec("COMMIT;");
            }
        }

        // An explicitly deleted future reminder can supersede an unpublished
        // move. Keep it until the reviewed delete has a receipt. The other
        // caller is an explicit decision to keep the entire series local.
        private static void RetirePendingActions(ReminderSqlSyncJournal journal,string series,ReminderSyncEnvelope deletion)
        {
            foreach(var item in journal.Pending(Int32.MaxValue))
            {
                if(item.Collection!="reminder_occurrences"||item.Payload==null) continue;
                var action=ReminderSlotAction.Decode(item);
                if(action==null||action.Series!=series||journal.FindConflict(item.RecordId)!=null) continue;
                if(deletion!=null&&(item.DeviceId!=deletion.DeviceId||item.Counter>=deletion.Counter||
                    action.State=="completed"||action.State=="skipped")) continue;
                if(journal.RemoveExactPending(item)&&item.SameEnvelope(journal.Current(item.Collection,item.RecordId)))
                    journal.DeleteRecord(item.Collection,item.RecordId);
            }
        }

        // Pre-upgrade changes may only have a reminder row. Do not lose that
        // association on disconnect before a successful inventory read.
        private static bool HasUnsharedSlot(ReminderDocument doc,ReminderSqlSyncJournal journal)
        {
            foreach(var row in doc.Reminders)
            {
                if(row.Repeat!="once") continue;
                bool once=String.IsNullOrEmpty(row.ParentId);
                DateTime slot;
                if(!ReminderStore.TryParse(row.OriginalDueLocal??(once?row.SyncAnchorLocal??row.DueLocal:null),out slot)||
                    slot.Second!=0) continue;
                var parent=journal.Current("reminders",once?row.Id:row.ParentId);
                if(parent==null||parent.Payload==null) continue;
                var rule=ReminderSyncPayload.DecodeSeries(parent).ToLocalCandidate();
                var action=ReminderSlotAction.Project(row,rule,slot);
                if(action==null||!ReminderSlotAction.Scheduled(rule,slot)) continue;
                var prior=ReminderSlotAction.Decode(journal.Current("reminder_occurrences",action.Id));
                if(!ReminderSlotAction.Same(prior,action)) return true;
            }
            return false;
        }

        private void PrepareSlotMigration(ReminderSqlConnection db,long expected)
        {
            using(var query=db.Prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sync_slot_base'"))
                if(query.Next()) return;
            string folder=AppProfile.IsCustomDataDirectory?
                BackupAutomation.ValidateRoot(Path.Combine(ConfigStore.DirectoryPath,"Backups")):
                Path.Combine(ConfigStore.DirectoryPath,"reminders-sync");
            if(Directory.Exists(folder)&&(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Unsafe reminder backup folder.");
            // BEGIN IMMEDIATE excludes other writers. The snapshot uses a second
            // read-only connection before this transaction changes any pages.
            if(CreateSnapshot(Path.Combine(folder,"before-actions-"+Guid.NewGuid().ToString("N")+".sqlite"))!=expected)
                throw new ReminderHistoryRevisionException();
            db.Exec("CREATE TABLE sync_slot_base(id TEXT PRIMARY KEY,remote TEXT NOT NULL);");
        }

        private static bool IsPastClosedLocalAction(ReminderItem row,ReminderSlotAction action)
        {
            DateTime original, due, effective, completed;
            var today=DateTime.Today;
            if(!ReminderStore.TryParse(action.Original,out original)||original>=today||
                !ReminderStore.TryParse(row.DueLocal,out due)||due>=today) return false;
            if(row.CompletedLocal!=null&&
                (!ReminderStore.TryParse(row.CompletedLocal,out completed)||completed>=today)) return false;
            return action.State=="skipped"&&row.TaskSkipped&&action.Effective==null ||
                action.State=="completed"&&row.TaskCompleted==true&&
                ReminderStore.TryParse(action.Effective,out effective)&&effective<today;
        }

        // Reconcile only historical legacy terminal changes for which the
        // complete verified snapshot inventory provides positive evidence.
        // These are not upload receipts. Retire the exact pending revision
        // (and only its own absent, covered journal baseline) transactionally.
        // The normal checked-slot/conflict rules remain unchanged.
        private static IList<ReminderSyncEnvelope> ReconcileHistoricalQueue(ReminderSqlConnection db,
            ReminderDocument doc,ReminderSqlSyncJournal journal,ReminderSyncApplyResult result,
            IList<ReminderSyncEnvelope> pending,ReminderFieldMerge.Views views)
        {
            if(views==null||!views.InspectingTerminalQueue||result.Conflicts.Count!=0||
                journal.Conflicts().Count!=0||journal.SeriesConflicts().Count!=0) return pending;
            var all=journal.Pending(Int32.MaxValue);
            var counts=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var row in all)
            {
                int n; counts.TryGetValue(row.RecordId,out n); counts[row.RecordId]=n+1;
            }
            var retired=new HashSet<string>(StringComparer.Ordinal);
            foreach(var entry in all)
            {
                if(entry.Collection!="reminder_occurrences"||entry.SchemaVersion!=1||
                    counts[entry.RecordId]!=1||!journal.AuthoredHere(entry)||InboxHeld(db,entry)) continue;
                var action=ReminderSlotAction.Decode(entry);
                if(!ReminderFieldMerge.Views.PastTerminal(action)||counts.ContainsKey(action.Series)) continue;
                var root=doc.Reminders.Find(row=>row.Id==action.Series&&String.IsNullOrEmpty(row.ParentId));
                if(root==null||root.Repeat=="once"||root.SyncLocalOnly||root.AwaitingRestoreCheck||
                    root.ScheduleEpoch!=action.ScheduleEpoch||ReminderStore.IsInbox(root)||
                    (root.ExcludedSlots!=null&&Array.IndexOf(root.ExcludedSlots,action.Original)>=0)) continue;
                if(doc.Reminders.Exists(row=>row.Id==action.Id||(row.ParentId==action.Series&&
                    (row.OriginalDueLocal==action.Original||row.DueLocal==action.Original)))) continue;
                var settled=journal.Current("reminders",action.Series);
                if(settled==null||settled.Payload==null) continue;
                var rule=ReminderSyncPayload.DecodeSeries(settled);
                if(rule.IsInbox||rule.ScheduleEpoch!=action.ScheduleEpoch||rule.Repeat=="once") continue;
                ReminderSyncSeries projected;
                try { projected=ReminderSyncSeries.Project(root); }
                catch(InvalidDataException) { continue; }
                if(!ReminderFieldMerge.SameContent(rule,projected)) continue;
                DateTime original,effective,anchor;
                if(!ReminderStore.TryParse(action.Original,out original)||
                    !ReminderStore.TryParse(action.Effective??action.Original,out effective)||
                    !ReminderStore.TryParse(rule.DueLocal,out anchor)) continue;
                // Explicit conflict-resolution evidence is never retired
                // through this automatic historical path.
                using(var prior=db.Prepare("SELECT 1 FROM sync_slot_base WHERE id=?1"))
                { prior.Bind(1,action.Id); if(prior.Next()) continue; }
                ReminderSyncEnvelope winner;
                if(!views.TerminalProof(entry,settled,out winner)) continue;
                var baseline=journal.Current(entry.Collection,entry.RecordId);
                if(winner==null)
                {
                    if(action.HasOrigin||original>=anchor||effective>=anchor||
                        !entry.SameEnvelope(baseline)) continue;
                    if(!journal.RemoveExactPending(entry)) continue;
                    journal.ForgetCoveredSlot(entry.RecordId);
                    if(journal.Current(entry.Collection,entry.RecordId)!=null)
                        throw new InvalidDataException("Historical slot retirement was not exact.");
                }
                else
                {
                    if(!ReminderSlotAction.Scheduled(rule.ToLocalCandidate(),original)||
                        (!entry.SameEnvelope(baseline)&&!winner.SameEnvelope(baseline))) continue;
                    journal.ApplyRemote(winner,delegate {});
                    if(!winner.SameEnvelope(journal.Current(entry.Collection,entry.RecordId))||
                        !journal.RemoveExactPending(entry))
                        throw new InvalidDataException("Historical duplicate reconciliation was not exact.");
                }
                retired.Add(entry.ObjectName());
            }
            if(retired.Count==0) return pending;
            return new List<ReminderSyncEnvelope>(pending).FindAll(entry=>!retired.Contains(entry.ObjectName()));
        }

        // This is not an upload receipt or permission to delete a reminder.
        // A root has already been deleted and the exact immutable tombstone
        // has been accepted. Clear only its proven obsolete terminal actions
        // and their own absent journal baseline in this same transaction.
        private static IList<ReminderSyncEnvelope> ReconcileDeletedTerminalQueue(ReminderSqlConnection db,
            ReminderDocument doc,ReminderSqlSyncJournal journal,ReminderSyncApplyResult result,
            IList<ReminderSyncEnvelope> pending,ReminderFieldMerge.Views views,
            Dictionary<string,ReminderSyncEnvelope> inventory)
        {
            if(views==null||!views.VerifiedChoiceInventory||!views.InspectingDeletedTerminalQueue||
                !journal.UsesSnapshots()) return pending;
            var all=new List<ReminderSyncEnvelope>(journal.Pending(Int32.MaxValue));
            var byId=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
            foreach(var entry in all)
            {
                if(entry.Collection!="reminder_occurrences") continue;
                List<ReminderSyncEnvelope> rows;
                if(!byId.TryGetValue(entry.RecordId,out rows))
                    byId.Add(entry.RecordId,rows=new List<ReminderSyncEnvelope>());
                rows.Add(entry);
            }
            var retired=new HashSet<string>(StringComparer.Ordinal);
            foreach(var pair in byId)
            {
                string id=pair.Key;
                var queued=pair.Value;
                var latest=ReminderFieldMerge.Latest(queued);
                var action=ReminderSlotAction.Decode(latest);
                if(!TerminalAction(action)||!latest.SameEnvelope(journal.Current(latest.Collection,id))||
                    journal.SlotBase(id)!=null||journal.FindConflict(id)!=null||
                    journal.FindSeriesConflict(id)!=null||journal.FindConflict(action.Series)!=null||
                    journal.FindSeriesConflict(action.Series)!=null||InboxHeld(db,action.Series)||InboxHeld(db,id)||
                    result.Conflicts.Exists(c=>c.RecordId==id||c.RecordId==action.Series)||
                    doc.Reminders.Exists(row=>row.Id==id||row.Id==action.Series||row.ParentId==action.Series)||
                    all.Exists(row=>row.RecordId==action.Series)) continue;
                var deletion=journal.Current("reminders",action.Series);
                ReminderSyncEnvelope observed;
                if(deletion==null||deletion.Payload!=null||!journal.AuthoredHere(deletion)||
                    !inventory.TryGetValue(deletion.ObjectName(),out observed)||!deletion.SameEnvelope(observed)||
                    // Keep all potential conflicts on a present cloud slot for normal review.
                    new List<ReminderSyncEnvelope>(inventory.Values).Exists(e=>e.Collection==latest.Collection&&e.RecordId==id))
                    continue;
                if(queued.Exists(entry=>{
                    var candidate=ReminderSlotAction.Decode(entry);
                    return !journal.AuthoredHere(entry)||InboxHeld(db,entry)||
                        !ReminderSlotAction.Same(action,candidate)||
                        candidate.BaseCounter!=action.BaseCounter||candidate.BaseDevice!=action.BaseDevice||
                        !views.DeletedTerminalProof(entry,deletion);
                })) continue;
                foreach(var entry in queued)
                {
                    if(!journal.RemoveExactPending(entry))
                        throw new InvalidDataException("Deleted-series terminal retirement was not exact.");
                    retired.Add(entry.ObjectName());
                }
                journal.ForgetCoveredSlot(id);
                if(journal.Current(latest.Collection,id)!=null)
                    throw new InvalidDataException("Deleted-series terminal baseline was not retired.");
            }
            if(retired.Count==0) return pending;
            return new List<ReminderSyncEnvelope>(pending).FindAll(entry=>!retired.Contains(entry.ObjectName()));
        }

        // A freshly joined peer may see the compacted terminal reply and
        // the deterministic separate reminder without the old open base.
        // The successor identity plus the ordered author-written root/action
        // proves this specific user decision. Do not infer any unrelated old
        // terminal from a larger counter or from a name prefix alone.
        private static bool HasDetachedChoiceProof(ReminderSyncEnvelope terminal,ReminderSlotAction old,
            Dictionary<string,List<ReminderSyncEnvelope>> groups,ReminderSqlSyncJournal journal,IList<ReminderSyncEnvelope> pending)
        {
            if(old==null||old.State!="skipped"||!old.HasOrigin||terminal==null) return false;
            string id=ConflictSuccessorId(old.Id,true);
            List<ReminderSyncEnvelope> roots;
            if(!groups.TryGetValue("reminders\n"+id,out roots)) return false;
            bool derived;
            var root=ReminderFieldMerge.Merge(roots,out derived);
            if(root==null||root.Payload==null||root.DeviceId!=terminal.DeviceId||
                journal.FindConflict(id)!=null||journal.FindSeriesConflict(id)!=null||new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==id)) return false;
            var rule=ReminderSyncPayload.DecodeSeries(root);
            if(derived||roots.Exists(e=>e.Payload==null||!ReminderFieldMerge.SameContent(rule,ReminderSyncPayload.DecodeSeries(e)))) return false;
            DateTime due;
            if(rule.IsInbox||rule.Repeat!="once"||rule.ScheduleEpoch!=old.ScheduleEpoch||
                !ReminderStore.TryParse(rule.DueLocal,out due)) return false;
            var localRule=rule.ToLocalCandidate();
            string nextId=ReminderStore.OccurrenceId(localRule,due);
            List<ReminderSyncEnvelope> actions;
            if(!groups.TryGetValue("reminder_occurrences\n"+nextId,out actions)) return false;
            var chosen=ReminderFieldMerge.Latest(actions);
            var opened=ReminderSlotAction.Decode(chosen);
            if(opened==null||(opened.State!="snoozed"&&opened.State!="moved")||opened.Series!=id||
                opened.Original!=rule.DueLocal||opened.Effective!=rule.DueLocal||opened.ScheduleEpoch!=rule.ScheduleEpoch||
                chosen.DeviceId!=terminal.DeviceId||
                !(chosen.Counter-root.Counter==1&&(root.Counter-terminal.Counter==1||terminal.Counter-chosen.Counter==1))||
                journal.FindConflict(nextId)!=null||journal.FindSeriesConflict(nextId)!=null||
                new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==nextId)) return false;
            return !actions.Exists(e=>!ReminderSlotAction.Same(opened,ReminderSlotAction.Decode(e)));
        }

        // A terminal envelope may carry only one parent. An explicitly
        // adjudicated multi-branch slot therefore has separate exact terminal
        // witnesses. The winning intent may use those witnesses only if they
        // have identical terminal payload semantics (not merely newer clocks).
        internal static List<ReminderSyncEnvelope> TerminalWitnessPath(ReminderSyncEnvelope rival,
            ReminderSyncEnvelope terminal,IEnumerable<ReminderSyncEnvelope> history)
        {
            var intent=ReminderSlotAction.Decode(terminal);
            var old=ReminderSlotAction.Decode(rival);
            if(!TerminalAction(intent)||old==null||rival.SchemaVersion!=terminal.SchemaVersion||
                old.Id!=intent.Id||old.Series!=intent.Series||old.ScheduleEpoch!=intent.ScheduleEpoch||
                old.Original!=intent.Original) return null;
            var all=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            var witnesses=new List<ReminderSyncEnvelope>();
            foreach(var item in history)
            {
                var a=ReminderSlotAction.Decode(item);
                if(a==null||item.SchemaVersion!=terminal.SchemaVersion||a.Id!=intent.Id||a.Series!=intent.Series||
                    a.ScheduleEpoch!=intent.ScheduleEpoch||a.Original!=intent.Original) continue;
                all[item.Counter.ToString(CultureInfo.InvariantCulture)+":"+item.DeviceId]=item;
                if(ReminderSlotAction.Same(a,intent)&&item.Counter>rival.Counter) witnesses.Add(item);
            }
            if(terminal.Counter>rival.Counter&&!witnesses.Exists(e=>e.SameEnvelope(terminal))) witnesses.Add(terminal);
            witnesses.Sort((a,b)=>ReminderSyncClient.Compare(b,a));
            List<ReminderSyncEnvelope> best=null;
            foreach(var witness in witnesses)
            {
                var path=new List<ReminderSyncEnvelope>(); var current=witness;
                for(int depth=0;depth<512;depth++)
                {
                    path.Add(current);
                    var a=ReminderSlotAction.Decode(current); long parentCounter;
                    if(a==null||a.BaseCounter==null||!Int64.TryParse(a.BaseCounter,NumberStyles.None,CultureInfo.InvariantCulture,out parentCounter)||
                        parentCounter>=current.Counter||parentCounter<rival.Counter) break;
                    if(parentCounter==rival.Counter&&a.BaseDevice==rival.DeviceId)
                    {
                        if(best==null||path.Count<best.Count) best=path;
                        break;
                    }
                    ReminderSyncEnvelope parent;
                    if(!all.TryGetValue(a.BaseCounter+":"+a.BaseDevice,out parent)) break;
                    current=parent;
                }
            }
            return best;
        }

        internal static ReminderSyncEnvelope MatchingTerminalParent(ReminderSyncEnvelope witness,IEnumerable<ReminderSyncEnvelope> history)
        {
            var action=ReminderSlotAction.Decode(witness);
            long counter;
            if(!ReminderFieldMerge.Views.PastTerminal(action)||witness.SchemaVersion!=1||
                !Int64.TryParse(action.BaseCounter,NumberStyles.None,CultureInfo.InvariantCulture,out counter)||
                counter>=witness.Counter) return null;
            foreach(var item in history)
                if(item.SchemaVersion==witness.SchemaVersion&&item.Counter==counter&&item.DeviceId==action.BaseDevice&&
                    ReminderSlotAction.Same(action,ReminderSlotAction.Decode(item))) return item;
            return null;
        }

        internal static ReminderSyncEnvelope MatchingTerminalWitness(ReminderSyncEnvelope latest,IEnumerable<ReminderSyncEnvelope> history)
        {
            var action=ReminderSlotAction.Decode(latest);
            if(!ReminderFieldMerge.Views.PastTerminal(action)||latest.SchemaVersion!=1) return null;
            ReminderSyncEnvelope best=null;
            foreach(var candidate in history)
                if(candidate.SchemaVersion==latest.SchemaVersion&&ReminderSlotAction.Same(action,ReminderSlotAction.Decode(candidate))&&
                    MatchingTerminalParent(candidate,history)!=null&&(best==null||ReminderSyncClient.Compare(candidate,best)>0)) best=candidate;
            return best;
        }

        internal static bool TerminalBranchCovered(ReminderSyncEnvelope rival,ReminderSyncEnvelope terminal,
            IEnumerable<ReminderSyncEnvelope> history)
        {
            return TerminalWitnessPath(rival,terminal,history)!=null;
        }

        private static bool TrySettleExcludedTerminal(ReminderDocument doc,ReminderSqlSyncJournal journal,
            ReminderSyncApplyResult result,ReminderFieldMerge.Views views,ReminderSyncEnvelope series,
            ReminderSyncEnvelope remote,ReminderSyncEnvelope baseline,ReminderSlotAction local,ReminderItem row,
            IList<ReminderSyncEnvelope> pending,Dictionary<string,List<ReminderSyncEnvelope>> groups,string id)
        {
            if((journal.UsesSnapshots()&&(views==null||!views.VerifiedChoiceInventory))||series==null||series.Payload==null) return false;
            var rule=ReminderSyncPayload.DecodeSeries(series).ToLocalCandidate();
            var root=doc.Reminders.Find(x=>x.Id==series.RecordId&&String.IsNullOrEmpty(x.ParentId));
            if(root==null||root.SyncLocalOnly||!SameWireSchedule(root,rule)) return false;
            var ours=ReminderSlotAction.Decode(baseline);
            var incoming=ReminderSlotAction.Decode(remote);
            // A current old closed action may still need its own upload.
            // A terminal state is not carte blanche: require causal ancestry
            // of every observed open predecessor and exact local intent.
            var queued=new List<ReminderSyncEnvelope>();
            foreach(var item in pending)
                if(item.Collection=="reminder_occurrences"&&item.RecordId==id) queued.Add(item);
            var winner=ReminderFieldMerge.Latest(new List<ReminderSyncEnvelope>(queued).FindAll(e=>TerminalAction(ReminderSlotAction.Decode(e))));
            if(winner==null||remote!=null&&ReminderSyncClient.Compare(remote,winner)>0) winner=remote;
            var action=ReminderSlotAction.Decode(winner);
            if(!TerminalAction(action)||SlotBelongs(rule,action)||
                action.Series!=series.RecordId||action.ScheduleEpoch!=rule.ScheduleEpoch||
                (row!=null&&row.AwaitingRestoreCheck)) return false;
            bool historicalAgreement=!action.HasOrigin&&views!=null&&remote!=null&&baseline!=null&&
                winner.SameEnvelope(remote)&&winner.SameEnvelope(baseline)&&queued.Count==0&&local==null&&row==null&&
                !root.AwaitingRestoreCheck&&journal.FindConflict(id)==null&&journal.FindSeriesConflict(id)==null&&
                journal.FindConflict(root.Id)==null&&journal.FindSeriesConflict(root.Id)==null&&
                !new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==root.Id)&&
                views.UnanimousHistoricalTerminal(winner);
            bool confirmedHistorical=false;
            var historicalConflict=journal.FindConflict(id);
            if(rule.Repeat!="once"&&winner.SchemaVersion==1&&views!=null&&remote!=null&&
                local==null&&row==null&&!root.AwaitingRestoreCheck&&!ReminderStore.IsInbox(root)&&
                (historicalConflict==null||historicalConflict.LocalCounter==0&&historicalConflict.HistoricalChoices!=null)&&
                journal.FindSeriesConflict(id)==null&&journal.FindConflict(root.Id)==null&&journal.FindSeriesConflict(root.Id)==null&&
                !new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==root.Id))
            {
                List<ReminderSyncEnvelope> actual;
                if(groups.TryGetValue("reminder_occurrences\n"+id,out actual)&&views.UnanimousHistoricalTerminal(remote))
                {
                    var parent=MatchingTerminalParent(winner,actual);
                    confirmedHistorical=queued.Count==0&&(baseline==null||winner.SameEnvelope(baseline)||
                        ReminderSlotAction.Same(action,ours))&&winner.SameEnvelope(remote)&&MatchingTerminalWitness(winner,actual)!=null||
                        queued.Count==1&&parent!=null&&winner.SameEnvelope(queued[0])&&winner.SameEnvelope(baseline)&&
                            journal.SlotBase(id)==parent.ObjectName();
                }
            }
            if(!action.HasOrigin&&!historicalAgreement&&!confirmedHistorical) return false;
            if(baseline!=null&&baseline.Payload==null&&!winner.SameEnvelope(baseline)) return false;
            if(local!=null&&!ReminderSlotAction.Same(local,ours)&&!ReminderSlotAction.Same(local,action)) return false;
            if(row!=null&&!ReminderStore.IsTaskClosed(row)&&local==null) return false;
            var history=new List<ReminderSyncEnvelope>();
            List<ReminderSyncEnvelope> visible;
            if(groups.TryGetValue("reminder_occurrences\n"+id,out visible)) history.AddRange(visible);
            if(baseline!=null) history.Add(baseline);
            history.AddRange(queued);
            bool predecessor=false;
            foreach(var rival in history)
            {
                if(winner.SameEnvelope(rival)) continue;
                var other=ReminderSlotAction.Decode(rival);
                if(other==null||other.Series!=action.Series||other.ScheduleEpoch!=action.ScheduleEpoch) return false;
                if(ReminderSlotAction.Same(other,action)) continue;
                if(!TerminalBranchCovered(rival,winner,history)) return false;
                predecessor=true;
            }
            // A missing predecessor cannot be inferred from a higher counter.
            // Repeated passes after acknowledged terminal are allowed only when
            // the exact origin still appears or the exact terminal is accepted
            // in both the local journal and cloud (the causal reply is durable).
            bool recovered=queued.Count==0&&local==null&&row==null&&remote!=null&&winner.SameEnvelope(remote)&&
                journal.FindConflict(id)==null&&journal.FindSeriesConflict(id)==null&&journal.FindConflict(root.Id)==null&&
                journal.FindSeriesConflict(root.Id)==null&&!new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==root.Id)&&
                (baseline==null||winner.SameEnvelope(baseline))&&HasDetachedChoiceProof(winner,action,groups,journal,pending);
            if(root.AwaitingRestoreCheck&&!recovered) return false;
            if(!predecessor&&!recovered&&!confirmedHistorical&&(remote==null||baseline==null||!winner.SameEnvelope(remote)||!winner.SameEnvelope(baseline))) return false;
            if(queued.Count!=0)
            {
                // A direct local edit to an already closed historical slot
                // is still ambiguous when the schedule excludes it. Only
                // a causal close of an observed OPEN predecessor, or a
                // reviewed explicit decision, can deliver this pending row.
                bool closedOpen=history.Exists(e=>!TerminalAction(ReminderSlotAction.Decode(e))&&
                    TerminalBranchCovered(e,winner,history));
                if(!closedOpen&&journal.SlotBase(id)==null) return false;
                // Preserve newer/ambiguous local open intent; no fake receipt.
                if(!winner.SameEnvelope(baseline)||queued.Exists(e=>!TerminalAction(ReminderSlotAction.Decode(e)))) return false;
                result.CheckedSlots.Add(id);
            }
            else if(remote!=null&&winner.SameEnvelope(remote)&&journal.ApplyRemote(remote,delegate {})) result.Applied++;
            if(row!=null&&!ReminderStore.IsTaskClosed(row)&&row.ParentId==series.RecordId)
            { doc.Reminders.Remove(row); result.Applied++; }
            journal.DeleteConflict(id);
            return true;
        }

        // Only currently disputed choices, carrying exact immutable identity.
        internal static string EncodeHistoricalChoices(IEnumerable<ReminderSyncEnvelope> entries)
        {
            var lines=new List<string>();
            foreach(var e in entries) lines.Add(e.ObjectName()+"\t"+Convert.ToBase64String(Encoding.UTF8.GetBytes(e.Encode())));
            return String.Join("\n",lines);
        }
        internal static List<ReminderSyncEnvelope> DecodeHistoricalChoices(string encoded)
        {
            var rows=new List<ReminderSyncEnvelope>();
            if(String.IsNullOrEmpty(encoded)) return rows;
            foreach(var line in encoded.Split('\n'))
            {
                int index=line.IndexOf('\t');
                if(index<1) throw new InvalidDataException("Invalid historical review.");
                rows.Add(ReminderSyncEnvelope.Decode(line.Substring(0,index),
                    Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(index+1)))));
            }
            return rows;
        }

        private static List<ReminderSyncEnvelope> HistoricalReviewChoices(ReminderSyncEnvelope accepted,
            IEnumerable<ReminderSyncEnvelope> visible)
        {
            var action=ReminderSlotAction.Decode(accepted);
            var rows=new List<ReminderSyncEnvelope>(); var names=new HashSet<string>(StringComparer.Ordinal);
            bool exact=false;
            foreach(var e in visible)
            {
                var a=ReminderSlotAction.Decode(e);
                if(a==null||e.SchemaVersion!=accepted.SchemaVersion||a.Id!=action.Id||a.Series!=action.Series||
                    a.ScheduleEpoch!=action.ScheduleEpoch||a.Original!=action.Original) return null;
                if(e.SameEnvelope(accepted)) exact=true;
                if(names.Add(e.ObjectName())) rows.Add(e);
            }
            if(!exact) return null;
            var alternatives=rows.FindAll(e=>!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(e))&&
                !TerminalBranchCovered(e,accepted,rows));
            alternatives.Sort((a,b)=>ReminderSyncClient.Compare(b,a));
            if(alternatives.Count==0) return null;
            alternatives.Insert(0,accepted);
            return alternatives;
        }

        private static List<ReminderSyncEnvelope> SingleHistoricalChoice(IEnumerable<ReminderSyncEnvelope> visible)
        {
            var rows=new List<ReminderSyncEnvelope>(visible);
            var winner=ReminderFieldMerge.Latest(rows);
            var action=ReminderSlotAction.Decode(winner);
            if(winner==null||winner.SchemaVersion!=1||!ReminderFieldMerge.Views.PastTerminal(action)||
                rows.Exists(e=>e.SchemaVersion!=winner.SchemaVersion||!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(e)))) return null;
            rows.Sort((a,b)=>ReminderSyncClient.Compare(b,a));
            return rows;
        }

        private static bool TryAddHistoricalReview(ReminderDocument doc,ReminderSqlSyncJournal journal,
            ReminderSyncApplyResult result,ReminderFieldMerge.Views views,ReminderSyncEnvelope series,
            ReminderSyncEnvelope baseline,ReminderSlotAction local,ReminderItem row,
            IList<ReminderSyncEnvelope> pending,Dictionary<string,List<ReminderSyncEnvelope>> groups,string id)
        {
            if(views==null||!views.VerifiedChoiceInventory||series==null||series.Payload==null||
                local!=null||row!=null) return false;
            List<ReminderSyncEnvelope> visible;
            if(!groups.TryGetValue("reminder_occurrences\n"+id,out visible)) return false;
            bool noBaseline=baseline==null;
            var reference=baseline??ReminderFieldMerge.Latest(visible);
            var accepted=ReminderSlotAction.Decode(reference);
            if(!ReminderFieldMerge.Views.PastTerminal(accepted)||accepted.Series!=series.RecordId) return false;
            var rule=ReminderSyncPayload.DecodeSeries(series).ToLocalCandidate();
            var root=doc.Reminders.Find(x=>x.Id==accepted.Series&&String.IsNullOrEmpty(x.ParentId));
            if(root==null||root.SyncLocalOnly||root.AwaitingRestoreCheck||ReminderStore.IsInbox(root)||
                root.ScheduleEpoch!=accepted.ScheduleEpoch||SlotBelongs(root,accepted)||!SameWireSchedule(root,rule)||
                journal.FindConflict(root.Id)!=null||journal.FindSeriesConflict(root.Id)!=null||
                journal.FindSeriesConflict(id)!=null||
                new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==id||e.RecordId==root.Id)) return false;
            if(noBaseline&&(root.Repeat=="once"||!views.UnanimousHistoricalTerminal(reference))) return false;
            var choices=noBaseline?SingleHistoricalChoice(visible):HistoricalReviewChoices(baseline,visible);
            if(choices==null) return false;
            var rival=noBaseline?choices[0]:choices[1]; string encoded=EncodeHistoricalChoices(choices);
            long localCounter=noBaseline?0:baseline.Counter;
            var previous=journal.FindConflict(id);
            if(noBaseline&&previous!=null&&(previous.LocalCounter!=0||previous.HistoricalChoices==null)) return false;
            long detected=previous!=null&&previous.HistoricalChoices==encoded&&previous.LocalPayload==reference.Payload&&
                previous.LocalDevice==reference.DeviceId&&previous.LocalCounter==localCounter?previous.Detected:DateTime.UtcNow.Ticks;
            journal.SaveConflict(new ReminderSqlSyncJournal.ReminderSyncConflictRow {
                RecordId=id,LocalPayload=reference.Payload,LocalDevice=reference.DeviceId,LocalCounter=localCounter,
                RemotePayload=rival.Payload,RemoteDevice=rival.DeviceId,RemoteCounter=rival.Counter,
                RemoteObject=rival.ObjectName(),Detected=detected,HistoricalChoices=encoded
            });
            result.SkippedOccurrences++;
            result.Conflicts.Add(new ReminderSyncConflict(id,"occurrence","Historical occurrence requires a decision."));
            return true;
        }

        private static void AddUnmatched(ReminderSyncApplyResult result,ReminderDocument doc,string id,
            ReminderSlotAction action,string reason)
        {
            var root=action==null?null:doc.Reminders.Find(r=>r.Id==action.Series&&String.IsNullOrEmpty(r.ParentId));
            result.SkippedOccurrences++;
            result.Unmatched.Add(new ReminderUnmatchedDetail {Id=id,Series=action==null?null:action.Series,
                Title=root==null?null:root.Title,Original=action==null?null:action.Original,
                State=action==null?null:action.State,Effective=action==null?null:action.Effective,Reason=reason});
        }

        private static void MergeSlots(ReminderSqlConnection db,ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,List<ReminderSyncEnvelope>> groups,ReminderSyncApplyResult result,
            IList<ReminderSyncEnvelope> pending,ReminderFieldMerge.Views views,HashSet<string> rescheduled)
        {
            const string collection="reminder_occurrences";
            var roots=new Dictionary<string,ReminderItem>(StringComparer.Ordinal);
            var rows=new Dictionary<string,ReminderItem>(StringComparer.Ordinal);
            var actions=new Dictionary<string,ReminderSlotAction>(StringComparer.Ordinal);
            var blocked=new HashSet<string>(StringComparer.Ordinal);
            foreach(var conflict in result.Conflicts) blocked.Add(conflict.RecordId);
            foreach(var row in doc.Reminders) if(String.IsNullOrEmpty(row.ParentId)) roots.Add(row.Id,row);
            var ambiguous=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in doc.Reminders)
            {
                if(row.Repeat!="once"||ReminderStore.IsInbox(row)) continue;
                ReminderItem parent;
                if(!roots.TryGetValue(String.IsNullOrEmpty(row.ParentId)?row.Id:row.ParentId,out parent)||InboxHeld(db,parent.Id)) continue;
                DateTime slot;
                string original=row.OriginalDueLocal??(parent==row?row.SyncAnchorLocal??row.DueLocal:null);
                if(!ReminderStore.TryParse(original,out slot)||slot.Second!=0) continue;
                if(parent.ScheduleEpoch!=row.ScheduleEpoch||ReminderStore.IsInbox(parent)) continue;
                string id=ReminderStore.OccurrenceId(parent,slot);
                if(rows.ContainsKey(id)) ambiguous.Add(id);
                rows[id]=row;
                var projected=ReminderSlotAction.Project(row,parent,slot);
                if(projected!=null) actions[id]=projected;
            }
            var latest=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            foreach(var group in groups.Values)
            {
                if(group[0].Collection!=collection) continue;
                var winner=group[0];
                foreach(var e in group) if(ReminderSyncClient.Compare(e,winner)>0) winner=e;
                latest.Add(winner.RecordId,winner);
            }
            var keys=new SortedSet<string>(actions.Keys,StringComparer.Ordinal);
            keys.UnionWith(latest.Keys);
            // Include pending ancestors only after choosing the cloud winners.
            // A sequence of offline changes can have several unpublished links.
            var queued=new HashSet<string>(StringComparer.Ordinal);
            var pendingIds=new HashSet<string>(StringComparer.Ordinal);
            var pendingSeriesActions=new HashSet<string>(StringComparer.Ordinal);
            foreach(var entry in pending)
            {
                // Include tombstones and series edits in the history-only
                // classification. These must never be hidden by a local row.
                pendingIds.Add(entry.RecordId);
                if(entry.Collection!=collection||entry.Payload==null) continue;
                var queuedAction=ReminderSlotAction.Decode(entry);
                if(queuedAction!=null) pendingSeriesActions.Add(queuedAction.Series);
                queued.Add(entry.RecordId);
                keys.Add(entry.RecordId);
                List<ReminderSyncEnvelope> history;
                if(groups.TryGetValue(collection+"\n"+entry.RecordId,out history)) history.Add(entry);
            }
            foreach(string id in keys)
            {
                ReminderSyncEnvelope remote;
                latest.TryGetValue(id,out remote);
                ReminderSyncEnvelope baseline=journal.Current(collection,id);
                var incoming=ReminderSlotAction.Decode(remote);
                var prior=ReminderSlotAction.Decode(baseline);
                ReminderSlotAction local;
                actions.TryGetValue(id,out local);
                // dayEnded is a local bookkeeping outcome, not a replacement
                // for an explicit snooze that has not reached the cloud.
                ReminderItem root,row;
                rows.TryGetValue(id,out row);
                if(local==null&&queued.Contains(id)&&row!=null&&row.SkipReason=="dayEnded") local=prior;
                if(remote!=null&&remote.Payload!=null&&incoming==null)
                { AddUnmatched(result,doc,id,local??prior,"unreadable"); continue; }
                var identity=incoming??local??prior;
                if(identity==null||blocked.Contains(identity.Series)||blocked.Contains(id)) continue;
                var series=journal.Current("reminders",identity.Series);
                if(series!=null&&series.Payload!=null)
                {
                    var currentRule=ReminderSyncPayload.DecodeSeries(series);
                    if(currentRule.IsInbox||currentRule.ScheduleEpoch!=identity.ScheduleEpoch)
                    {
                        if(remote!=null) journal.ApplyRemote(remote,delegate {});
                        if(queued.Contains(id)) result.CheckedSlots.Add(id);
                        continue;
                    }
                }
                if(series!=null&&series.Payload==null&&journal.UsesSnapshots()&&!queued.Contains(id)) continue;

                // Closed standalone rows predating sync were deliberately not
                // registered as series. Their local Project() action is not an
                // unprocessed cloud occurrence. Keep the row intact and do not
                // create a revision, acknowledge an edit or count a skipped
                // sync action. Anything current, ambiguous, remote, queued,
                // conflicted or awaiting restore remains on the normal path.
                if(series==null&&journal.UsesSnapshots()&&remote==null&&baseline==null&&local!=null&&
                    row!=null&&row.Id==identity.Series&&String.IsNullOrEmpty(row.ParentId)&&
                    row.Repeat=="once"&&!row.Active&&!row.PendingAlert&&!row.AwaitingRestoreCheck&&
                    ReminderStore.IsTaskClosed(row)&&!ambiguous.Contains(id)&&
                    !pendingIds.Contains(id)&&!pendingIds.Contains(identity.Series)&&
                    !groups.ContainsKey("reminders\n"+identity.Series)&&
                    journal.FindConflict(id)==null&&journal.FindConflict(identity.Series)==null&&
                    journal.FindSeriesConflict(identity.Series)==null&&
                    IsPastClosedLocalAction(row,local)) continue;
                // The exact accepted terminal baseline and all current heads must
                // prove the old one-off closure. Never acknowledge or discard a
                // pending/ambiguous action, delete a cloud record or modify a row.
                bool noOldProjection=local==null&&row==null;
                bool acceptedClosedProjection=local!=null&&row!=null&&row.ParentId==identity.Series&&
                    row.OriginalDueLocal==identity.Original&&!row.Active&&!row.PendingAlert&&!row.AwaitingRestoreCheck&&!row.SyncLocalOnly&&
                    !InboxHeld(db,row.Id)&&row.ScheduleEpoch==identity.ScheduleEpoch&&ReminderStore.IsTaskClosed(row)&&
                    IsPastClosedLocalAction(row,local)&&ReminderSlotAction.Same(local,incoming);
                if(views!=null&&remote!=null&&remote.SameEnvelope(baseline)&&incoming!=null&&
                    (noOldProjection||acceptedClosedProjection)&&!pendingSeriesActions.Contains(identity.Series)&&!ambiguous.Contains(id)&&!pendingIds.Contains(id)&&!pendingIds.Contains(identity.Series)&&
                    series!=null&&series.Payload!=null&&roots.TryGetValue(identity.Series,out root)&&
                    root.Repeat=="once"&&!root.SyncLocalOnly&&!root.AwaitingRestoreCheck&&!InboxHeld(db,root.Id)&&
                    root.ScheduleEpoch==identity.ScheduleEpoch&&!ReminderStore.IsInbox(root)&&
                    !doc.Reminders.Exists(child=>!Object.ReferenceEquals(child,row)&&child.ParentId==root.Id&&
                        (child.OriginalDueLocal==identity.Original||child.DueLocal==identity.Original))&&
                    journal.FindConflict(id)==null&&journal.FindConflict(identity.Series)==null&&
                    journal.FindSeriesConflict(id)==null&&journal.FindSeriesConflict(identity.Series)==null&&
                    views.HistoricalCloudProof(remote,series,groups))
                {
                    // Compare the actual authoritative series projection, not its
                    // delivery cursor. The accepted old record remains in history.
                    var rule=ReminderSyncPayload.DecodeSeries(series);
                    string anchor=root.SyncAnchorLocal??root.DueLocal;
                    if(ReminderStore.IsValid(root)&&root.ExplicitlyActive.HasValue&&root.ExplicitlyActive.Value==rule.Active&&
                        root.Title==rule.Title&&root.Favorite==rule.Favorite&&root.DueLocal==anchor&&
                        (root.OriginalDueLocal==null||root.OriginalDueLocal==anchor)&&
                        SameWireSchedule(root,rule.ToLocalCandidate())) continue;
                }
                DateTime original;
                if(series==null||series.Payload==null||!roots.TryGetValue(identity.Series,out root)||root.SyncLocalOnly||
                    !ReminderStore.TryParse(identity.Original,out original)||
                    !SlotBelongs(ReminderSyncPayload.DecodeSeries(series).ToLocalCandidate(),identity))
                {
                    if(TrySettleExcludedTerminal(doc,journal,result,views,series,remote,baseline,local,row,pending,groups,id)) continue;
                    if(TryAddHistoricalReview(doc,journal,result,views,series,baseline,local,row,pending,groups,id)) continue;
                    // If both actual variants are known, expose the decision
                    // instead of trapping it as an unmatched counter forever.
                    var shownLocal=local??prior;
                    if(shownLocal!=null&&remote!=null&&
                        (incoming==null||!ReminderSlotAction.Same(shownLocal,incoming)))
                    { result.SkippedOccurrences++; AddSlotConflict(journal,result,id,"Occurrence is outside the current schedule.",shownLocal,remote,baseline); continue; }
                    string reason=series==null||series.Payload==null||!roots.ContainsKey(identity.Series)?"missing-schedule":
                        pendingIds.Contains(id)||pendingIds.Contains(identity.Series)?"pending":
                        row!=null&&row.AwaitingRestoreCheck?"restore-review":"unproved-history";
                    AddUnmatched(result,doc,id,identity,reason); continue;
                }
                if(local!=null) result.CheckedSlots.Add(id);
                // The same action on both sides is not a conflict; adopt the
                // remote revision without creating a duplicate edit.
                if(local!=null&&incoming!=null&&ReminderSlotAction.Same(local,incoming))
                {
                    // The verified detached task still represents this slot,
                    // including after the user chose a different schedule.
                    // A freshly rebuilt recurring cursor must not fire it
                    // a second time simply because the action was already
                    // accepted by the local journal.
                    DateTime cursor;
                    if(row!=null&&row.ParentId==root.Id&&root.Repeat!="once"&&
                        ReminderStore.TryParse(root.DueLocal,out cursor)&&original>=cursor)
                    {
                        if(original==cursor&&root.Active)
                        {
                            root.ApplyFrom(ReminderStore.AfterOccurrence(root,original));
                            result.Applied++;
                        }
                        else if(!ReminderStore.IsExcludedSlot(root,original))
                        {
                            var excluded=new List<string>(root.ExcludedSlots??new string[0]);
                            excluded.Add(incoming.Original);excluded.Sort(StringComparer.Ordinal);root.ExcludedSlots=excluded.ToArray();
                            result.Applied++;
                        }
                    }
                    if(journal.ApplyRemote(remote,delegate { })) result.Applied++;
                    continue;
                }
                // Backfill pre-upgrade and first-sync rows with no journaled action.
                bool edited=local!=null&&!ReminderSlotAction.Same(local,prior);
                ReminderSyncEnvelope ours=baseline;
                if(edited)
                    ours=journal.RecordLocal(collection,id,
                        local.WithOrigin(baseline,ReminderStore.ToValue(DateTime.Now)).Encode());
                if(ambiguous.Contains(id)||roots.ContainsKey(id))
                {
                    AddSlotConflict(journal,result,id,"Concurrent occurrence actions.",local,remote,ours);
                    continue;
                }
                if(remote==null) continue;
                if(remote.Payload==null)
                {
                    // A retirement must not silently discard an explicit action.
                    if(local!=null||(ours!=null&&ours.Payload!=null))
                    {
                        AddSlotConflict(journal,result,id,"Concurrent occurrence actions.",
                            local??ReminderSlotAction.Decode(ours),remote,ours);
                        continue;
                    }
                    journal.ApplyRemote(remote,delegate { });
                    continue;
                }
                if(ours==null)
                {
                    if(!incoming.Install(doc,root,row))
                    { AddSlotConflict(journal,result,id,"Cannot safely detach slot.",null,remote,null); continue; }
                    result.Applied++;
                    journal.ApplyRemote(remote,delegate { });
                    continue;
                }
                var oursAction=ReminderSlotAction.Decode(ours);
                if(ReminderSlotAction.Same(oursAction,incoming))
                {
                    // A deliberately restored/reselected schedule can make
                    // a known action applicable again. The exact journal
                    // revision existed while its row was outside the rule.
                    // Reproject only in the same verified root-change pass,
                    // never at random after ordinary compaction/cleanup.
                    if(row==null&&rescheduled.Contains(identity.Series)&&!queued.Contains(id)&&
                        root!=null&&!root.AwaitingRestoreCheck&&!InboxHeld(db,root.Id)&&root.Repeat!="once"&&
                        !ambiguous.Contains(id)&&journal.FindConflict(id)==null&&
                        (incoming.State=="moved"||incoming.State=="snoozed"||
                         !TerminalAction(incoming)||StringComparer.Ordinal.Compare(incoming.Original,root.DueLocal)>=0))
                    {
                        if(!incoming.Install(doc,root,null)) { AddUnmatched(result,doc,id,incoming,"cannot-apply"); continue; }
                        result.Applied++;
                    }
                    if(journal.ApplyRemote(remote,delegate { })) result.Applied++;
                    continue;
                }
                bool remoteAfterOurs=IsCausallyBefore(ours.Counter,ours.DeviceId,remote,groups,ours);
                bool oursAfterRemote=IsCausallyBefore(remote.Counter,remote.DeviceId,ours,groups,ours);
                bool sameAuthor=String.Equals(remote.DeviceId,ours.DeviceId,StringComparison.Ordinal);
                bool remoteWins=remoteAfterOurs||
                    (sameAuthor&&ReminderSyncClient.Compare(remote,ours)>0&&
                    (incoming.BaseCounter==null||(journal.UsesSnapshots()&&!queued.Contains(id))));
                if(remoteWins)
                {
                    if(!incoming.Install(doc,root,row))
                    { AddSlotConflict(journal,result,id,"Cannot safely detach slot.",local,remote,ours); continue; }
                    result.Applied++;
                    // The superseded local action was already persisted remotely
                    // (the remote revision descends from it), so drop the repeat.
                    journal.DeleteOutboxEntry(collection,id);
                    journal.ApplyRemote(remote,delegate { });
                    continue;
                }
                if(oursAfterRemote) continue;
                AddSlotConflict(journal,result,id,"Concurrent occurrence actions.",local,remote,ours);
            }
        }

        // Walks the immutable origin chain from a remote revision back to the
        // candidate ancestor. Legacy revisions without an origin stop the walk;
        // they can never be proven sequential.
        internal static bool IsCausallyBefore(long counter,string device,ReminderSyncEnvelope descendant,
            Dictionary<string,List<ReminderSyncEnvelope>> groups,ReminderSyncEnvelope ours)
        {
            if(descendant==null) return false;
            var envelopes=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            List<ReminderSyncEnvelope> group;
            if(groups.TryGetValue(descendant.Collection+"\n"+descendant.RecordId,out group))
                foreach(var entry in group) envelopes[entry.Counter+":"+entry.DeviceId]=entry;
            if(ours!=null) envelopes[ours.Counter+":"+ours.DeviceId]=ours;
            var current=descendant;
            for(int depth=0;depth<512;depth++)
            {
                if(current.Counter==counter&&String.Equals(current.DeviceId,device,StringComparison.Ordinal)) return true;
                var action=ReminderSlotAction.Decode(current);
                if(action==null||action.BaseCounter==null) return false;
                long baseCounter;
                if(!Int64.TryParse(action.BaseCounter,NumberStyles.None,CultureInfo.InvariantCulture,out baseCounter)) return false;
                if(baseCounter==counter&&action.BaseDevice==device) return true;
                ReminderSyncEnvelope parent;
                if(!envelopes.TryGetValue(action.BaseCounter+":"+action.BaseDevice,out parent)) return false;
                current=parent;
            }
            return false;
        }

        // A conflict is stored for an explicit user decision only when both
        // sides are known. The pending local action and the remote object stay
        // untouched until the user chooses.
        private static void AddSlotConflict(ReminderSqlSyncJournal journal,ReminderSyncApplyResult result,
            string id,string reason,ReminderSlotAction local,ReminderSyncEnvelope remote,ReminderSyncEnvelope ours)
        {
            result.Conflicts.Add(new ReminderSyncConflict(id,"occurrence",reason));
            if(local==null||remote==null) return;
            ReminderSyncEnvelope current=ours??journal.Current("reminder_occurrences",id);
            if(current==null||current.Payload==null||
                !ReminderSlotAction.Same(ReminderSlotAction.Decode(current),local))
                current=journal.RecordLocal("reminder_occurrences",id,
                    local.WithOrigin(current,ReminderStore.ToValue(DateTime.Now)).Encode());
            if(current==null||String.IsNullOrEmpty(remote.DeviceId)) return;
            string objectName=remote.ObjectName();
            var previous=journal.FindConflict(id);
            long detected=previous!=null&&previous.LocalPayload==current.Payload&&
                previous.LocalDevice==current.DeviceId&&previous.LocalCounter==current.Counter&&
                previous.RemoteObject==objectName&&previous.RemotePayload==remote.Payload
                ?previous.Detected:DateTime.UtcNow.Ticks;
            journal.SaveConflict(new ReminderSqlSyncJournal.ReminderSyncConflictRow {
                RecordId=id,LocalPayload=current.Payload,LocalDevice=current.DeviceId,LocalCounter=current.Counter,
                RemotePayload=remote.Payload,RemoteDevice=remote.DeviceId,RemoteCounter=remote.Counter,
                RemoteObject=objectName,Detected=detected
            });
        }

        // Keep legacy unreviewed deletes and concurrent schedule edits for
        // explicit review. Occurrence results cannot veto a confirmed delete.
        private static HashSet<string> ReviewQueuedChanges(ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,Dictionary<string,List<ReminderSyncEnvelope>> groups,
            ReminderSyncApplyResult result,HashSet<string> edits,IList<ReminderSyncEnvelope> pending)
        {
            var held=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in pending)
            {
                ReminderSyncEnvelope receipt;
                if(all.TryGetValue(item.ObjectName(),out receipt))
                {
                    if(!receipt.SameEnvelope(item)) throw new InvalidDataException("Conflicting immutable revision.");
                    journal.Acknowledge(receipt);
                    if(item.Collection=="reminders"&&item.Payload==null&&!item.UnreviewedDelete&&
                        item.SameEnvelope(journal.Current(item.Collection,item.RecordId)))
                        RetirePendingActions(journal,item.RecordId,item);
                    continue;
                }
                bool series=item.Collection=="reminders";
                if(item.Payload!=null)
                {
                    if(series) edits.Add(item.RecordId);
                    continue;
                }
                if(!series&&!item.UnreviewedDelete) continue;
                List<ReminderSyncEnvelope> group;
                groups.TryGetValue(item.Collection+"\n"+item.RecordId,out group);
                var remote=group==null?null:ReminderFieldMerge.Latest(group);
                if(!item.UnreviewedDelete)
                {
                    if(remote!=null&&remote.Payload==null) continue;
                    // A delete cannot have observed an edit at the same or
                    // a later logical counter, even if that edit is uploaded.
                    if(remote==null||remote.Counter<item.Counter) continue;
                }
                held.Add(item.RecordId);
                var old=journal.FindSeriesConflict(item.RecordId);
                string name=remote==null?"":remote.ObjectName();
                string kind=series?"queued-delete":"queued-occurrence";
                journal.SaveSeriesConflict(new ReminderSqlSyncJournal.ReminderSeriesConflictRow {
                    Kind=kind,RecordId=item.RecordId,LocalDevice=item.DeviceId,LocalCounter=item.Counter,
                    RemoteDevice=remote==null?item.DeviceId:remote.DeviceId,RemoteCounter=remote==null?0:remote.Counter,
                    RemoteObject=name,RemotePayload=remote==null?null:remote.Payload,
                    Detected=old!=null&&old.RemoteObject==name&&old.LocalCounter==item.Counter?old.Detected:DateTime.UtcNow.Ticks
                });
                result.Conflicts.Add(new ReminderSyncConflict(item.RecordId,kind,"Deletion requires review."));
            }
            return held;
        }

        // A closed previous one-off can receive a new future rule only when
        // its old terminal delivery is already exact and causally settled on
        // every verified head. Merely delivered/consumed is NOT completion.
        private static bool CanReplanClosedRoot(ReminderSqlConnection db,ReminderDocument doc,ReminderSqlSyncJournal journal,
            ReminderSyncEnvelope previous,ReminderSyncEnvelope next,IList<ReminderSyncEnvelope> pending,
            ReminderFieldMerge.Views views,Dictionary<string,List<ReminderSyncEnvelope>> groups)
        {
            if(views==null||!views.InspectingHistoricalCloud||previous==null||previous.Payload==null||next==null||next.Payload==null) return false;
            var root=doc.Reminders.Find(row=>row.Id==next.RecordId&&String.IsNullOrEmpty(row.ParentId));
            if(root==null||root.Repeat!="once"||!ReminderStore.IsTaskClosed(root)||root.PendingAlert||root.SyncLocalOnly||
                root.AwaitingRestoreCheck||InboxHeld(db,root.Id)||!root.ExplicitlyActive.HasValue||
                journal.FindConflict(root.Id)!=null||journal.FindSeriesConflict(root.Id)!=null||
                HasUnfinishedOccurrence(doc,root.Id)) return false;
            var rule=ReminderSyncPayload.DecodeSeries(previous);
            if(!SameWireSchedule(root,rule.ToLocalCandidate())||root.ExplicitlyActive.Value!=rule.Active) return false;
            DateTime original;
            if(!ReminderStore.TryParse(root.OriginalDueLocal??root.SyncAnchorLocal??root.DueLocal,out original)||
                original.Second!=0||rule.DueLocal!=ReminderStore.ToValue(original)) return false;
            var action=ReminderSlotAction.Project(root,root,original);
            if(!ReminderFieldMerge.Views.PastTerminal(action)||journal.FindConflict(action.Id)!=null||
                journal.FindSeriesConflict(action.Id)!=null) return false;
            foreach(var queued in pending)
            {
                if(queued.RecordId==root.Id||queued.RecordId==action.Id) return false;
                var slot=queued.Collection=="reminder_occurrences"?ReminderSlotAction.Decode(queued):null;
                if(slot!=null&&slot.Series==root.Id) return false;
            }
            var winner=journal.Current("reminder_occurrences",action.Id);
            if(!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(winner))) return false;
            return views.HistoricalReplanProof(previous,next,winner,groups);
        }

        // A peer may receive the explicitly chosen schedule together with
        // its causal closure. Never require another decision for compatible
        // detached slots, or an exact old open action which the new author
        // explicitly closed after observing it. Unconfirmed delivery and
        // unrelated/newer local changes still require a decision.
        private static bool CanAdoptWithoutLosingOccurrences(ReminderDocument doc,ReminderSqlSyncJournal journal,
            ReminderSyncEnvelope previous,ReminderSyncEnvelope next,Dictionary<string,List<ReminderSyncEnvelope>> groups,
            IList<ReminderSyncEnvelope> pending,ReminderFieldMerge.Views views)
        {
            if((journal.UsesSnapshots()&&(views==null||!views.VerifiedChoiceInventory))||previous==null||previous.Payload==null||
                next==null||next.Payload==null) return false;
            var root=doc.Reminders.Find(x=>x.Id==next.RecordId&&String.IsNullOrEmpty(x.ParentId));
            if(root==null||root.SyncLocalOnly||root.AwaitingRestoreCheck) return false;
            var oldRule=ReminderSyncPayload.DecodeSeries(previous).ToLocalCandidate();
            var nextRule=ReminderSyncPayload.DecodeSeries(next).ToLocalCandidate();
            if(SameWireSchedule(root,nextRule)||!SameWireSchedule(root,oldRule)) return false;
            var observed=new HashSet<string>(StringComparer.Ordinal);
            bool actual=false;
            foreach(var row in doc.Reminders)
            {
                bool isRoot=row==root;
                if(!isRoot&&row.ParentId!=root.Id) continue;
                if(isRoot&&(!ReminderStore.HasRecordedOccurrence(row,DateTime.Now)||root.Repeat!="once")) continue;
                if(!isRoot&&ReminderStore.IsTaskClosed(row)) continue;
                DateTime original;
                if(!ReminderStore.TryParse(row.OriginalDueLocal??(isRoot?row.SyncAnchorLocal??row.DueLocal:null),out original)) return false;
                var action=ReminderSlotAction.Project(row,root,original);
                if(action==null) return false;
                observed.Add(action.Original); actual=true;
                if(SlotBelongs(nextRule,action)) continue;
                var known=journal.Current("reminder_occurrences",action.Id);
                List<ReminderSyncEnvelope> history;
                if(known==null||!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(known))||
                    !groups.TryGetValue("reminder_occurrences\n"+action.Id,out history)||
                    journal.FindConflict(action.Id)!=null||journal.FindSeriesConflict(action.Id)!=null||
                    new List<ReminderSyncEnvelope>(pending).Exists(e=>e.RecordId==action.Id)) return false;
                var winner=ReminderFieldMerge.Latest(history);
                var closed=ReminderSlotAction.Decode(winner);
                if(!TerminalAction(closed)||!closed.HasOrigin||winner.Counter<=known.Counter||
                    !IsCausallyBefore(known.Counter,known.DeviceId,winner,groups,known)) return false;
                foreach(var e in history)
                    if(!winner.SameEnvelope(e)&&!ReminderSlotAction.Same(closed,ReminderSlotAction.Decode(e))&&
                        !IsCausallyBefore(e.Counter,e.DeviceId,winner,groups,known)) return false;
            }
            // Unknown exclusions without their exact persisted occurrence are
            // not safe to migrate. Closed/known compatible children above are
            // explicitly retained by ApplySeriesForced.
            if(root.ExcludedSlots!=null)
                foreach(string original in root.ExcludedSlots)
                    if(!observed.Contains(original)&&!doc.Reminders.Exists(row=>row.ParentId==root.Id&&
                        row.OriginalDueLocal==original&&ReminderStore.IsTaskClosed(row))) return false;
            return actual;
        }

        // The confirmed scheduled-to-Inbox kind transition is not an ordinary
        // schedule edit. Its fresh generation explicitly retires every old
        // recurrence projection. Accept this only from verified active-v3
        // snapshot evidence, after the existing competing-root check; do not
        // infer cancellation from a counter, a same-epoch payload, or a
        // child whose ownership/restore state needs human review.
        private static bool CanAdoptExplicitSeriesInbox(ReminderDocument document,ReminderSqlSyncJournal journal,
            ReminderSyncEnvelope previous,ReminderSyncEnvelope next,ReminderFieldMerge.Views views,IList<ReminderSyncEnvelope> pending)
        {
            if(views==null||!views.VerifiedActiveInboxInventory||previous==null||previous.Payload==null||next==null||next.Payload==null||
                next.SchemaVersion!=2||!journal.UsesSnapshots()||
                journal.FindConflict(next.RecordId)!=null||journal.FindSeriesConflict(next.RecordId)!=null) return false;
            var oldRule=ReminderSyncPayload.DecodeSeries(previous).ToLocalCandidate();
            var newRule=ReminderSyncPayload.DecodeSeries(next).ToLocalCandidate();
            // Both clients rotate scheduleEpoch only for an Inbox kind
            // transition. Ordinary schedule edits keep the epoch, and a
            // restarted Windows one-off changes its identity. A fresh active
            // scheduled one-off on this exact old recurring root can therefore
            // be the final state of Inbox -> schedule while this peer was offline.
            bool inboxOrReplannedOnce=ReminderStore.IsInbox(newRule)||
                (newRule.Kind=="scheduled"&&newRule.Repeat=="once"&&newRule.Active);
            if(ReminderStore.IsInbox(oldRule)||oldRule.Repeat=="once"||!oldRule.Active||!inboxOrReplannedOnce||
                !ReminderSyncSeries.CanonicalEpoch(newRule.ScheduleEpoch)||
                newRule.ScheduleEpoch==oldRule.ScheduleEpoch||!views.CausallyReplacesSchedule(previous,next)) return false;
            var root=document.Reminders.Find(row=>row.Id==next.RecordId&&String.IsNullOrEmpty(row.ParentId));
            if(root==null||root.SyncLocalOnly||root.AwaitingRestoreCheck||root.ExplicitlyActive==false||
                !ReminderStore.IsValid(root)||!SameWireSchedule(root,oldRule)) return false;
            var children=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in document.Reminders)
            {
                if(row.ParentId!=root.Id) continue;
                children.Add(row.Id);
                if(row.ScheduleEpoch!=oldRule.ScheduleEpoch||row.SyncLocalOnly||row.AwaitingRestoreCheck||
                    journal.FindConflict(row.Id)!=null||journal.FindSeriesConflict(row.Id)!=null) return false;
            }
            foreach(var queued in pending)
            {
                if(queued.Collection=="reminders"&&queued.RecordId==root.Id) return false;
                if(queued.Collection!="reminder_occurrences") continue;
                var action=ReminderSlotAction.Decode(queued);
                if(action==null)
                {
                    // A tombstone/unknown action cannot prove which generation
                    // it cancels; do not claim it as the confirmed old series.
                    var prior=ReminderSlotAction.Decode(journal.Current(queued.Collection,queued.RecordId));
                    if(children.Contains(queued.RecordId)||(prior!=null&&prior.Series==root.Id)) return false;
                    continue;
                }
                if(action.Series==root.Id&&(!SlotBelongs(oldRule,action)||
                    journal.FindConflict(action.Id)!=null||journal.FindSeriesConflict(action.Id)!=null)) return false;
            }
            return true;
        }

        internal ReminderSyncApplyResult ApplyRemoteSeries(IEnumerable<ReminderSyncEnvelope> records,string spaceId,
            ReminderFieldMerge.Views views=null)
        {
            var all=ValidateInventory(records);
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                long actualRevision;
                ReminderDocument current=ReadDocument(db,out actualRevision);
                PrepareSlotMigration(db,actualRevision);
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(spaceId);
                var fullPending=journal.Pending(Int32.MaxValue);
                RequireCompleteHistory(journal,all,fullPending);
                var pending=Publishable(db,fullPending);
                foreach(var incoming in all.Values)
                    if(InboxHeld(db,incoming)) throw new InvalidDataException("Held local Inbox conflicts with cloud identity.");
                var groups=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
                foreach(var entry in all.Values)
                {
                    journal.ObserveCounter(entry.Counter);
                    string key=entry.Collection+"\n"+entry.RecordId;
                    List<ReminderSyncEnvelope> group;
                    if(!groups.TryGetValue(key,out group)) groups[key]=group=new List<ReminderSyncEnvelope>();
                    group.Add(entry);
                }
                var result=new ReminderSyncApplyResult();
                var before=Capture(current,null);
                var rescheduled=new HashSet<string>(StringComparer.Ordinal);
                var edits=new HashSet<string>(StringComparer.Ordinal);
                var held=ReviewQueuedChanges(journal,all,groups,result,edits,pending);
                foreach(var group in groups.Values)
                {
                    var entry=group[0];
                    if(entry.Collection=="reminder_occurrences"||held.Contains(entry.RecordId)) continue;
                    Entry existing;
                    if(before.TryGetValue(entry.RecordId,out existing)&&existing.Item.SyncLocalOnly) continue;
                    // A pending local title can have a higher revision than the
                    // cloud schedule. Keep the cloud identity separate from the
                    // merged payload so the user can still resolve the conflict.
                    var remote=ReminderFieldMerge.Latest(group);
                    var local=journal.Current(entry.Collection,entry.RecordId);
                    if(views!=null && remote.Payload!=null && local!=null && local.Payload!=null)
                    {
                        var writer=journal.Device();
                        bool combined;
                        var peer=ReminderFieldMerge.Merge(group.FindAll(e=>e.DeviceId!=writer),out combined);
                        int mask=views.Competing(writer,local,peer,journal.FieldBase(entry.RecordId));
                        if(mask!=0)
                        {
                            string kind="fields-"+mask.ToString(CultureInfo.InvariantCulture);
                            result.Conflicts.Add(new ReminderSyncConflict(entry.RecordId,kind,"Concurrent changes to the same field."));
                            AddSeriesConflict(journal,current,peer,peer,kind);
                            continue;
                        }
                    }
                    if(local!=null) group.Add(local);
                    bool derived;
                    entry=ReminderFieldMerge.Merge(group,out derived);
                    bool changed=false;
                    bool safeReplan=CanReplanClosedRoot(db,current,journal,local,entry,fullPending,views,groups);
                    bool reviewedCompatible=CanAdoptWithoutLosingOccurrences(current,journal,local,entry,groups,fullPending,views);
                    bool cancelledSeries=CanAdoptExplicitSeriesInbox(current,journal,local,entry,views,fullPending);
                    try
                    {
                        if(entry.Payload==null&&before.ContainsKey(entry.RecordId))
                        {
                            // A higher counter may come from unrelated edits on
                            // the deleting peer. V1 has no causal base for deletes.
                            // A lone creation appears twice after adding local,
                            // so compare revisions, not the size of the group.
                            bool publishedEdit=local!=null&&local.Payload!=null&&journal.AuthoredHere(local)&&
                                (local.Counter>=entry.Counter||group.Exists(other=>
                                    other.Payload!=null&&!other.SameEnvelope(local)));
                            if(edits.Contains(entry.RecordId)||publishedEdit||
                                (views!=null && HasUnconfirmedSlot(current,journal,entry,pending)))
                                throw new ReminderSyncConflictException("delete","Remote deletion conflicts with a local edit.");
                        }
                        if(derived)
                        {
                            changed=reviewedCompatible||cancelledSeries?ApplySeriesForced(current,entry,journal,result):MergeRemoteSeries(current,entry,result,false,safeReplan);
                            journal.RecordLocal(entry.Collection,entry.RecordId,entry.Payload);
                            if(changed) result.Applied++;
                        }
                        else if(journal.ApplyRemote(entry,delegate {
                            changed=reviewedCompatible||cancelledSeries?ApplySeriesForced(current,entry,journal,result):MergeRemoteSeries(current,entry,result,views!=null,safeReplan);
                        })) { if(changed) result.Applied++; }
                        if(changed&&local!=null&&local.Payload!=null&&entry.Payload!=null)
                        {
                            var oldRule=ReminderSyncPayload.DecodeSeries(local).ToLocalCandidate();
                            var newRule=ReminderSyncPayload.DecodeSeries(entry).ToLocalCandidate();
                            if(!SameWireSchedule(oldRule,newRule)) rescheduled.Add(entry.RecordId);
                        }
                    }
                    catch(ReminderSyncConflictException conflict)
                    {
                        result.Conflicts.Add(new ReminderSyncConflict(entry.RecordId,conflict.Code,conflict.Message));
                        AddSeriesConflict(journal,current,entry,remote,conflict.Code);
                    }
                }
                var checkedPending=ReconcileDeletedTerminalQueue(db,current,journal,result,pending,views,all);
                checkedPending=ReconcileHistoricalQueue(db,current,journal,result,checkedPending,views);
                MergeSlots(db,current,journal,groups,result,checkedPending,views,rescheduled);
                journal.StoreUnmatched(result.Unmatched);
                // First-sync confirmation imports schedules before occurrences.
                // Never arm a restored row in that gap or after an incomplete pass.
                if(result.SkippedOccurrences==0&&result.Conflicts.Count==0)
                    foreach(var row in current.Reminders)
                    {
                        if(!row.AwaitingRestoreCheck) continue;
                        string root=String.IsNullOrEmpty(row.ParentId)?row.Id:row.ParentId;
                        var accepted=journal.Current("reminders",root);
                        if(accepted==null||accepted.Payload==null) continue;
                        row.AwaitingRestoreCheck=false;
                        result.Applied++;
                    }
                foreach(var row in journal.Conflicts())
                    if(!result.Conflicts.Exists(delegate(ReminderSyncConflict c) { return c.RecordId==row.RecordId; }))
                        journal.DeleteConflict(row.RecordId);
                foreach(var row in journal.SeriesConflicts())
                    if(!result.Conflicts.Exists(delegate(ReminderSyncConflict c) { return c.RecordId==row.RecordId; }))
                        journal.DeleteSeriesConflict(row.RecordId);
                ReminderTransferMetrics.Emit("queue",0);
                int limit=views==null?101:Int32.MaxValue;
                result.UploadBatch=ReminderSyncClient.SelectUploadBatch(
                    Publishable(db,journal.Pending(Int32.MaxValue)),
                    result.Conflicts,limit,result.CheckedSlots);
                if(result.Changed)
                {
                    PromoteDocument(current); var after=Capture(current,before);
                    WriteChanges(db,before,after);
                    long newRevision=checked(actualRevision+1);
                    using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
                    { update.Bind(1,newRevision); update.Bind(2,current.Version); update.Run(); }
                    db.Exec("COMMIT;");
                    snapshot=after; revision=newRevision; version=current.Version; boundary=current.HistoryStartedLocal;
                }
                else db.Exec("COMMIT;");
                return result;
            }
        }

        private static Dictionary<string,ReminderSyncEnvelope> ValidateInventory(IEnumerable<ReminderSyncEnvelope> records)
        {
            if(records==null) throw new ArgumentNullException("records");
            var all=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            foreach(var entry in records)
            {
                if(entry==null) throw new InvalidDataException("Missing immutable envelope.");
                string name=entry.ObjectName();
                var exact=ReminderSyncEnvelope.Decode(name,entry.Encode());
                if(exact.Collection=="reminders"&&exact.Payload!=null) ReminderSyncPayload.DecodeSeries(exact);
                ReminderSyncEnvelope old;
                if(all.TryGetValue(name,out old)&&!old.SameEnvelope(exact))
                    throw new InvalidDataException("Conflicting immutable revision.");
                all[name]=exact;
            }
            return all;
        }

        // One explicit user decision for an occurrence conflict. The decision is
        // applied only while both sides still match what the user saw; otherwise
        // nothing changes and the caller refreshes the conflict list.
        internal string ResolveOccurrenceConflict(IEnumerable<ReminderSyncEnvelope> records,string spaceId,
            string recordId,bool keepLocal,string expectedRemoteObject,ReminderSyncConflictDisplay expected=null,
            string historicalChoice=null)
        {
            if(String.IsNullOrEmpty(recordId)) throw new ArgumentException("recordId");
            var all=ValidateInventory(records);
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                long actualRevision;
                ReminderDocument current=ReadDocument(db,out actualRevision);
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(spaceId);
                var conflict=journal.FindConflict(recordId);
                if(conflict==null) { db.Exec("COMMIT;"); return "missing"; }
                if(expected!=null&&(expected.Detected!=conflict.Detected||expected.LocalCounter!=conflict.LocalCounter||
                    expected.RemoteCounter!=conflict.RemoteCounter||expected.LocalDevice!=conflict.LocalDevice||
                    expected.DocumentRevision!=actualRevision))
                { db.Exec("COMMIT;"); return "stale"; }
                if(conflict.HistoricalChoices!=null)
                {
                    if(expected==null||expected.HistoricalChoicesEncoded!=conflict.HistoricalChoices||
                        String.IsNullOrEmpty(expected.InventoryHeads)||String.IsNullOrEmpty(historicalChoice))
                    { db.Exec("COMMIT;"); return "stale"; }
                    return ResolveHistoricalOccurrence(db,current,actualRevision,journal,all,conflict,historicalChoice);
                }
                if(historicalChoice!=null) { db.Exec("COMMIT;"); return "stale"; }
                ReminderSyncEnvelope remote=null;
                foreach(var entry in all.Values)
                {
                    if(entry.Collection!="reminder_occurrences"||entry.RecordId!=recordId) continue;
                    if(remote==null||ReminderSyncClient.Compare(entry,remote)>0) remote=entry;
                }
                string remoteName=remote==null?"":remote.ObjectName();
                var local=journal.Current("reminder_occurrences",recordId);
                if(!String.Equals(remoteName,conflict.RemoteObject??"",StringComparison.Ordinal)||
                    !String.Equals(expectedRemoteObject??"",remoteName,StringComparison.Ordinal)||
                    (remote!=null&&!String.Equals(remote.Payload,conflict.RemotePayload,StringComparison.Ordinal))||
                    local==null||!String.Equals(local.Payload,conflict.LocalPayload,StringComparison.Ordinal)||
                    !String.Equals(local.DeviceId,conflict.LocalDevice,StringComparison.Ordinal)||
                    local.Counter!=conflict.LocalCounter)
                { db.Exec("COMMIT;"); return "stale"; }
                var stored=ReminderSlotAction.Decode(local);
                var incoming=ReminderSlotAction.Decode(remote);
                if(stored==null||remote==null||(remote.Payload!=null&&incoming==null))
                { db.Exec("COMMIT;"); return "stale"; }
                ReminderItem root=current.Reminders.Find(row=>row.Id==stored.Series&&String.IsNullOrEmpty(row.ParentId));
                if(root==null||root.SyncLocalOnly||InboxHeld(db,root.Id)||root.AwaitingRestoreCheck||
                    journal.FindSeriesConflict(root.Id)!=null)
                { db.Exec("COMMIT;"); return "stale"; }
                // Validate actual local projection if present. An incompatible
                // old slot may already have been detached from the new rule;
                // its exact journal revision is still the displayed choice.
                var projected=ProjectOccurrence(current,recordId,stored.Series,stored);
                if(projected!=null&&!ReminderSlotAction.Same(projected,stored))
                { db.Exec("COMMIT;"); return "stale"; }
                if(SlotBelongs(root,stored)&&projected==null)
                { db.Exec("COMMIT;"); return "stale"; }
                RequireCompleteHistory(journal,all);
                foreach(var e in all.Values) journal.ObserveCounter(e.Counter);
                var before=Capture(current,null);
                var choice=keepLocal?stored:incoming;
                bool fits=SlotBelongs(root,stored);
                if(!fits&&choice!=null&&!TerminalAction(choice))
                {
                    if(!RestoreDetachedSlot(current,journal,all,root,choice))
                    { db.Exec("COMMIT;"); return "stale"; }
                }
                if(choice==null||!fits&&!TerminalAction(choice))
                    choice=new ReminderSlotAction{Id=stored.Id,Series=stored.Series,Original=stored.Original,
                        ScheduleEpoch=stored.ScheduleEpoch,State="skipped",Effective=null};
                if(fits)
                {
                    var existing=current.Reminders.Find(row=>row.Id==recordId);
                    if(existing==null&&root.Repeat=="once") existing=root;
                    if(!choice.Install(current,root,existing)) throw new InvalidDataException("Cannot apply the selected occurrence.");
                }
                else
                    current.Reminders.RemoveAll(row=>row.Id==recordId&&row.ParentId==root.Id&&!ReminderStore.IsTaskClosed(row));
                journal.DeleteOutboxEntry("reminder_occurrences",recordId);
                journal.RecordLocal("reminder_occurrences",recordId,
                    choice.WithOrigin(remote,ReminderStore.ToValue(DateTime.Now)).Encode());
                journal.SetSlotBase(recordId,remote.ObjectName());
                journal.DeleteConflict(recordId);
                PromoteDocument(current); var after=Capture(current,before);
                WriteChanges(db,before,after);
                long newRevision=checked(actualRevision+1);
                using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
                { update.Bind(1,newRevision); update.Bind(2,current.Version); update.Run(); }
                db.Exec("COMMIT;");
                snapshot=after; revision=newRevision; version=current.Version; boundary=current.HistoryStartedLocal;
                return "resolved";            }
        }

        private string ResolveHistoricalOccurrence(ReminderSqlConnection db,ReminderDocument current,long actualRevision,
            ReminderSqlSyncJournal journal,Dictionary<string,ReminderSyncEnvelope> all,
            ReminderSqlSyncJournal.ReminderSyncConflictRow conflict,string historicalChoice)
        {
            string id=conflict.RecordId;
            var accepted=journal.Current("reminder_occurrences",id);
            bool noBaseline=conflict.LocalCounter==0;
            var shown=DecodeHistoricalChoices(conflict.HistoricalChoices);
            var stored=ReminderSlotAction.Decode(noBaseline?shown.Count==0?null:shown[0]:accepted);
            if(!journal.UsesSnapshots()||!ReminderFieldMerge.Views.PastTerminal(stored)||
                (noBaseline?accepted!=null||shown[0].DeviceId!=conflict.LocalDevice||shown[0].Payload!=conflict.LocalPayload:
                 accepted.DeviceId!=conflict.LocalDevice||accepted.Counter!=conflict.LocalCounter||
                 accepted.Payload!=conflict.LocalPayload))
            { db.Exec("COMMIT;"); return "stale"; }
            var root=current.Reminders.Find(r=>r.Id==stored.Series&&String.IsNullOrEmpty(r.ParentId));
            var rule=journal.Current("reminders",stored.Series);
            if(root==null||rule==null||rule.Payload==null||root.SyncLocalOnly||root.AwaitingRestoreCheck||
                InboxHeld(db,root.Id)||ReminderStore.IsInbox(root)||root.ScheduleEpoch!=stored.ScheduleEpoch||
                SlotBelongs(root,stored)||!SameWireSchedule(root,ReminderSyncPayload.DecodeSeries(rule).ToLocalCandidate())||
                journal.FindConflict(root.Id)!=null||journal.FindSeriesConflict(root.Id)!=null||journal.FindSeriesConflict(id)!=null||
                current.Reminders.Exists(r=>r.Id==id||r.ParentId==root.Id&&r.OriginalDueLocal==stored.Original)||
                new List<ReminderSyncEnvelope>(journal.Pending(Int32.MaxValue)).Exists(e=>e.RecordId==id||e.RecordId==root.Id))
            { db.Exec("COMMIT;"); return "stale"; }
            var visible=new List<ReminderSyncEnvelope>(all.Values).FindAll(e=>e.Collection=="reminder_occurrences"&&e.RecordId==id);
            var choices=noBaseline?SingleHistoricalChoice(visible):HistoricalReviewChoices(accepted,visible);
            if(noBaseline&&root.Repeat=="once"||choices==null||EncodeHistoricalChoices(choices)!=conflict.HistoricalChoices)
            { db.Exec("COMMIT;"); return "stale"; }
            var selected=choices.Find(e=>e.ObjectName()==historicalChoice);
            if(selected==null) { db.Exec("COMMIT;"); return "stale"; }
            var chosen=ReminderSlotAction.Decode(selected);
            if(chosen==null) { db.Exec("COMMIT;"); return "stale"; }
            RequireCompleteHistory(journal,all);
            foreach(var e in all.Values) journal.ObserveCounter(e.Counter);
            var before=Capture(current,null);
            if(!TerminalAction(chosen))
            {
                // Preserve only the explicitly selected old open action as the
                // existing deterministic detached one-off, never revert rule.
                if(!RestoreDetachedSlot(current,journal,all,root,chosen))
                { db.Exec("ROLLBACK;"); return "stale"; }
                chosen=new ReminderSlotAction {Id=stored.Id,Series=stored.Series,Original=stored.Original,
                    ScheduleEpoch=stored.ScheduleEpoch,State="skipped",Effective=null};
            }
            // Every displayed differing intent is adjudicated by this choice.
            // Emit one terminal witness per currently present differing branch;
            // previous equivalent witnesses are reused, not endlessly duplicated.
            var targets=visible.FindAll(e=>!ReminderSlotAction.Same(chosen,ReminderSlotAction.Decode(e)));
            var max=ReminderFieldMerge.Latest(visible);
            if(max!=null&&!targets.Exists(e=>e.SameEnvelope(max))) targets.Add(max);
            targets.Sort((a,b)=>ReminderSyncClient.Compare(a,b));
            if(targets.Count==0) throw new InvalidDataException("Historical review lacks actual variants.");
            foreach(var e in targets)
                journal.RecordLocal("reminder_occurrences",id,chosen.WithOrigin(e,ReminderStore.ToValue(DateTime.Now)).Encode());
            journal.SetSlotBase(id,max.ObjectName());
            journal.DeleteConflict(id);
            PromoteDocument(current); var after=Capture(current,before);
            WriteChanges(db,before,after);
            long newRevision=checked(actualRevision+1);
            using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
            { update.Bind(1,newRevision); update.Bind(2,current.Version); update.Run(); }
            db.Exec("COMMIT;");
            snapshot=after; revision=newRevision; version=current.Version; boundary=current.HistoryStartedLocal;
            return "resolved";
        }

        internal sealed class HistoricalVariant
        {
            internal string ObjectName,State,Effective,Changed;
            internal bool Accepted;
        }

        internal sealed class ReminderSyncConflictDisplay
        {
            internal string Kind; // occurrence or series
            internal string HistoricalChoicesEncoded;
            internal string DiagnosticReason;
            internal IList<HistoricalVariant> HistoricalVariants;
            internal string RecordId,SeriesId,RemoteObject,Title,Original,Device;
            internal string LocalState,LocalEffective,RemoteState,RemoteEffective;
            internal string LocalChanged,RemoteChanged;
            internal string SeriesKind,SeriesLocalPayload,SeriesRemotePayload;
            // Presentation-only availability hints; the resolving transaction
            // still revalidates every exact revision and actual local row.
            internal string LocalDevice,LocalChoiceUnavailable,RemoteChoiceUnavailable;
            internal int OpenOccurrences,ClosedOccurrences;
            internal long Detected,LocalCounter,RemoteCounter,DocumentRevision;
            internal string InventoryHeads;
            internal bool OutdatedSlot;
        }

        // Raw conflict data for the UI. Localized text is built in Reminders.cs
        // so the storage layer never contains user-facing literals. Only the
        // conflicting rows are read; a large history is never loaded here.
        internal IList<ReminderSyncConflictDisplay> ReadSyncConflicts(bool includeDiagnostics=false)
        {
            lock(gate)
            using(var db=new ReminderSqlConnection(path,1))
            {
                if(!SyncTablesExist(db)) return new List<ReminderSyncConflictDisplay>().AsReadOnly();
                db.Exec("BEGIN;");
                var journal=new ReminderSqlSyncJournal(db);
                var stored=journal.Conflicts();
                var seriesStored=journal.SeriesConflicts();
                var diagnostics=includeDiagnostics?journal.Unmatched():new List<ReminderUnmatchedDetail>();
                var result=new List<ReminderSyncConflictDisplay>();
                if(stored.Count==0&&seriesStored.Count==0&&diagnostics.Count==0)
                {
                    db.Exec("COMMIT;");
                    return result.AsReadOnly();
                }
                long displayedRevision;
                using(var q=db.Prepare("SELECT revision FROM metadata WHERE id=1"))
                { if(!q.Next()) throw new InvalidDataException("Reminder revision missing."); displayedRevision=q.Number(0); }
                string displayedHeads=null;
                if(HasSnapshotTable(db))
                {
                    var names=new List<string>();
                    using(var q=db.Prepare("SELECT k FROM sync_v2 WHERE k LIKE 'ph2-%'"))
                        while(q.Next()) names.Add(q.StringValue(0));
                    names=new List<string>(ReminderSyncClient.SelectHeads(names,null).Values);
                    names.Sort(StringComparer.Ordinal);
                    displayedHeads=String.Join("\n",names);
                }
                var serializer=new DataContractJsonSerializer(typeof(ReminderItem));
                foreach(var row in stored)
                {
                    var localAction=ReminderSlotAction.Decode(new ReminderSyncEnvelope {
                        Collection="reminder_occurrences",RecordId=row.RecordId,Payload=row.LocalPayload,
                        DeviceId=row.LocalDevice,Counter=Math.Max(1,row.LocalCounter),SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(row.LocalPayload) });
                    var remoteAction=ReminderSlotAction.Decode(new ReminderSyncEnvelope {
                        Collection="reminder_occurrences",RecordId=row.RecordId,Payload=row.RemotePayload,
                        DeviceId=row.RemoteDevice,Counter=Math.Max(1,row.RemoteCounter),SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(row.RemotePayload) });
                    if(row.HistoricalChoices!=null&&row.LocalCounter==0) localAction=null;
                    var identity=localAction??remoteAction;
                    string seriesId=identity==null?null:identity.Series;
                    string title=null; ReminderItem seriesItem=null;
                    if(seriesId!=null)
                    {
                        using(var read=db.Prepare("SELECT payload FROM reminders WHERE id=?1"))
                        {
                            read.Bind(1,seriesId);
                            if(read.Next())
                            {
                                try
                                {
                                    seriesItem=(ReminderItem)serializer.ReadObject(new MemoryStream(read.Blob(0),false));
                                    title=seriesItem.Title;
                                }
                                catch(SerializationException) { title=null; }
                            }
                        }
                    }
                    string localUnavailable=localAction==null?"local-unavailable":seriesItem!=null&&seriesItem.SyncLocalOnly?"local-only":null;
                    string cloudUnavailable=String.IsNullOrEmpty(row.RemoteObject)?"cloud-unverified":seriesItem!=null&&seriesItem.SyncLocalOnly?"local-only":null;
                    bool outdatedSlot=false;
                    if(cloudUnavailable==null&&identity!=null)
                    {
                        DateTime slot;
                        if(remoteAction==null&&row.RemotePayload!=null) cloudUnavailable="cloud-invalid";
                        else
                        {
                            var rule=seriesItem==null?null:seriesItem.Copy();
                            if(rule!=null) rule.DueLocal=seriesItem.SyncAnchorLocal??seriesItem.DueLocal;
                            outdatedSlot=rule==null||rule.ScheduleEpoch!=identity.ScheduleEpoch||
                                !ReminderStore.TryParse(identity.Original,out slot)||!ReminderSlotAction.Scheduled(rule,slot);
                        }
                    }
                    IList<HistoricalVariant> historicalVariants=null;
                    if(row.HistoricalChoices!=null)
                    {
                        var variants=new List<HistoricalVariant>();
                        var semantics=new List<ReminderSlotAction>();
                        foreach(var entry in DecodeHistoricalChoices(row.HistoricalChoices))
                        {
                            var action=ReminderSlotAction.Decode(entry);
                            if(action==null||semantics.Exists(a=>ReminderSlotAction.Same(a,action))) continue;
                            semantics.Add(action);
                            variants.Add(new HistoricalVariant {ObjectName=entry.ObjectName(),State=action.State,
                                Effective=action.Effective,Changed=action.ChangedLocal,Accepted=row.LocalCounter>0&&variants.Count==0});
                        }
                        historicalVariants=variants.AsReadOnly();
                    }
                    result.Add(new ReminderSyncConflictDisplay {
                        HistoricalChoicesEncoded=row.HistoricalChoices,HistoricalVariants=historicalVariants,
                        LocalChoiceUnavailable=localUnavailable,RemoteChoiceUnavailable=cloudUnavailable,
                        InventoryHeads=displayedHeads,DocumentRevision=displayedRevision,OutdatedSlot=outdatedSlot,
                        LocalCounter=row.LocalCounter,RemoteCounter=row.RemoteCounter,LocalDevice=row.LocalDevice,
                        Kind="occurrence",
                        SeriesId=seriesId,
                        RecordId=row.RecordId,
                        RemoteObject=row.RemoteObject??"",
                        Title=title,
                        Original=identity==null?null:identity.Original,
                        LocalState=localAction==null?null:localAction.State,
                        LocalEffective=localAction==null?null:localAction.Effective,
                        RemoteState=remoteAction==null?null:remoteAction.State,
                        RemoteEffective=remoteAction==null?null:remoteAction.Effective,
                        LocalChanged=localAction==null?null:localAction.ChangedLocal,
                        RemoteChanged=remoteAction==null?null:remoteAction.ChangedLocal,
                        Device=row.RemoteDevice,
                        Detected=row.Detected
                    });
                }
                foreach(var row in journal.SeriesConflicts())
                {
                    string seriesTitle=null; ReminderItem seriesItem=null;
                    var queuedAction=row.Kind=="queued-occurrence"&&row.RemotePayload!=null?ReminderSlotAction.Decode(new ReminderSyncEnvelope{
                        Collection="reminder_occurrences",RecordId=row.RecordId,Payload=row.RemotePayload,DeviceId=row.RemoteDevice,
                        Counter=row.RemoteCounter,SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(row.RemotePayload)}):null;
                    if(row.Kind=="queued-delete"&&row.RemotePayload!=null)
                        seriesTitle=ReminderSyncPayload.DecodeSeries(new ReminderSyncEnvelope {
                            Collection="reminders",RecordId=row.RecordId,Payload=row.RemotePayload,
                            DeviceId=row.RemoteDevice,Counter=row.RemoteCounter,SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(row.RemotePayload) }).Title;
                    using(var read=db.Prepare("SELECT payload FROM reminders WHERE id=?1"))
                    {
                        read.Bind(1,queuedAction==null?row.RecordId:queuedAction.Series);
                        if(read.Next())
                        {
                            try
                            {
                                seriesItem=(ReminderItem)serializer.ReadObject(new MemoryStream(read.Blob(0),false));
                                seriesTitle=seriesItem.Title;
                            }
                            catch(SerializationException) { seriesTitle=null; }
                        }
                    }
                    int open=0,closed=0;
                    using(var read=db.Prepare("SELECT SUM(CASE WHEN status=0 THEN 1 ELSE 0 END),SUM(CASE WHEN status<>0 THEN 1 ELSE 0 END) FROM reminders WHERE series=?1"))
                    {
                        read.Bind(1,row.RecordId);
                        if(read.Next()) { open=(int)read.Number(0); closed=(int)read.Number(1); }
                    }
                    bool queued=row.Kind=="queued-delete"||row.Kind=="queued-occurrence";
                    string localUnavailable=queued?null:seriesItem==null?"local-unavailable":null;
                    string cloudUnavailable=String.IsNullOrEmpty(row.RemoteObject)?"cloud-unverified":null;
                    result.Add(new ReminderSyncConflictDisplay {
                        LocalChoiceUnavailable=localUnavailable,RemoteChoiceUnavailable=cloudUnavailable,
                        InventoryHeads=displayedHeads,DocumentRevision=displayedRevision,
                        LocalCounter=row.LocalCounter,RemoteCounter=row.RemoteCounter,LocalDevice=row.LocalDevice,
                        Kind="series",
                        SeriesId=queuedAction==null?row.RecordId:queuedAction.Series,
                        RecordId=row.RecordId,
                        RemoteObject=row.RemoteObject??"",
                        Title=seriesTitle,
                        Original=queuedAction==null?null:queuedAction.Original,
                        RemoteState=queuedAction==null?null:queuedAction.State,
                        RemoteEffective=queuedAction==null?null:queuedAction.Effective,
                        OutdatedSlot=queuedAction!=null&&!SlotBelongs(seriesItem,queuedAction),
                        SeriesKind=row.Kind,
                        SeriesLocalPayload=row.LocalPayload,
                        SeriesRemotePayload=row.RemotePayload,
                        OpenOccurrences=open,
                        ClosedOccurrences=closed,
                        Device=row.RemoteDevice,
                        Detected=row.Detected
                    });
                }
                foreach(var item in diagnostics)
                {
                    if(result.Exists(r=>r.RecordId==item.Id)) continue;
                    result.Add(new ReminderSyncConflictDisplay {Kind="diagnostic",RecordId=item.Id,SeriesId=item.Series,
                        Title=item.Title,Original=item.Original,RemoteState=item.State,RemoteEffective=item.Effective,
                        DiagnosticReason=item.Reason,LocalChoiceUnavailable="cloud-unverified",RemoteChoiceUnavailable="cloud-unverified"});
                }
                db.Exec("COMMIT;");
                return result.AsReadOnly();
            }
        }

        // The completion of a one-off lives on the schedule row itself. Never
        // project it as a fresh open reminder just to display or keep a conflict.
        private static string LocalConflictSchedule(ReminderItem local, ReminderSyncEnvelope current)
        {
            if(local==null) return null;
            try { return ReminderSyncSeries.Project(local).Encode(); }
            catch(InvalidDataException)
            {
                return current!=null && local.Repeat=="once" && ReminderStore.HasRecordedOccurrence(local,DateTime.Now)
                    ? current.Payload : null;
            }
        }

        private static void AddSeriesConflict(ReminderSqlSyncJournal journal,ReminderDocument document,
            ReminderSyncEnvelope entry,ReminderSyncEnvelope remote,string code)
        {
            string kind=code.StartsWith("fields-",StringComparison.Ordinal)?code:code=="delete"?"delete":"schedule";
            ReminderItem local=document.Reminders.Find(delegate(ReminderItem row) {
                return row.Id==entry.RecordId&&String.IsNullOrEmpty(row.ParentId);
            });
            var current=journal.Current("reminders",entry.RecordId);
            string localPayload=LocalConflictSchedule(local,current);
            if(kind!="delete"&&localPayload==null) return;
            string objectName=remote.ObjectName();
            long counter=current==null?0:current.Counter;
            string device=current==null?null:current.DeviceId;
            var previous=journal.FindSeriesConflict(entry.RecordId);
            long detected=previous!=null&&previous.Kind==kind&&previous.RemoteObject==objectName&&
                String.Equals(previous.RemotePayload,entry.Payload,StringComparison.Ordinal)&&
                String.Equals(previous.LocalPayload,localPayload,StringComparison.Ordinal)&&
                previous.LocalCounter==counter&&String.Equals(previous.LocalDevice,device,StringComparison.Ordinal)
                ?previous.Detected:DateTime.UtcNow.Ticks;
            journal.SaveSeriesConflict(new ReminderSqlSyncJournal.ReminderSeriesConflictRow {
                RecordId=entry.RecordId,Kind=kind,LocalPayload=localPayload,RemotePayload=entry.Payload,
                RemoteDevice=remote.DeviceId,RemoteCounter=remote.Counter,RemoteObject=objectName,
                LocalDevice=device,LocalCounter=counter,Detected=detected
            });
        }

        // A deliberate resolution closes an incompatible original slot using
        // the existing causal action format, not a payload-less retirement.
        // This preserves the identity and permits the exact reply to converge
        // even though the chosen root no longer projects the original slot.
        private static string ConflictSuccessorId(string id,bool occurrence)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                string seed=(occurrence?"reminder-conflict-restore-slot-v1\n":"reminder-conflict-restore-v1\n")+id;
                return (occurrence?"restore-slot-":"restore-")+BitConverter.ToString(
                    sha.ComputeHash(Encoding.UTF8.GetBytes(seed))).Replace("-","").ToLowerInvariant();
            }
        }

        private static bool TerminalAction(ReminderSlotAction action)
        { return action!=null&&(action.State=="skipped"||action.State=="completed"); }

        private static bool SlotBelongs(ReminderItem rule,ReminderSlotAction action)
        {
            DateTime original;
            if(rule==null||action==null||ReminderStore.IsInbox(rule)||rule.ScheduleEpoch!=action.ScheduleEpoch||
                !ReminderStore.TryParse(action.Original,out original)) return false;
            var copy=rule.Copy(); copy.DueLocal=rule.SyncAnchorLocal??rule.DueLocal;
            return ReminderSlotAction.Scheduled(copy,original);
        }

        private static List<ReminderSyncEnvelope> SlotEnvelopes(ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,string series)
        {
            var exact=new Dictionary<string,ReminderSyncEnvelope>(StringComparer.Ordinal);
            Action<ReminderSyncEnvelope> add=delegate(ReminderSyncEnvelope e) {
                var action=e.Collection=="reminder_occurrences"?ReminderSlotAction.Decode(e):null;
                if(action!=null&&action.Series==series) exact[e.ObjectName()]=e;
            };
            foreach(var e in all.Values) add(e);
            foreach(var e in journal.Pending(Int32.MaxValue)) add(e);
            foreach(var e in journal.Records())
                if(e.Collection=="reminder_occurrences"&&e.Payload!=null)
                    add(new ReminderSyncEnvelope {Collection=e.Collection,RecordId=e.RecordId,DeviceId=e.DeviceId,
                        Counter=e.Counter,SchemaVersion=e.SchemaVersion,Payload=e.Payload});
            return new List<ReminderSyncEnvelope>(exact.Values);
        }

        private static void CloseExcludedActions(ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,string series,ReminderItem chosen)
        {
            var byId=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
            foreach(var e in SlotEnvelopes(journal,all,series))
            {
                var action=ReminderSlotAction.Decode(e);
                if(SlotBelongs(chosen,action)) continue;
                List<ReminderSyncEnvelope> group;
                if(!byId.TryGetValue(e.RecordId,out group)) byId.Add(e.RecordId,group=new List<ReminderSyncEnvelope>());
                group.Add(e);
            }
            foreach(var pair in byId)
            {
                var group=pair.Value;
                var latest=ReminderFieldMerge.Latest(group);
                var action=ReminderSlotAction.Decode(latest);
                var remote=ReminderFieldMerge.Latest(group.FindAll(e=>all.ContainsKey(e.ObjectName())));
                var current=journal.Current("reminder_occurrences",pair.Key);
                var localTerminal=ReminderFieldMerge.Latest(new List<ReminderSyncEnvelope>(journal.Pending(Int32.MaxValue)).FindAll(e=>
                    e.Collection=="reminder_occurrences"&&e.RecordId==pair.Key&&TerminalAction(ReminderSlotAction.Decode(e))));
                if(localTerminal!=null&&!ReminderSlotAction.Same(ReminderSlotAction.Decode(localTerminal),action))
                {
                    // Choosing a root schedule does not choose between two
                    // different already completed/skipped actions. Keep the
                    // actual earlier local terminal edit visible for review.
                    var causal=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
                    causal.Add("reminder_occurrences\n"+pair.Key,group);
                    if(!IsCausallyBefore(localTerminal.Counter,localTerminal.DeviceId,latest,causal,current)) continue;
                }
                // A prior tombstone must not be replaced by a stale buried
                // action. A selected root deletion itself covers its old keys.
                if(current!=null&&current.Payload==null&&ReminderSyncClient.Compare(current,latest)>0) continue;
                if(TerminalAction(action))
                {
                    // Keep existing terminal intent verbatim if it already
                    // closes all visible remote open branches; MergeSlots will
                    // deliver/ack the exact pending revision normally.
                    var history=new Dictionary<string,List<ReminderSyncEnvelope>>(StringComparer.Ordinal);
                    history.Add("reminder_occurrences\n"+pair.Key,group);
                    if(!group.Exists(e=>!TerminalAction(ReminderSlotAction.Decode(e))&&
                        !IsCausallyBefore(e.Counter,e.DeviceId,latest,history,current))) continue;
                }
                // Explicitly choosing the schedule authorizes cancellation
                // of only these incompatible actions. Use the latest observed
                // cloud revision as the causal predecessor; retain all other
                // series, compatible slots and closed projections.
                var closing=new ReminderSlotAction {Id=action.Id,Series=action.Series,Original=action.Original,
                    ScheduleEpoch=action.ScheduleEpoch,State=TerminalAction(action)?action.State:"skipped",
                    Effective=TerminalAction(action)?action.Effective:null};
                journal.DeleteOutboxEntry("reminder_occurrences",action.Id);
                journal.RecordLocal("reminder_occurrences",action.Id,
                    closing.WithOrigin(remote??latest,ReminderStore.ToValue(DateTime.Now)).Encode());
                journal.DeleteConflict(action.Id);
                journal.DeleteSeriesConflict(action.Id);
                journal.SetSlotBase(action.Id,(remote??latest).ObjectName());
            }
        }

        private static void RetireDeletedSeriesActions(ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,string series)
        {
            var ids=new HashSet<string>(StringComparer.Ordinal);
            foreach(var e in SlotEnvelopes(journal,all,series)) ids.Add(e.RecordId);
            foreach(string id in ids)
            {
                var remote=ReminderFieldMerge.Latest(new List<ReminderSyncEnvelope>(all.Values).FindAll(e=>
                    e.Collection=="reminder_occurrences"&&e.RecordId==id));
                journal.DeleteOutboxEntry("reminder_occurrences",id);
                journal.DeleteRecord("reminder_occurrences",id);
                if(remote!=null) journal.ApplyRemote(remote,delegate {});
                journal.DeleteConflict(id); journal.DeleteSeriesConflict(id);
            }
        }

        private static bool SuccessorAlreadyKnown(ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,string id)
        {
            return doc.Reminders.Exists(row=>row.Id==id||row.ParentId==id)||journal.Current("reminders",id)!=null||
                new List<ReminderSyncEnvelope>(all.Values).Exists(e=>e.Collection=="reminders"&&e.RecordId==id);
        }

        private static bool ReuseExactSuccessor(ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,ReminderItem desired,IList<ReminderSlotAction> actions)
        {
            var existing=doc.Reminders.Find(row=>row.Id==desired.Id&&String.IsNullOrEmpty(row.ParentId));
            var current=journal.Current("reminders",desired.Id);
            if(existing==null||existing.SyncLocalOnly||existing.AwaitingRestoreCheck||current==null||current.Payload==null||
                journal.FindSeriesConflict(desired.Id)!=null) return false;
            var expected=ReminderSyncSeries.Project(desired);
            if(!ReminderFieldMerge.SameContent(expected,ReminderSyncPayload.DecodeSeries(current))) return false;
            if(!SameWireSchedule(existing,expected.ToLocalCandidate())||existing.Title!=expected.Title||
                (existing.ExplicitlyActive??existing.Active)!=expected.Active||existing.Favorite!=expected.Favorite||
                ReminderStore.IsInbox(existing)&&existing.InboxRank!=expected.InboxRank) return false;
            foreach(var row in all.Values)
                if(row.Collection=="reminders"&&row.RecordId==desired.Id&&
                    (row.Payload==null||!ReminderFieldMerge.SameContent(expected,ReminderSyncPayload.DecodeSeries(row)))) return false;
            foreach(var action in actions)
            {
                var known=journal.Current("reminder_occurrences",action.Id);
                if(known==null||!ReminderSlotAction.Same(action,ReminderSlotAction.Decode(known))||
                    journal.FindConflict(action.Id)!=null||journal.FindSeriesConflict(action.Id)!=null) return false;
                foreach(var row in all.Values)
                    if(row.Collection=="reminder_occurrences"&&row.RecordId==action.Id&&
                        !ReminderSlotAction.Same(action,ReminderSlotAction.Decode(row))) return false;
            }
            return true;
        }

        // Restore an explicitly retained deleted reminder under one canonical
        // successor identity. An immutable old tombstone remains authoritative
        // for its old ID; retaining local never creates a local-only fork.
        private static bool RestoreDeletedSeries(ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,ReminderItem original,string localPayload,ReminderSyncEnvelope deletion)
        {
            string id=ConflictSuccessorId(original.Id,false);
            bool already=SuccessorAlreadyKnown(doc,journal,all,id);
            var selected=ReminderSyncPayload.DecodeSeries(new ReminderSyncEnvelope {Collection="reminders",RecordId=original.Id,
                DeviceId="restore",Counter=Int64.MaxValue,SchemaVersion=ReminderSqlSyncJournal.PayloadSchema(localPayload),Payload=localPayload},true);
            selected.Id=id; selected.FieldRevisions=null; selected.RankRevision=null;
            var successor=selected.ToLocalCandidate();
            bool delivered=successor.Repeat=="once"&&!ReminderStore.IsInbox(successor)&&
                ReminderStore.HasRecordedOccurrence(original,DateTime.Now);
            var actions=new List<ReminderSlotAction>();
            var completion=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var row in doc.Reminders)
            {
                if(row.Id!=original.Id&&row.ParentId!=original.Id) continue;
                if(row.Repeat!="once"||ReminderStore.IsInbox(original)) continue;
                DateTime slot;
                if(!ReminderStore.TryParse(row.OriginalDueLocal??(row==original?row.SyncAnchorLocal??row.DueLocal:null),out slot)) continue;
                var action=ReminderSlotAction.Project(row,original,slot);
                if(action==null&&row==original&&delivered)
                    action=new ReminderSlotAction {Id=ReminderStore.OccurrenceId(original,slot),Series=original.Id,
                        Original=ReminderStore.ToValue(slot),Effective=ReminderStore.ToValue(slot),State="moved",ScheduleEpoch=original.ScheduleEpoch};
                if(action==null||!SlotBelongs(successor,action)) continue;
                action.Series=id; action.Id=ReminderStore.OccurrenceId(successor,slot);
                if(action.State=="completed"&&row.CompletedLocal!=null) completion[action.Id]=row.CompletedLocal;
                actions.Add(action);
            }
            if(already&&!ReuseExactSuccessor(doc,journal,all,successor,actions)) return false;
            // The old record is dead in the cloud. Only explicit, selected
            // actions under the old identity are retired. Keep unrelated queue.
            RetireDeletedSeriesActions(journal,all,original.Id);
            journal.DeleteOutboxEntry("reminders",original.Id);
            journal.DeleteRecord("reminders",original.Id);
            journal.ApplyRemote(deletion,delegate {});
            doc.Reminders.RemoveAll(row=>row.Id==original.Id||row.ParentId==original.Id);
            if(already) return true;
            journal.RecordLocal("reminders",id,ReminderSyncSeries.Project(successor).Encode(),true,true);
            doc.Reminders.Add(successor);
            foreach(var action in actions)
            {
                ReminderItem existing=successor.Repeat=="once"?successor:null;
                if(!action.Install(doc,successor,existing)) throw new InvalidDataException("Cannot restore the selected occurrence.");
                string completed;
                if(completion.TryGetValue(action.Id,out completed))
                {
                    var selectedRow=existing??doc.Reminders.Find(row=>row.Id==action.Id);
                    if(selectedRow!=null) selectedRow.CompletedLocal=completed;
                }
                journal.RecordLocal("reminder_occurrences",action.Id,action.WithOrigin(null,ReminderStore.ToValue(DateTime.Now)).Encode());
            }
            return true;
        }

        private static bool RestoreDetachedSlot(ReminderDocument doc,ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> all,ReminderItem originalRoot,ReminderSlotAction selected)
        {
            string id=ConflictSuccessorId(selected.Id,true);
            bool already=SuccessorAlreadyKnown(doc,journal,all,id);
            if(originalRoot==null||selected.Effective==null) return false;
            DateTime due;
            if(!ReminderStore.TryParse(selected.Effective,out due)) return false;
            var detached=new ReminderItem {Id=id,Title=originalRoot.Title,Repeat="once",DueLocal=selected.Effective,
                SyncAnchorLocal=selected.Effective,ScheduleEpoch=selected.ScheduleEpoch,Active=due>DateTime.Now,
                ExplicitlyActive=true,OnceDeliveryConsumed=due<=DateTime.Now,TaskCompleted=false};
            var successor=new ReminderSlotAction {Id=ReminderStore.OccurrenceId(detached,due),Series=id,
                Original=selected.Effective,Effective=selected.Effective,State=selected.State,ScheduleEpoch=detached.ScheduleEpoch};
            if(already) return ReuseExactSuccessor(doc,journal,all,detached,new[]{successor});
            journal.RecordLocal("reminders",id,ReminderSyncSeries.Project(detached).Encode(),true,true);
            doc.Reminders.Add(detached);
            if(!successor.Install(doc,detached,detached)) throw new InvalidDataException("Cannot preserve the selected reminder.");
            journal.RecordLocal("reminder_occurrences",successor.Id,successor.WithOrigin(null,ReminderStore.ToValue(DateTime.Now)).Encode());
            return true;
        }

        // Applies a remote series revision after an explicit user decision.
        // Closed history is preserved; only open occurrences outside the new
        // schedule are retired, and only because the user accepted that.
        private static bool ApplySeriesForced(ReminderDocument document,ReminderSyncEnvelope entry,
            ReminderSqlSyncJournal journal,ReminderSyncApplyResult result)
        {
            int root=-1;
            for(int i=0;i<document.Reminders.Count;i++)
                if(document.Reminders[i].Id==entry.RecordId) { root=i; break; }
            if(entry.Payload==null)
            {
                for(int i=document.Reminders.Count-1;i>=0;i--)
                {
                    ReminderItem row=document.Reminders[i];
                    if(row.Id==entry.RecordId||row.ParentId==entry.RecordId) document.Reminders.RemoveAt(i);
                }
                result.Deleted++;
                return true;
            }
            ReminderItem candidate=ReminderSyncPayload.DecodeSeries(entry).ToLocalCandidate();
            if(root<0)
            {
                document.Reminders.Add(candidate);
                result.Added++;
                return true;
            }
            if(SameWireSchedule(document.Reminders[root],candidate))
                return MergeRemoteSeries(document,entry,result,true);
            document.Reminders[root]=candidate;
            for(int i=document.Reminders.Count-1;i>=0;i--)
            {
                ReminderItem row=document.Reminders[i];
                if(row.ParentId!=entry.RecordId) continue;
                DateTime slot=default(DateTime);
                string original=row.OriginalDueLocal??row.SyncAnchorLocal??row.DueLocal;
                var rule=candidate.Copy(); rule.DueLocal=candidate.SyncAnchorLocal??candidate.DueLocal;
                bool scheduled=candidate.ScheduleEpoch==row.ScheduleEpoch&&ReminderStore.TryParse(original,out slot)&&
                    ReminderSlotAction.Scheduled(rule,slot);
                if(scheduled)
                {
                    // The retained compatible detached child must still
                    // suppress the same slot on the rebuilt root.
                    DateTime cursor;
                    if(candidate.Repeat!="once"&&ReminderStore.TryParse(candidate.DueLocal,out cursor)&&slot>=cursor)
                    {
                        if(slot==cursor&&candidate.Active) candidate.ApplyFrom(ReminderStore.AfterOccurrence(candidate,slot));
                        else
                        {
                            var excluded=new List<string>(candidate.ExcludedSlots??new string[0]);
                            if(!excluded.Contains(original)) excluded.Add(original);
                            excluded.Sort(StringComparer.Ordinal);candidate.ExcludedSlots=excluded.ToArray();
                        }
                    }
                    continue;
                }
                if(candidate.ScheduleEpoch==row.ScheduleEpoch&&ReminderStore.IsTaskClosed(row)) continue;
                document.Reminders.RemoveAt(i);
            }
            result.Updated++;
            return true;
        }

        // One explicit user decision for a series conflict. The decision is
        // applied only while the local revision and the foreign object still
        // match what the user saw.
        internal string ResolveSeriesConflict(IEnumerable<ReminderSyncEnvelope> records,string spaceId,
            string recordId,bool keepLocal,string expectedRemoteObject,ReminderSyncConflictDisplay expected=null)
        {
            if(String.IsNullOrEmpty(recordId)) throw new ArgumentException("recordId");
            var all=ValidateInventory(records);
            lock(gate)
            using(var db=new ReminderSqlConnection(path,2))
            {
                db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                long actualRevision;
                ReminderDocument document=ReadDocument(db,out actualRevision);
                var journal=new ReminderSqlSyncJournal(db);
                journal.RequireSpace(spaceId);
                var stored=journal.FindSeriesConflict(recordId);
                if(stored==null) { db.Exec("COMMIT;"); return "missing"; }
                if(expected!=null&&(expected.Detected!=stored.Detected||expected.LocalCounter!=stored.LocalCounter||
                    expected.RemoteCounter!=stored.RemoteCounter||expected.LocalDevice!=stored.LocalDevice||
                    expected.DocumentRevision!=actualRevision))
                { db.Exec("COMMIT;"); return "stale"; }
                string collection=stored.Kind=="queued-occurrence"?"reminder_occurrences":"reminders";
                var mergeGroup=new List<ReminderSyncEnvelope>();
                foreach(var entry in all.Values)
                    if(entry.Collection==collection&&entry.RecordId==recordId) mergeGroup.Add(entry);
                int mask=0;
                bool fields=stored.Kind.StartsWith("fields-",StringComparison.Ordinal);
                var remote=ReminderFieldMerge.Latest(mergeGroup);
                if(fields)
                {
                    mask=Int32.Parse(stored.Kind.Substring(7),CultureInfo.InvariantCulture);
                    if(mask<1||mask>15||remote==null||remote.Payload==null) { db.Exec("COMMIT;"); return "stale"; }
                    string writer=journal.Device();
                    bool combined;
                    remote=ReminderFieldMerge.Merge(mergeGroup.FindAll(e=>e.DeviceId!=writer),out combined);
                    if(remote==null || remote.Payload!=stored.RemotePayload) { db.Exec("COMMIT;"); return "stale"; }
                }
                string remoteName=remote==null?"":remote.ObjectName();
                if(!String.Equals(remoteName,stored.RemoteObject??"",StringComparison.Ordinal)||
                    !String.Equals(expectedRemoteObject,remoteName,StringComparison.Ordinal))
                { db.Exec("COMMIT;"); return "stale"; }
                var current=journal.Current(collection,recordId);
                long counter=current==null?0:current.Counter;
                string device=current==null?null:current.DeviceId;
                if(counter!=stored.LocalCounter||
                    !String.Equals(device,stored.LocalDevice,StringComparison.Ordinal))
                { db.Exec("COMMIT;"); return "stale"; }
                if(stored.Kind=="queued-delete"||stored.Kind=="queued-occurrence")
                {
                    if(remote==null) { db.Exec("COMMIT;"); return "unsupported"; }
                    if(current==null||current.Payload!=null||stored.RemotePayload!=remote.Payload||
                        !new List<ReminderSyncEnvelope>(journal.Pending(Int32.MaxValue)).Exists(e=>current.SameEnvelope(e)))
                    { db.Exec("COMMIT;"); return "stale"; }
                    RequireCompleteHistory(journal,all);
                    foreach(var e in all.Values) journal.ObserveCounter(e.Counter);
                    var previous=Capture(document,null);
                    if(stored.Kind=="queued-delete")
                    {
                        if(document.Reminders.Exists(row=>row.Id==recordId||row.ParentId==recordId))
                        { db.Exec("COMMIT;"); return "stale"; }
                        if(keepLocal||remote.Payload==null)
                        {
                            journal.DeleteOutboxEntry("reminders",recordId);
                            journal.DeleteRecord("reminders",recordId);
                            if(remote.Payload==null) journal.ApplyRemote(remote,delegate {});
                            else journal.RecordLocal("reminders",recordId,null);
                            RetireDeletedSeriesActions(journal,all,recordId);
                        }
                        else
                        {
                            // Undo only the exact unpublished deletion, not
                            // earlier local edits waiting for their own receipt.
                            ReminderSyncEnvelope prior=null;
                            foreach(var queued in journal.Pending(Int32.MaxValue))
                            {
                                if(queued.Collection!="reminders"||queued.RecordId!=recordId||queued.SameEnvelope(current)) continue;
                                if(queued.Payload==null||queued.Counter>=current.Counter)
                                { db.Exec("COMMIT;"); return "stale"; }
                                prior=queued;
                            }
                            if(!journal.RemoveExactPending(current)) throw new InvalidDataException("Queued choice changed.");
                            journal.DeleteRecord("reminders",recordId);
                            ReminderSyncEnvelope accepted;
                            if(prior!=null)
                            {
                                // The reviewed operation was deletion, not
                                // the independent earlier offline edit.
                                journal.ApplyRemote(prior,delegate {});
                                accepted=prior;
                            }
                            else
                            {
                                accepted=journal.RecordLocal("reminders",recordId,remote.Payload,true,true);
                                if(journal.UsesSnapshots()) journal.RememberBase(remote);
                            }
                            var restored=ReminderSyncPayload.DecodeSeries(accepted).ToLocalCandidate();
                            restored.AwaitingRestoreCheck=true;
                            document.Reminders.Add(restored);
                        }
                    }
                    else
                    {
                        var incoming=ReminderSlotAction.Decode(remote);
                        if(incoming==null)
                        {
                            if(remote.Payload!=null||document.Reminders.Exists(row=>row.Id==recordId))
                            { db.Exec("COMMIT;"); return "stale"; }
                            if(!journal.RemoveExactPending(current)) throw new InvalidDataException("Queued deletion changed.");
                            journal.DeleteRecord(collection,recordId);
                            journal.ApplyRemote(remote,delegate {});
                            journal.DeleteSeriesConflict(recordId);
                            db.Exec("COMMIT;"); return "resolved";
                        }
                        var root=document.Reminders.Find(row=>row.Id==incoming.Series&&String.IsNullOrEmpty(row.ParentId));
                        if(root==null||root.SyncLocalOnly||root.AwaitingRestoreCheck||InboxHeld(db,root.Id))
                        { db.Exec("COMMIT;"); return "stale"; }
                        bool fits=SlotBelongs(root,incoming);
                        if(!keepLocal&&!fits&&!TerminalAction(incoming)&&!RestoreDetachedSlot(document,journal,all,root,incoming))
                        { db.Exec("COMMIT;"); return "stale"; }
                        var selected=keepLocal||!fits&&!TerminalAction(incoming)?new ReminderSlotAction{Id=incoming.Id,
                            Series=incoming.Series,Original=incoming.Original,ScheduleEpoch=incoming.ScheduleEpoch,State="skipped",Effective=null}:incoming;
                        if(fits)
                        {
                            var existing=document.Reminders.Find(row=>row.Id==recordId);
                            if(existing==null&&root.Repeat=="once") existing=root;
                            if(!selected.Install(document,root,existing)) throw new InvalidDataException("Cannot apply selected occurrence.");
                        }
                        journal.DeleteOutboxEntry(collection,recordId);journal.DeleteRecord(collection,recordId);
                        journal.RecordLocal(collection,recordId,selected.WithOrigin(remote,ReminderStore.ToValue(DateTime.Now)).Encode());
                        journal.SetSlotBase(recordId,remote.ObjectName());
                    }
                    journal.DeleteSeriesConflict(recordId);
                    PromoteDocument(document); var restoredRows=Capture(document,previous);
                    WriteChanges(db,previous,restoredRows);
                    long restoredRevision=checked(actualRevision+1);
                    using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
                    { update.Bind(1,restoredRevision); update.Bind(2,document.Version); update.Run(); }
                    db.Exec("COMMIT;");
                    snapshot=restoredRows; revision=restoredRevision; version=document.Version; boundary=document.HistoryStartedLocal;
                    return "resolved";
                }
                if(current!=null) mergeGroup.Add(current);
                bool derived;
                var merged=ReminderFieldMerge.Merge(mergeGroup,out derived,fields);
                string mergedPayload=merged==null?null:merged.Payload;
                if(!fields&&!String.Equals(mergedPayload,stored.RemotePayload,StringComparison.Ordinal))
                { db.Exec("COMMIT;"); return "stale"; }
                ReminderItem local=document.Reminders.Find(delegate(ReminderItem row) {
                    return row.Id==recordId&&String.IsNullOrEmpty(row.ParentId);
                });
                string localPayload=LocalConflictSchedule(local,current);
                if(!String.Equals(localPayload,stored.LocalPayload,StringComparison.Ordinal))
                { db.Exec("COMMIT;"); return "stale"; }
                RequireCompleteHistory(journal,all);
                // A verified choice becomes a fresh revision above every
                // observed record. An old delivery marker can never veto it.
                foreach(var entry in all.Values) journal.ObserveCounter(entry.Counter);
                var before=Capture(document,null);
                if(mergedPayload==null)
                {
                    if(remote==null||remote.Payload!=null) { db.Exec("COMMIT;"); return "stale"; }
                    if(keepLocal)
                    {
                        if(local==null||localPayload==null||
                            !RestoreDeletedSeries(document,journal,all,local,localPayload,remote))
                        { db.Exec("COMMIT;"); return "stale"; }
                    }
                    else
                    {
                        journal.DeleteOutboxEntry("reminders",recordId);
                        journal.DeleteRecord("reminders",recordId);
                        journal.ApplyRemote(remote,delegate { ApplySeriesForced(document,remote,journal,new ReminderSyncApplyResult()); });
                        // Root deletion covers old action delivery permanently.
                        RetireDeletedSeriesActions(journal,all,recordId);
                    }
                }
                else
                {
                    if(local==null||current==null||current.Payload==null||localPayload==null)
                    { db.Exec("COMMIT;"); return "stale"; }
                    string chosen=fields?ReminderFieldMerge.Choice(merged,keepLocal?current:remote,mask):
                        keepLocal?localPayload:mergedPayload;
                    if(chosen==null) { db.Exec("COMMIT;"); return "stale"; }
                    journal.DeleteOutboxEntry("reminders",recordId);
                    journal.DeleteRecord("reminders",recordId);
                    var accepted=journal.RecordLocal("reminders",recordId,chosen,true,true);
                    if(journal.UsesSnapshots()&&remote!=null&&remote.Payload!=null) journal.RememberBase(remote);
                    var rule=ReminderSyncPayload.DecodeSeries(accepted).ToLocalCandidate();
                    // Keep compatible actions and all unrelated queue rows,
                    // close old incompatible ones only on this explicit decision.
                    CloseExcludedActions(document,journal,all,recordId,rule);
                    ApplySeriesForced(document,accepted,journal,new ReminderSyncApplyResult());
                }
                journal.DeleteSeriesConflict(recordId);
                PromoteDocument(document); var after=Capture(document,before);
                WriteChanges(db,before,after);
                long newRevision=checked(actualRevision+1);
                using(var update=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2 WHERE id=1"))
                { update.Bind(1,newRevision); update.Bind(2,document.Version); update.Run(); }
                db.Exec("COMMIT;");
                snapshot=after; revision=newRevision; version=document.Version; boundary=document.HistoryStartedLocal;
                return "resolved";
            }
        }

        private static ReminderSlotAction ProjectOccurrence(ReminderDocument document,string recordId,string seriesId,
            ReminderSlotAction beforeRollover=null)
        {
            ReminderItem row=document.Reminders.Find(delegate(ReminderItem item) { return item.Id==recordId; });
            if(row==null&&!String.IsNullOrEmpty(seriesId))
            {
                // A one-off reminder keeps its action on the root row, whose id is
                // the series id, while the sync record id is the occurrence id.
                row=document.Reminders.Find(delegate(ReminderItem item) {
                    return item.Id==seriesId&&String.IsNullOrEmpty(item.ParentId)&&item.Repeat=="once";
                });
            }
            if(row==null) return null;
            string parentId=String.IsNullOrEmpty(row.ParentId)?row.Id:row.ParentId;
            ReminderItem parent=document.Reminders.Find(delegate(ReminderItem item) { return item.Id==parentId; });
            if(parent==null) return null;
            string original=row.OriginalDueLocal??(parent==row?row.SyncAnchorLocal??row.DueLocal:null);
            DateTime slot;
            if(!ReminderStore.TryParse(original,out slot)||slot.Second!=0) return null;
            if(beforeRollover!=null&&row.SkipReason=="dayEnded"&&beforeRollover.Original==original&&
                beforeRollover.Id==ReminderStore.OccurrenceId(parent,slot)) return beforeRollover;
            return ReminderSlotAction.Project(row,parent,slot);
        }

        private static void RequireCompleteHistory(ReminderSqlSyncJournal journal,
            Dictionary<string,ReminderSyncEnvelope> inventory,IList<ReminderSyncEnvelope> queued=null)
        {
            var pendingNames=new HashSet<string>(StringComparer.Ordinal);
            var pendingSubjects=new HashSet<string>(StringComparer.Ordinal);
            foreach(var pending in queued??journal.Pending(Int32.MaxValue))
            {
                string name=pending.ObjectName();
                pendingNames.Add(name);
                pendingSubjects.Add(pending.RecordId);
                if(pending.Collection=="reminder_occurrences")
                {
                    var pendingSlot=ReminderSlotAction.Decode(pending);
                    if(pendingSlot!=null) pendingSubjects.Add(pendingSlot.Series);
                }
                ReminderSyncEnvelope found;
                if(inventory.TryGetValue(name,out found)&&!pending.SameEnvelope(found))
                    throw new InvalidDataException("Conflicting immutable revision.");
            }
            var coverage=journal.UsesSnapshots()?new ReminderSnapshotV2.Coverage(inventory.Values):null;
            foreach(var record in journal.Records())
            {
                ReminderSyncEnvelope expected=new ReminderSyncEnvelope { Collection=record.Collection,
                    RecordId=record.RecordId,DeviceId=record.DeviceId,Counter=record.Counter,
                    SchemaVersion=record.SchemaVersion,Payload=record.Payload };
                string name=expected.ObjectName();
                ReminderSyncEnvelope found;
                if(pendingNames.Contains(name)&&!inventory.TryGetValue(name,out found)) continue;
                bool missing=coverage!=null&&!inventory.ContainsKey(name);
                bool covered=missing&&coverage.Replaces(expected,false,false);
                // The new proof can only explain a previously accepted terminal
                // journal revision. Do not use it for queued work or an open
                // decision affecting this occurrence or its underlying series.
                if(!covered&&missing&&expected.Collection=="reminder_occurrences"&&
                    !pendingSubjects.Contains(expected.RecordId)&&coverage.Replaces(expected,false,true))
                {
                    var slot=ReminderSlotAction.Decode(expected);
                    covered=slot!=null&&!pendingSubjects.Contains(slot.Series)&&
                        journal.FindConflict(expected.RecordId)==null&&journal.FindSeriesConflict(expected.RecordId)==null&&
                        journal.FindConflict(slot.Series)==null&&journal.FindSeriesConflict(slot.Series)==null;
                }
                if(covered)
                {
                    // A newer revision of this very slot still needs its base
                    // for the merge below. Only retire an absent, covered slot.
                    if(queued!=null && expected.Collection=="reminder_occurrences" &&
                        coverage.Retired(expected)) journal.ForgetCoveredSlot(expected.RecordId);
                    continue;
                }
                if(!inventory.TryGetValue(name,out found)||!expected.SameEnvelope(found))
                    throw new ReminderCloudHistoryException();
            }
        }

        private static bool HasLocalOccurrenceData(ReminderDocument document,string seriesId)
        {
            foreach(ReminderItem row in document.Reminders)
            {
                if(row.ParentId==seriesId) return true;
                if(row.Id==seriesId&&ReminderStore.HasRecordedOccurrence(row,DateTime.Now)) return true;
                if(row.Id==seriesId&&row.ExcludedSlots!=null&&row.ExcludedSlots.Length!=0) return true;
                if(row.Id==seriesId&&ReminderSyncSeries.IsLocalOnly(row)) return true;
            }
            return false;
        }

        private static bool HasUnfinishedOccurrence(ReminderDocument document,string seriesId)
        {
            foreach(ReminderItem row in document.Reminders)
                if(row.ParentId==seriesId&&!ReminderStore.IsTaskClosed(row)) return true;
            return false;
        }

        private static bool HasUnconfirmedSlot(ReminderDocument document,ReminderSqlSyncJournal journal,
            ReminderSyncEnvelope deletion,IList<ReminderSyncEnvelope> pending)
        {
            foreach(var change in pending)
            {
                if(change.Collection!="reminder_occurrences"||change.Payload==null) continue;
                var slot=ReminderSlotAction.Decode(change);
                if(slot==null||slot.Series==deletion.RecordId) return true;
            }
            var parent=document.Reminders.Find(r=>r.Id==deletion.RecordId);
            if(parent==null||parent.SyncLocalOnly) return true;
            foreach(var row in document.Reminders)
            {
                if((row!=parent&&row.ParentId!=parent.Id)||row.Repeat!="once"||ReminderStore.IsTaskClosed(row)) continue;
                DateTime original;
                if(!ReminderStore.TryParse(row.OriginalDueLocal??row.SyncAnchorLocal??row.DueLocal,out original)) return true;
                var action=ReminderSlotAction.Project(row,parent,original);
                if(action==null) continue;
                var accepted=journal.Current("reminder_occurrences",action.Id);
                if(accepted==null||accepted.Counter>=deletion.Counter||journal.FindConflict(action.Id)!=null||
                    !ReminderSlotAction.Same(action,ReminderSlotAction.Decode(accepted))) return true;
            }
            return false;
        }

        private static bool MergeRemoteSeries(ReminderDocument document,ReminderSyncEnvelope entry,
            ReminderSyncApplyResult result,bool reviewed=false,bool safeReplan=false)
        {
            int root=-1;
            for(int i=0;i<document.Reminders.Count;i++)
                if(document.Reminders[i].Id==entry.RecordId) { root=i; break; }
            if(entry.Payload==null)
            {
                if(root<0)
                {
                    if(HasLocalOccurrenceData(document,entry.RecordId))
                        throw new ReminderSyncConflictException("delete","Remote deletion conflicts with local occurrence history.");
                    return false;
                }
                if(!String.IsNullOrEmpty(document.Reminders[root].ParentId))
                    throw new ReminderSyncConflictException("occurrence","Remote deletion conflicts with a local occurrence.");
                if(!reviewed&&HasLocalOccurrenceData(document,entry.RecordId))
                    throw new ReminderSyncConflictException("delete","Remote deletion conflicts with local occurrence actions.");
                for(int i=document.Reminders.Count-1;i>=0;i--)
                {
                    ReminderItem row=document.Reminders[i];
                    if(row.Id==entry.RecordId||row.ParentId==entry.RecordId) document.Reminders.RemoveAt(i);
                }
                result.Deleted++;
                return true;
            }
            ReminderSyncSeries series=ReminderSyncPayload.DecodeSeries(entry);
            ReminderItem candidate=series.ToLocalCandidate();
            if(root<0)
            {
                document.Reminders.Add(candidate);
                result.Added++;
                return true;
            }
            ReminderItem existing=document.Reminders[root];
            if(!String.IsNullOrEmpty(existing.ParentId))
                throw new ReminderSyncConflictException("occurrence","Remote series conflicts with a local occurrence.");
            bool sameSchedule=SameWireSchedule(existing,candidate);
            if(!sameSchedule&&(!safeReplan&&(ReminderStore.HasRecordedOccurrence(existing,DateTime.Now)||
                ReminderSyncSeries.IsLocalOnly(existing))||
                (existing.ExcludedSlots!=null&&existing.ExcludedSlots.Length!=0)))
                throw new ReminderSyncConflictException("schedule","Remote schedule change conflicts with local occurrence actions.");
            // Closed history is not part of the series state and must survive a
            // schedule change. Only an unfinished occurrence makes the change
            // ambiguous, because its pending action belongs to the old schedule.
            if(!sameSchedule&&HasUnfinishedOccurrence(document,entry.RecordId))
                throw new ReminderSyncConflictException("occurrence","Remote schedule change conflicts with an unfinished local occurrence.");
            ReminderItem merged;
            if(sameSchedule)
            {
                merged=existing.Copy();
                merged.Title=candidate.Title; merged.Favorite=candidate.Favorite;
                merged.InboxRank=candidate.InboxRank;
                merged.ExplicitlyActive=ReminderStore.IsInbox(candidate)?true:candidate.Active;
                merged.SyncAnchorLocal=existing.SyncAnchorLocal??existing.DueLocal;
                bool consumed=existing.Repeat=="once"&&(existing.OnceDeliveryConsumed==true||ReminderStore.IsTaskClosed(existing));
                merged.Active=candidate.Active&&!consumed;
                if(!candidate.Active) merged.PendingAlert=false;
            }
            else
            {
                merged=candidate;
                // Keep every child occurrence, including completed and skipped
                // history. Only the series row adopts the remote schedule.
            }
            if(merged.SameState(existing)) return false;
            document.Reminders[root]=merged;
            if(existing.ScheduleEpoch!=merged.ScheduleEpoch)
                document.Reminders.RemoveAll(row=>row.ParentId==merged.Id&&row.ScheduleEpoch!=merged.ScheduleEpoch);
            if(!ReminderStore.IsInbox(merged)&&!ReminderStore.IsInbox(existing))
                ReminderStore.ApplySeriesIntent(document,existing,merged,DateTime.Now);
            result.Updated++;
            return true;
        }

        private static bool SameWireSchedule(ReminderItem left,ReminderItem right)
        {
            if(left.ScheduleEpoch!=right.ScheduleEpoch||ReminderStore.IsInbox(left)!=ReminderStore.IsInbox(right)) return false;
            if(ReminderStore.IsInbox(left)) return true;
            if(left.Repeat!=right.Repeat) return false;
            string leftAnchor=left.SyncAnchorLocal??left.DueLocal;
            // Both sides keep the wire lower bound separately from a normalized delivery cursor.
            if(leftAnchor!=(right.SyncAnchorLocal??right.DueLocal)) return false;
            if(left.RepeatDay!=right.RepeatDay||left.RepeatMonth!=right.RepeatMonth||
                left.RepeatWeekdays!=right.RepeatWeekdays) return false;
            if(ReminderStore.HourlyInterval(left)!=ReminderStore.HourlyInterval(right)) return false;
            return left.QuietHoursEnabled==right.QuietHoursEnabled&&
                left.QuietStartHour==right.QuietStartHour&&left.QuietEndHour==right.QuietEndHour;
        }

        public void Save(ReminderDocument document)
        {
            lock(gate)
            {
                if(snapshot==null) throw new InvalidOperationException("Load a valid reminder database before saving.");
                using(var db=new ReminderSqlConnection(path,2))
                {
                    db.Exec("PRAGMA synchronous=FULL; BEGIN IMMEDIATE;");
                    int actualVersion; string actualBoundary;
                    long actualRevision=Metadata(db,out actualVersion,out actualBoundary);
                    if(actualRevision!=revision||actualVersion!=version||actualBoundary!=boundary||
                        (document.StoreRevision.HasValue&&document.StoreRevision.Value!=actualRevision))
                        throw new IOException("Reminder database changed. Reload required.");
                    var journal=SyncTablesExist(db)?new ReminderSqlSyncJournal(db):null;
                    if(actualVersion==2) document.Version=2;
                    PromoteDocument(document);
                    var next=Capture(document,snapshot);
                    bool inboxChanged=false;
                    foreach(var pair in snapshot)
                    {
                        Entry changed;
                        if(!next.TryGetValue(pair.Key,out changed))
                        { if(ReminderStore.IsInbox(pair.Value.Item)) inboxChanged=true; }
                        else if((ReminderStore.IsInbox(pair.Value.Item)||ReminderStore.IsInbox(changed.Item)||
                            pair.Value.Item.ScheduleEpoch!=changed.Item.ScheduleEpoch)&&!pair.Value.Item.SameState(changed.Item)) inboxChanged=true;
                    }
                    foreach(var pair in next)
                    {
                        Entry prior;
                        if(!snapshot.TryGetValue(pair.Key,out prior)&&ReminderStore.IsInbox(pair.Value.Item)) inboxChanged=true;
                    }
                    if(inboxChanged&&!CanEditInbox(db)) throw new InvalidOperationException("Inbox changes not permitted before verified activation.");
                    if(GateValue(db,"inbox.ready")=="true")
                    {
                        V2Set(db,"inbox.ready","false");
                        V2Set(db,"inbox.withdraw","true");
                    }
                    // Recovery can need the old on-disk payload. Both writes
                    // are part of the same transaction and roll back together.
                    if(journal!=null&&journal.HasHistory()) JournalLocalChanges(db,journal,snapshot,next);
                    WriteChanges(db,snapshot,next);
                    long newRevision=checked(revision+1);
                    using(var write=db.Prepare("UPDATE metadata SET revision=?1,document_version=?2,history_started=?3 WHERE id=1"))
                    {
                        write.Bind(1,newRevision); write.Bind(2,document.Version); write.Bind(3,document.HistoryStartedLocal); write.Run();
                    }
                    db.Exec("COMMIT;");
                    snapshot=next; revision=newRevision; version=document.Version; boundary=document.HistoryStartedLocal;
                    document.MarkPersisted(newRevision);
                }
            }
        }
    }

    // Explicit profile transition protocol. Kept disconnected from ReminderStore
    // until backup/restore supports the SQLite source of truth.
    internal sealed class ReminderProfileTransition
    {
        private readonly string jsonPath, databasePath, markerPath, lockPath;
        internal ReminderProfileTransition(string folder)
        {
            folder=Path.GetFullPath(folder);
            jsonPath=Path.Combine(folder,"reminders.json");
            databasePath=Path.Combine(folder,"reminders.sqlite");
            markerPath=Path.Combine(folder,"reminders.sqlite.active");
            lockPath=Path.Combine(folder,"reminders.sqlite.migration.lock");
        }
        private static string Fingerprint(Stream stream)
        {
            stream.Position=0;
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(stream));
        }
        private static bool SameDocument(ReminderDocument a,ReminderDocument b)
        {
            if(a==null||b==null||a.Version!=b.Version||a.HistoryStartedLocal!=b.HistoryStartedLocal||
                a.Reminders.Count!=b.Reminders.Count) return false;
            for(int i=0;i<a.Reminders.Count;i++) if(!a.Reminders[i].SameState(b.Reminders[i])) return false;
            return true;
        }
        private FileStream Lock()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath));
            return new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        private FileStream OpenSource()
        {
            try { return new FileStream(jsonPath,FileMode.Open,FileAccess.Read,FileShare.Read); }
            catch(FileNotFoundException) { return null; }
        }
        private static string SourceToken(FileStream source)
        {
            return source==null?"absent":"sha256:"+Fingerprint(source);
        }
        private ReminderDocument ReadSource(FileStream source)
        {
            // Never migrate an empty profile while a known fallback exists.
            if(source==null)
            {
                if(File.Exists(jsonPath+".bak")||File.Exists(jsonPath+".tmp"))
                    throw new InvalidDataException("Original JSON missing but recovery files exist.");
                return new ReminderDocument();
            }
            source.Position=0;
            var document=(ReminderDocument)new DataContractJsonSerializer(typeof(ReminderDocument)).ReadObject(source);
            if(document==null||document.Reminders==null||(document.Version!=1&&document.Version!=2)||!ReminderStore.ValidHistoryBoundary(document))
                throw new InvalidDataException("Invalid migration source.");
            var ids=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in document.Reminders)
                if(!ReminderStore.IsValid(item)||!ids.Add(item.Id))
                    throw new InvalidDataException("Invalid or duplicate migration row.");
            return document;
        }
        private void PublishMarker(string token)
        {
            string temp=markerPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                byte[] bytes=Encoding.UTF8.GetBytes("AppShelf reminder SQLite profile v1\n"+token+"\n");
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { output.Write(bytes,0,bytes.Length); output.Flush(true); }
                File.Move(temp,markerPath);
            }
            finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        private string ReadMarker()
        {
            using(var input=new FileStream(markerPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if(input.Length>256||input.Length==0) throw new InvalidDataException("Invalid SQLite profile marker.");
                using(var reader=new StreamReader(input,Encoding.UTF8,false))
                {
                    string version=reader.ReadLine(), token=reader.ReadLine();
                    if(version!="AppShelf reminder SQLite profile v1"||String.IsNullOrEmpty(token)||
                        (token!="absent"&&!token.StartsWith("sha256:",StringComparison.Ordinal))||reader.ReadLine()!=null)
                        throw new InvalidDataException("Invalid SQLite profile marker.");
                    return token;
                }
            }
        }
        private SqliteReminderStore OpenVerified(out ReminderDocument document)
        {
            var store=new SqliteReminderStore(databasePath);
            string warning; bool safe;
            document=store.Load(out warning,out safe);
            if(!safe) throw new InvalidDataException(warning);
            return store;
        }
        // Source and destination are preserved on all failures. A DB left after
        // interruption before marker publication may be adopted only if it
        // still has initial revision and is exactly equal to the current JSON.
        internal SqliteReminderStore Activate(out ReminderDocument document)
        {
            using(Lock())
            using(var source=OpenSource())
            {
                string token=SourceToken(source);
                if(File.Exists(markerPath))
                {
                    if(ReadMarker()!=token) throw new InvalidDataException("Legacy JSON changed after SQLite activation. Manual reconciliation required.");
                    return OpenVerified(out document);
                }
                ReminderDocument original=ReadSource(source);
                if(!File.Exists(databasePath)) SqliteReminderStore.Create(databasePath,original);
                var store=OpenVerified(out document);
                if(!store.IsInitialRevision||!SameDocument(original,document))
                    throw new InvalidDataException("Unmarked SQLite database differs from JSON. Both sources preserved.");
                PublishMarker(token);
                return store;
            }
        }
        internal bool IsActivated { get { return File.Exists(markerPath); } }
        // Keep the legacy JSON read-locked while checking its fingerprint and
        // executing a database operation. A legacy EXE is not changed by this
        // protocol; the normal per-user application mutex is still required.
        internal T WithActiveProfile<T>(Func<T> action)
        {
            using(Lock())
            using(var source=OpenSource())
            {
                if(!File.Exists(markerPath)||ReadMarker()!=SourceToken(source))
                    throw new InvalidDataException("Legacy JSON changed or activation marker is missing. Manual reconciliation required.");
                if(!File.Exists(databasePath)) throw new FileNotFoundException("Active reminder database missing.",databasePath);
                return action();
            }
        }
        // Only an explicitly selected, validated portable archive may repair
        // a missing or physically corrupt activated database. A lock, access
        // error, unknown schema, sidecar or legacy conflict is NOT corruption.
        private void ValidateRecoveryMarker(FileStream source)
        {
            if(!File.Exists(markerPath)||ReadMarker()!=SourceToken(source))
                throw new InvalidDataException("Recovery requires a valid activation marker and unchanged legacy JSON.");
            foreach(string suffix in new[]{"-journal","-wal","-shm"})
                if(File.Exists(databasePath+suffix)) throw new IOException("Unresolved SQLite sidecar ("+suffix+"); preserve database and sidecars for manual recovery.");
        }
        private bool NeedsRecovery()
        {
            if(!File.Exists(databasePath)) return true;
            try
            {
                long revision;
                new SqliteReminderStore(databasePath).ReadSnapshot(out revision);
                return false;
            }
            catch(ReminderSqlException error)
            {
                if(!error.IsPhysicalCorruption) throw;
                return true;
            }
        }
        internal bool CanRecover()
        {
            using(Lock())
            using(var source=OpenSource())
            {
                ValidateRecoveryMarker(source);
                return NeedsRecovery();
            }
        }
        internal void Recover(ReminderDocument document,string safetyDirectory)
        {
            using(Lock())
            using(var source=OpenSource())
            {
                ValidateRecoveryMarker(source);
                if(!NeedsRecovery()) throw new InvalidOperationException("Database is readable; use normal restore.");
                Directory.CreateDirectory(safetyDirectory);
                string candidate=databasePath+".repair-"+Guid.NewGuid().ToString("N")+".tmp";
                string retained=databasePath+".damaged-"+Guid.NewGuid().ToString("N");
                try
                {
                    // A repaired DB gets a fresh high revision instead of
                    // restarting at 1. Old live writers must not be reused.
                    SqliteReminderStore.Create(candidate,document,DateTime.UtcNow.Ticks);
                    File.Copy(markerPath,Path.Combine(safetyDirectory,"reminders.sqlite.active"),false);
                    if(File.Exists(databasePath))
                    {
                        using(var input=new FileStream(databasePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                        using(var output=new FileStream(Path.Combine(safetyDirectory,"reminders.sqlite.damaged"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        { input.CopyTo(output); output.Flush(true); }
                        // Replacement is on the same volume. Retain the
                        // damaged original locally as well as in safetyDirectory.
                        File.Replace(candidate,databasePath,retained,true);
                    }
                    else
                    {
                        File.WriteAllText(Path.Combine(safetyDirectory,"reminders.sqlite.missing.txt"),"Active database was missing before archive recovery.");
                        File.Move(candidate,databasePath);
                    }
                    // No fallible work after the atomic publication.
                }
                finally
                {
                    try { if(File.Exists(candidate)) File.Delete(candidate); } catch(Exception e) { ConfigStore.Log(e); }
                }
            }
        }
        internal string DatabasePath { get { return databasePath; } }
    }

    // Application-facing backend, used by the actual facade and backup
    // integration tests. No fallback to a stale JSON after activation.
    internal sealed class SqliteProfileReminderStore : IProfileReminderStore
    {
        private readonly ReminderProfileTransition transition;
        private readonly object gate=new object();
        private SqliteReminderStore writer;
        internal SqliteProfileReminderStore(string directory) { transition=new ReminderProfileTransition(directory); }

        private static void ProbeNativeSqlite()
        {
            using(var source=new ReminderSqlConnection(":memory:",6))
            using(var target=new ReminderSqlConnection(":memory:",6))
            {
                source.Exec("CREATE TABLE probe(value INTEGER); INSERT INTO probe VALUES(1);");
                source.CopyTo(target);
                using(var check=target.Prepare("SELECT value FROM probe"))
                    if(!check.Next()||check.Number(0)!=1||check.Next())
                        throw new InvalidDataException("System SQLite probe failed.");
            }
        }
        internal static IReminderStore ForStartup(string directory)
        {
            return ForStartup(directory,ProbeNativeSqlite);
        }
        internal static IReminderStore ForStartup(string directory,Action probe)
        {
            var backend=new SqliteProfileReminderStore(directory);
            try { probe(); return backend; }
            catch(Exception error)
            {
                if(!(error is DllNotFoundException)&&!(error is EntryPointNotFoundException)&&!(error is BadImageFormatException))
                    throw;
                ConfigStore.Log(error);
                // An unsupported system may continue using a legacy JSON-only
                // profile, but never fall back if any SQLite artifact exists.
                try
                {
                    foreach(string artifact in Directory.EnumerateFileSystemEntries(directory,"reminders.sqlite*"))
                        return backend;
                }
                catch(DirectoryNotFoundException) { }
                catch(Exception inspectionError) { ConfigStore.Log(inspectionError); return backend; }
                return new JsonReminderStore(Path.Combine(directory,"reminders.json"));
            }
        }
        private static ReminderDocument Failed(Exception e,out string warning,out bool safeToSave)
        {
            ConfigStore.Log(e); safeToSave=false;
            warning=UiLanguage.T("Хранилище напоминаний недоступно. Запись запрещена. ","Reminder storage is unavailable. Saving is disabled. ")+e.Message;
            return new ReminderDocument();
        }
        public ReminderDocument Load(out string warning,out bool safeToSave)
        {
            lock(gate)
            {
                writer=null;
                try
                {
                    ReminderDocument document;
                    writer=transition.Activate(out document);
                    warning=null; safeToSave=true; return document;
                }
                catch(Exception e) { return Failed(e,out warning,out safeToSave); }
            }
        }
        public ReminderDocument ReadPersisted(out string warning,out bool safeToSave)
        {
            lock(gate)
            {
                try
                {
                    var document=transition.WithActiveProfile(delegate {
                        long rev; return new SqliteReminderStore(transition.DatabasePath).ReadSnapshot(out rev);
                    });
                    warning=null; safeToSave=true; return document;
                }
                catch(Exception e) { return Failed(e,out warning,out safeToSave); }
            }
        }
        // Keep a short local UI transaction coherent with cloud merge/receipt
        // operations, but never hold this gate across network I/O or a dialog.
        // Individual operations still verify the activated profile and revision.
        internal T WithLocalMutation<T>(Func<T> action)
        {
            lock(gate) return action();
        }
        internal T WithSyncWriter<T>(Func<SqliteReminderStore,T> action)
        {
            lock(gate)
            {
                if(writer==null) throw new InvalidOperationException("Load a valid reminder profile before synchronization.");
                return transition.WithActiveProfile(delegate { return action(writer); });
            }
        }
        public string Signature()
        {
            lock(gate) return transition.WithActiveProfile(delegate {
                return "sqlite-v1:"+new SqliteReminderStore(transition.DatabasePath).ReadRevision().ToString(CultureInfo.InvariantCulture);
            });
        }
        public void Save(ReminderDocument document)
        {
            lock(gate)
            {
                if(writer==null) throw new InvalidOperationException("Load a valid reminder profile before saving.");
                transition.WithActiveProfile(delegate { writer.Save(document); return true; });
            }
        }
        public void CreateSnapshot(string destination)
        {
            lock(gate) transition.WithActiveProfile(delegate {
                return new SqliteReminderStore(transition.DatabasePath).CreateSnapshot(destination);
            });
        }
        public void RestoreSnapshot(string filename)
        {
            lock(gate)
            {
                if(writer==null) throw new InvalidOperationException("Load a valid reminder profile before restoring.");
                // Only used for the atomic rollback of a failed profile import.
                transition.WithActiveProfile(delegate { writer.RestoreSnapshot(filename,true); return true; });
            }
        }
        public bool CanRecover()
        {
            lock(gate) return writer==null&&transition.CanRecover();
        }
        public void Recover(ReminderDocument document,string safetyDirectory)
        {
            lock(gate)
            {
                if(writer!=null) throw new InvalidOperationException("Restart AppShelf before database repair.");
                transition.Recover(document,safetyDirectory);
                // Remain write-disabled until a normal restart loads repaired rows.
            }
        }
    }
}
