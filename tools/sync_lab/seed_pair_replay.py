"""CI-only preseed with the original Android-authored synthetic fixture."""
import base64
import http.client
import json
import re
import ssl
import sys
from pathlib import Path

if len(sys.argv) != 3:
    raise SystemExit("usage: seed_pair_replay.py input.json fresh-ca.pem")
fixture = json.loads(Path(sys.argv[1]).read_bytes())
if fixture.get("schema") != 1 or len(fixture.get("files", {})) != 3:
    raise SystemExit("expected the three-object synthetic fixture")
context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
context.load_verify_locations(cafile=sys.argv[2])
auth = "Basic " + base64.b64encode(b"sync-lab:synthetic-fixture-only").decode("ascii")
for name, encoded in fixture["files"].items():
    if name != "ph-space-v1.json" and not re.fullmatch(r"ph1-[0-9a-f]{64}-[1-9][0-9]*\.json", name):
        raise SystemExit("invalid synthetic leaf")
    body = base64.b64decode(encoded, validate=True)
    connection = http.client.HTTPSConnection("127.0.0.1", 8443, context=context, timeout=5)
    try:
        connection.request("PUT", "/sync-lab/" + name, body,
                           {"Authorization": auth, "If-None-Match": "*", "Content-Type": "application/json"})
        response = connection.getresponse()
        if response.status != 201:
            raise SystemExit("synthetic server was not empty")
        response.read()
    finally:
        connection.close()
print("Seeded existing Android synthetic bytes for isolated Windows live-consume contract test.")
