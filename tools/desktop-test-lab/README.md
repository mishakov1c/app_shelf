# Windows desktop lab experiment

This is a capability probe, not AppShelf product acceptance. It runs exclusively on ephemeral GitHub-hosted Windows runners (hard environment guard), with synthetic data and a dedicated window. No production app profile, credentials, existing clipboard contents or raw desktop screenshots are collected.

The report distinguishes actual WPF creation, native clipboard notification and owned Unicode roundtrip, synthetic privacy formats, real UI Automation invocation, RegisterHotKey and actual WM_HOTKEY delivery, offscreen WPF rendering and verified on-screen capture. A PASS for offscreen rendering does not imply actual desktop visibility. The screen sample is saved only when every pixel matches the synthetic marker. The hotkey is injected only when the synthetic window owns the foreground.

PASS means the tested capability worked. BLOCKED means it was unavailable or could not be demonstrated; FAIL is an observed mismatch. The workflow exits successfully for an ordinary capability matrix even if capabilities are BLOCKED/FAIL. Inspect results.json and step summary; a green Actions job alone is not product acceptance.

A push to the experiment branch triggers the first run. Manual dispatch is available after the workflow exists on the default branch. No release, publishing or core changes are made. Next: use only demonstrated capabilities for actual ClipboardPlugin integration tests, separately test formats, marker policy, retries, limits and stop/restart with generated data.
