# Synthetic fixture correction
The archived generate-fixtures.py line defining oldocc (state=completed) must use effectiveLocal=due, not None. All nine snapshot filenames and bytes are unchanged; only manifest.records.oldOccurrence.payload effectiveLocal becomes originalSlot. This preserves the existing requirement that completed occurrence has a valid effective time. No product codec relaxation.
