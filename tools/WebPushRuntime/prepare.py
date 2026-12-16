"""Prepare exact MIT upstream sources for the legacy Bouncy Castle adapter.

Inputs are dedicated CI checkout directories. No sources from the user's
profile, machine or pairing are required. The product never runs this script.
"""
from pathlib import Path
import os
import subprocess
import sys
import xml.etree.ElementTree as ET

web_root, ece_root = (Path(name).resolve(strict=True) for name in sys.argv[1:3])
for directory, sha in (
    (web_root, "5f601ff75f9de62ab2fa83206ff0ac9b9ab10d4c"),
    (ece_root, "6b98f8257e43badcd306cb989dc6913460017cfd"),
):
    assert subprocess.check_output(["git", "-C", directory, "rev-parse", "HEAD"], text=True).strip() == sha
    assert not subprocess.check_output(["git", "-C", directory, "status", "--porcelain"], text=True).strip()

web = web_root / "src/Lib.Net.Http.WebPush/Lib.Net.Http.WebPush.csproj"
ece = ece_root / "src/Lib.Net.Http.EncryptedContentEncoding/Lib.Net.Http.EncryptedContentEncoding.csproj"
for file in (web, ece):
    tree = ET.parse(file)
    root = tree.getroot()
    assert root.findtext(".//PackageLicenseExpression") == "MIT"
    root.find(".//TargetFrameworks").text = "net461"
    root.find(".//SignAssembly").text = "false"
    root.find(".//GeneratePackageOnBuild").text = "false"
    for group in root.findall("ItemGroup"):
        for item in list(group.findall("PackageReference")):
            include = item.attrib["Include"]
            if include == "Portable.BouncyCastle":
                item.set("Include", "BouncyCastle.Cryptography")
                item.set("Version", "[2.7.0]")
            elif include == "Lib.Net.Http.EncryptedContentEncoding":
                group.remove(item)
            elif include == "System.Buffers":
                item.set("Version", "[4.4.0]")
    group = ET.SubElement(root, "ItemGroup")
    ET.SubElement(group, "Reference", Include="System.Net.Http")
    if file == web:
        ET.SubElement(group, "ProjectReference", Include=os.path.relpath(ece, web.parent))
    tree.write(file, encoding="utf-8", xml_declaration=True)

# ntfy UP on the explicitly approved endpoint does not use VAPID. Keep upstream
# authentication when it is supplied, without changing request encryption.
client = web.with_name("PushServiceClient.cs")
body = client.read_text(encoding="utf-8-sig")
required = '''            if (authentication == null)
            {
                throw new InvalidOperationException("The VAPID authentication information is not available");
            }
'''
set_auth = "            pushMessageDeliveryRequest = SetAuthentication(pushMessageDeliveryRequest, subscription, authentication, authenticationScheme);"
assert body.count(required) == body.count(set_auth) == 1
client.write_text(body.replace(required, "").replace(set_auth, "            if (authentication != null)\n    " + set_auth),
                  encoding="utf-8")

# In current Bouncy Castle first Init initializes its record state. Do not
# call Reset on uninitialized GCM state. The upstream per-record Init, nonce
# derivation, ProcessBytes and DoFinal are unchanged.
cipher = ece.parent / "Internals/Aes128GcmCipher.cs"
body = cipher.read_text(encoding="utf-8-sig")
premature = "            aes128GcmCipher.Reset();\n"
assert body.count(premature) == 1 and "aes128GcmCipher.Init(forEncryption, aes128GcmParameters);" in body
cipher.write_text(body.replace(premature, ""), encoding="utf-8")
print(web)
