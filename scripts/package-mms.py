from hashlib import sha256
from pathlib import Path
import re
import struct
import subprocess
from zipfile import ZipFile, ZIP_DEFLATED
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
project = ET.parse(root / "opc-server/ModbusOpcServer.csproj")
version, = [node.text for node in project.findall("./PropertyGroup/Version")
            if "BridgeMms" in node.get("Condition", "")]
assert re.fullmatch(r"\d+\.\d+\.\d+", version)
name = f"industrial-opc-bridge-{version}-mms"
out = root / "target/release"
out.mkdir(parents=True, exist_ok=True)
source = out / f"{name}-source.zip"
binary = out / f"{name}-x86.zip"
built = root / "target/bridge"
for filename in ("ModbusOpcServer.exe", "iec61850.dll"):
    image = (built / filename).read_bytes()
    pe_offset, = struct.unpack_from("<I", image, 0x3C)
    assert image[pe_offset:pe_offset + 6] == b"PE\0\0\x4c\x01", filename
assert b"iec61850.dll" in (built / "ModbusOpcServer.exe").read_bytes()
subprocess.run(["git", "archive", "--format=zip", f"--output={source}", "HEAD"], cwd=root, check=True)
with ZipFile(source) as archive:
    assert archive.testzip() is None
    required = {"COPYING", "LICENSE", "build-mms.cmd",
                "third-party/libiec61850-1.6.1/src/CMakeLists.txt",
                "third-party/asn1c-COPYING.txt"}
    assert required.issubset(archive.namelist())
    assert not any(member.lower().endswith((".dll", ".exe", ".pfx", ".lib")) for member in archive.namelist())
with ZipFile(binary, "w", ZIP_DEFLATED) as archive:
    for path in sorted(built.iterdir()):
        if path.is_file() and path.suffix.lower() in {".dll", ".exe", ".config"}:
            archive.write(path, path.name)
    for filename in ("COPYING", "LICENSE", "README-MMS.md", "THIRD-PARTY-NOTICES.txt"):
        archive.write(root / filename, filename)
    archive.write(source, source.name)
    archive.write(root / "opc-server/Install-BridgeService.ps1", "Install-BridgeService.ps1")
    demo = "examples/modbus-simulator-demo.xml"
    archive.write(root / demo, demo)
with ZipFile(binary) as archive:
    assert archive.testzip() is None
    assert archive.read(source.name) == source.read_bytes()
notices = out / "THIRD-PARTY-NOTICES.txt"
notices.write_bytes((root / notices.name).read_bytes())
files = (binary, source, notices)
(out / "SHA256SUMS.txt").write_text(
    "".join(f"{sha256(file.read_bytes()).hexdigest()}  {file.name}\n" for file in files),
    encoding="ascii",
)