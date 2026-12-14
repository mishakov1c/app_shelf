// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppShelf.Workouts
{
    // A validated, immutable view. Dates never choose a winner. Every mutation returns
    // a replacement graph; a failed pull cannot half-apply a remote history.
    internal sealed class SyncGraph
    {
        internal readonly string Space;
        private readonly Dictionary<string,CloudNode> nodes = new Dictionary<string,CloudNode>(StringComparer.Ordinal);
        private readonly Dictionary<string,List<CloudNode>> tips = new Dictionary<string,List<CloudNode>>(StringComparer.Ordinal);
        private readonly List<CloudNode> ordered = new List<CloudNode>();
        internal IEnumerable<CloudNode> Nodes { get { return ordered.AsReadOnly(); } }
        internal IEnumerable<CloudNode> Pending { get { return ordered.Where(n => !n.Confirmed); } }
        internal IEnumerable<string> Conflicts { get { return tips.Keys.Where(Conflict).OrderBy(x => x, StringComparer.Ordinal); } }

        internal SyncGraph(string space, IEnumerable<CloudNode> entries)
        {
            if (!SyncWire.IsUuid(space)) throw new InvalidDataException();
            Space = space;
            int bytes = 0;
            foreach (CloudNode node in entries)
            {
                if (node.Event.SpaceId != space) throw new InvalidDataException();
                string id = node.Event.Id;
                CloudNode old;
                if (nodes.TryGetValue(id, out old))
                {
                    if (old.Identity != node.Identity) throw new InvalidDataException();
                    if (node.Confirmed) nodes[id] = node;
                    continue;
                }
                bytes += node.Size;
                if (nodes.Count >= SyncWire.MaxEvents || bytes > SyncWire.MaxInventory) throw new InvalidDataException();
                nodes.Add(id, node);
            }

            // Iterative topological order also guarantees parents are published first.
            Dictionary<string,List<string>> children = new Dictionary<string,List<string>>(StringComparer.Ordinal);
            Dictionary<string,int> degrees = new Dictionary<string,int>(StringComparer.Ordinal);
            Queue<string> queue = new Queue<string>();
            foreach (CloudNode node in nodes.Values)
            {
                SyncEvent e = node.Event;
                foreach (string id in e.Parents)
                {
                    CloudNode parent;
                    if (!nodes.TryGetValue(id, out parent) || parent.Event.WorkoutId != e.WorkoutId ||
                        (node.Confirmed && !parent.Confirmed)) throw new InvalidDataException();
                    if (!children.ContainsKey(id)) children[id] = new List<string>();
                    children[id].Add(e.Id);
                }
                degrees[e.Id] = e.Parents.Length;
                if (e.Parents.Length == 0) queue.Enqueue(e.Id);
            }
            while (queue.Count > 0)
            {
                string id = queue.Dequeue();
                CloudNode node = nodes[id];
                ordered.Add(node);
                if (children.ContainsKey(id))
                {
                    foreach (string child in children[id])
                        if (--degrees[child] == 0) queue.Enqueue(child);
                    continue;
                }
                string key = node.Event.WorkoutId;
                if (!tips.ContainsKey(key)) tips[key] = new List<CloudNode>();
                tips[key].Add(node);
                if (tips[key].Count > SyncWire.MaxHeads) throw new InvalidDataException();
            }
            if (ordered.Count != nodes.Count) throw new InvalidDataException();
            foreach (var list in tips.Values) list.Sort((a,b) => String.CompareOrdinal(a.Event.Id, b.Event.Id));
        }

        internal CloudNode Find(string eventId)
        {
            CloudNode value;
            return nodes.TryGetValue(eventId, out value) ? value : null;
        }

        internal IList<CloudNode> Heads(string workoutId)
        {
            List<CloudNode> heads;
            return tips.TryGetValue(workoutId, out heads) ? (IList<CloudNode>)heads.AsReadOnly() : new CloudNode[0];
        }

        internal bool Conflict(string workoutId)
        {
            List<CloudNode> heads;
            return tips.TryGetValue(workoutId, out heads) && heads.Any(x => x.Payload != heads[0].Payload);
        }

        internal SyncGraph Record(string workoutId, Workout value)
        {
            if (Conflict(workoutId)) throw new InvalidOperationException("Resolve the workout first.");
            IList<CloudNode> heads = Heads(workoutId);
            // Never fabricate a root tombstone for a purely local, unpublished entry.
            if (heads.Count == 0 && value == null) return this;
            var next = CloudNode.Next(Space, workoutId, value, heads);
            return new SyncGraph(Space, ordered.Concat(new [] { next }));
        }

        internal SyncGraph Resolve(string workoutId, string chosenEventId)
        {
            IList<CloudNode> heads = Heads(workoutId);
            if (!Conflict(workoutId)) throw new InvalidOperationException();
            CloudNode selected = heads.Single(x => x.Event.Id == chosenEventId);
            var next = CloudNode.Next(Space, workoutId, selected.Event.Workout, heads);
            return new SyncGraph(Space, ordered.Concat(new [] { next }));
        }

        internal SyncGraph Merge(Journal local, SyncGraph remote)
        {
            if (remote.Space != Space || remote.Pending.Any()) throw new InvalidDataException();
            foreach (CloudNode known in ordered)
                if (known.Confirmed && remote.Find(known.Event.Id) == null)
                    throw new InvalidDataException("Incomplete immutable history.");
            SyncGraph combined = new SyncGraph(Space, ordered.Concat(remote.Nodes));
            List<CloudNode> additions = new List<CloudNode>();
            foreach (Workout item in local.Workouts)
            {
                // On first contact two local histories are independent. Identical current
                // payloads already represented remotely need no second event. On subsequent
                // passes an external/local edit can only descend from previously seen tips.
                IList<CloudNode> before = Heads(item.Id);
                string payload = SyncWire.Payload(item);
                if (Conflict(item.Id))
                {
                    // A legacy editor may have changed a local conflict outside this
                    // client. Preserve that new variant rather than guessing a parent.
                    if (!combined.Nodes.Any(n => n.Event.WorkoutId == item.Id && n.Payload == payload))
                        additions.Add(CloudNode.Next(Space,item.Id,item,new CloudNode[0]));
                    continue;
                }
                if (before.Count > 0 && before[0].Payload == payload) continue;
                if (combined.Heads(item.Id).Any(x => x.Payload == payload)) continue;
                additions.Add(CloudNode.Next(Space, item.Id, item, before));
            }
            // Never infer any tombstone from absence in a local or remote snapshot.
            return additions.Count == 0 ? combined : new SyncGraph(Space, combined.Nodes.Concat(additions));
        }

        internal Journal Project(Journal current)
        {
            Journal next = current.Fork();
            Dictionary<string,Workout> local = current.Workouts.ToDictionary(x => x.Id, StringComparer.Ordinal);
            foreach (var pair in tips.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                Workout visible;
                local.TryGetValue(pair.Key, out visible);
                Workout selected = pair.Value[0].Event.Workout;
                // Until a decision keep the local view, including an absent record.
                // A fresh device must not show a random winner from two remote edits.
                if (Conflict(pair.Key)) continue;
                if (visible != null)
                {
                    if (selected != null && SyncWire.Payload(visible) == pair.Value[0].Payload) continue;
                    next.Workouts.Remove(visible);
                }
                if (selected == null) continue;
                foreach (Entry entry in selected.Entries) SyncWire.AddExercise(next, entry);
                next.Workouts.Add(selected);
            }
            Rules.Validate(next);
            if (Wire.Encode(next).Length > Storage.Limit) throw new Problem(Fault.Large);
            return next;
        }
    }
}
