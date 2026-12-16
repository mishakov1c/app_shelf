"""Test-only rebuild of unchanged upstream algorithm sources with current crypto."""
from pathlib import Path
import xml.etree.ElementTree as ET

web = Path("upstream-webpush/src/Lib.Net.Http.WebPush/Lib.Net.Http.WebPush.csproj")
ece = Path("upstream-ece/src/Lib.Net.Http.EncryptedContentEncoding/Lib.Net.Http.EncryptedContentEncoding.csproj")
probe = Path("tools/WebPushSpike/WebPushSpike.csproj")
for file in (web, ece, probe):
    tree = ET.parse(file)
    root = tree.getroot()
    if file != probe:
        assert root.findtext(".//PackageLicenseExpression") == "MIT"
        root.find(".//TargetFrameworks").text = "net48"
        root.find(".//SignAssembly").text = "false"
        root.find(".//GeneratePackageOnBuild").text = "false"
    for group in root.findall("ItemGroup"):
        for item in list(group.findall("PackageReference")):
            include = item.attrib["Include"]
            if include == "Portable.BouncyCastle":
                item.set("Include", "BouncyCastle.Cryptography")
                item.set("Version", "[2.7.0]")
            elif include in ("Lib.Net.Http.WebPush", "Lib.Net.Http.EncryptedContentEncoding"):
                group.remove(item)
            elif include == "System.Buffers":
                item.set("Version", "[4.4.0]")
    # WebPush's original legacy condition does not name net48; declare its
    # crypto and ECE dependencies explicitly instead of broadening conditions.
    import os
    group = ET.SubElement(root, "ItemGroup")
    if file != probe:
        ET.SubElement(group, "Reference", Include="System.Net.Http")
    if file == web:
        ET.SubElement(group, "PackageReference", Include="BouncyCastle.Cryptography", Version="[2.7.0]")
        ET.SubElement(group, "ProjectReference", Include=os.path.relpath(ece, web.parent))
    if file == probe:
        ET.SubElement(group, "ProjectReference", Include=os.path.relpath(web, probe.parent))
    tree.write(file, encoding="utf-8", xml_declaration=True)

# ntfy UnifiedPush does not need a VAPID identity for this fixture. Keep
# upstream VAPID unchanged when supplied; encryption code is untouched.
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
fixture = probe.with_name("Probe.cs")
body = fixture.read_text()
body = body.replace('request.Headers.Authorization == null || request.Headers.Authorization.Scheme != "vapid"',
                    'request.Headers.Authorization != null')
body = body.replace('        using (var vapid = new VapidAuthentication(vapidPublic, vapidPrivate) { Subject = "mailto:fixture@example.invalid" })\n', "")
body = body.replace("AutoRetryAfter = false, DefaultAuthentication = vapid", "AutoRetryAfter = false")
assert "DefaultAuthentication = vapid" not in body and "request.Headers.Authorization != null" in body
fixture.write_text(body)
