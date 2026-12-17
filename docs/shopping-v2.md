# Personal Lists exchange v2

Windows Lists are local by default. Users can opt in to manual exchange via an already configured Yandex Disk or WebDAV account. No prior collection template is migrated. Disabling Lists keeps its private data.

The reserved child directory is shopping-v1. Within one confirmed parent space,
immutable event files are phs2-<eventId>.json. Each has schemaVersion 2 and
spaceId, eventId, listId, itemId (null for a list), parents, and patch. IDs are
lowercase canonical UUIDs. Missing patch fields do not modify prior values.
A root provides title and place; items default to empty quantity and unbought.

Patch fields: title (1–100 UTF-16), quantity (0–40 UTF-16, items only),
purchased (items only), deleted (an explicit tombstone or restore),
place (left/right sibling ID or null), observed (required on list delete and
restore, child-event heads), after (optional placement-event dependencies of
other siblings). Parents, observed and after are unique, ordinal-sorted arrays
capped at 64/1024/64. Unknown dependencies stop a pass. The parent list's
creation roots precede child events. Topological replay uses ordinal event-ID
ties only; final-hidden anchors are absent. If both anchors survive in order,
insert before right; if reversed, after left. With one surviving anchor use
that side; with neither append. Independent fields merge; differing maximal
same-field values and unobserved edits vs. deletion remain explicit conflicts.
Deletion provisionally hides rather than resurrects concurrent changes.

The conditional PUT probe writes only shopping-create-check-v2.dat, then
verifies that a different body was refused and that the original survived.
A check failure blocks event writes. A full remote inventory, read-back of
each append, and the unchanged confirmed account/space are required. Known
objects must never disappear or mutate; incomplete upload retries retain the
same IDs. No deletion of remote objects or user credentials in fixtures.

The shared synthetic fixture covers reversed delivery, distinct-field merge,
same-item reorder, delete/child edit, explicit restore and item delete/edit.

A later automatic exchange should reuse ShoppingConnection.Capture, CreateOnlyExchange and DurableJournal accept/retry logic, without relying on the Lists window. Mail.ru remains disabled until conditional-create capability and cloud binding are verified. No shared lists are supported.
