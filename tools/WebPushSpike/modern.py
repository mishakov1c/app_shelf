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
    if file == web:
        ET.SubElement(group, "PackageReference", Include="BouncyCastle.Cryptography", Version="[2.7.0]")
        ET.SubElement(group, "ProjectReference", Include=os.path.relpath(ece, web.parent))
    if file == probe:
        ET.SubElement(group, "ProjectReference", Include=os.path.relpath(web, probe.parent))
    tree.write(file, encoding="utf-8", xml_declaration=True)
