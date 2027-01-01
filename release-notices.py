
from collections import defaultdict
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tomllib
import urllib.request
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parent
os.chdir(ROOT)
OUT = Path("target/release")
WORK = Path("target/license-build")
TARGET = "i686-win7-windows-msvc"
MICROSOFT_LICENSE = "https://raw.githubusercontent.com/microsoft/dotnet/main/LICENSE"
S7_LICENSE = "https://raw.githubusercontent.com/S7NetPlus/s7netplus/v0.20.0/License.txt"
POLLY_LICENSE = "https://raw.githubusercontent.com/App-vNext/Polly/077cf388fc5a85a7f6cd0fdcb2b68d17a898019e/LICENSE"
RISK = re.compile(r"GPL|AGPL|EPL|MPL|Ubuntu-font|LLVM-exception|LicenseRef|не определено", re.I)
DOC = re.compile(r"^(?:licen[cs]es?|copying|copyright|notices?|third[-_ ]party[-_ ]notices?)(?:[._ -].*|$)", re.I)
issues = set()
risks = set()


def run(*command, capture=False):
    return subprocess.run(command, check=True, text=True, encoding="utf-8", errors="replace",
                          stdout=subprocess.PIPE if capture else None).stdout


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace").strip()


def download(url):
    cache = WORK / (hashlib.sha256(url.encode()).hexdigest() + ".txt")
    if not cache.exists():
        with urllib.request.urlopen(url, timeout=20) as response:
            raw = response.read()
        try:
            content = raw.decode("utf-8-sig")
        except UnicodeDecodeError:
            content = raw.decode("cp1252")
        if re.search(r"<!doctype|<html", content[:1000], re.I):
            raise ValueError(f"HTML rather than a license: {url}")
        cache.write_text(content, encoding="utf-8")
    return read(cache)


def documents(path):
    return {file.name: read(file) for file in sorted(path.iterdir())
            if file.is_file() and DOC.match(file.name) and file.stat().st_size}


def write_notices(path, title, components, introduction=""):
    lines = [title, "THIRD-PARTY NOTICES", introduction, "", "Components", "=========="]
    grouped = defaultdict(list)
    sources = {}
    for name, license, source, copyright, docs, method in sorted(components):
        lines.extend([f"{name} | {license}", f"  {method}", f"  Source: {source}"])
        if not copyright and method.startswith("Static / target"):
            lines.append("  Copyright: no explicit holder identified in the upstream license files.")
            issues.add((title, name, method, "Правообладатель в файлах лицензии не указан"))
        for line in copyright:
            lines.append(f"  {line}")
        if "MPL" in license:
            lines.append(f"  MPL-covered source for this exact version: {source.split(' | ')[0]}/download")
        if not docs:
            issues.add((title, name, method, "Текст лицензии не определён"))
        for filename, content in docs.items():
            key = " ".join(content.split())
            sources.setdefault(key, content)
            grouped[key].append(f"{name} ({filename})")
        if RISK.search(license):
            risks.add((name, license, title, method))
    lines.extend(["", "License texts and upstream notices", "=================================="])
    for key, uses in grouped.items():
        lines.extend(["", ", ".join(uses), "", sources[key]])
    content = ("\n".join(lines) + "\n").encode("utf-8")
    if not path.exists() or path.read_bytes() != content:
        path.write_bytes(content)


def rust_components(cargo, cargo_home):
    graph = run(cargo, "+nightly", "tree", "--locked", "--offline", "--target", TARGET,
                "--edges", "normal,no-proc-macro", "--prefix", "none", "--format", "{p}|{l}|{r}",
                capture=True)
    packages = {}
    for line in graph.splitlines():
        key, license, repository = line.split("|")
        repository = repository.removesuffix(" (*)")
        if key.startswith("modbus-tools "):
            continue
        match = re.fullmatch(r"(\S+) v(\S+)", key)
        if not match:
            raise ValueError(f"Unrecognized cargo package: {line}")
        name, version = match.groups()
        # serialport 4.8.1 declares quote but its source never uses it. These
        # versions contribute no objects to either link map and the remaining
        # uses are compiler macros. Recheck this when updating the dependencies.
        if (name, version) in {("quote", "1.0.40"), ("proc-macro2", "1.0.107"), ("unicode-ident", "1.0.27")}:
            continue
        root, = (cargo_home / "registry/src").glob(f"*/{name}-{version}")
        docs = documents(root)
        metadata = tomllib.loads(read(root / "Cargo.toml"))["package"]
        if metadata.get("license-file"):
            file = root / metadata["license-file"]
            docs[file.name] = read(file)
        if name == "epaint_default_fonts":
            for file in sorted((root / "fonts").glob("*.txt")):
                docs[f"fonts/{file.name}"] = read(file)
        # Crates can omit repository-level files when their source is in a workspace.
        if not docs or name == "epaint_default_fonts":
            vcs = json.loads(read(root / ".cargo_vcs_info.json"))
            commit = vcs["git"]["sha1"]
            github = re.match(r"https://github\.com/([^/]+/[^/]+)", repository)
            if github:
                base = f"https://raw.githubusercontent.com/{github[1].removesuffix('.git')}/{commit}/"
                filenames = ["LICENSE"] if name == "clipboard-win" else ["LICENSE-MIT", "LICENSE-APACHE"]
                for filename in filenames:
                    try:
                        docs[base + filename] = download(base + filename)
                    except (OSError, ValueError) as error:
                        issues.add(("Rust x86", key, "Static", str(error)))
        copyrights = list(dict.fromkeys(line.strip() for content in docs.values()
                                       for line in content.splitlines()
                                       if re.match(r"^\s*(?:Copyright\s*(?:\(c\)|©|\d)|©)", line, re.I)))
        source = f"https://crates.io/crates/{name}/{version}"
        if repository.removesuffix(" (*)"):
            source += " | " + repository.removesuffix(" (*)")
        if name == "libsqlite3-sys":
            amalgamation = read(root / "sqlite3/sqlite3.c")
            sqlite_version = re.search(r'#define SQLITE_VERSION\s+"([^"]+)"', amalgamation)[1]
            start = amalgamation.index("** The author disclaims copyright")
            blessing = amalgamation[start:amalgamation.index("\n********", start)]
            packages["SQLite", sqlite_version] = (
                f"SQLite {sqlite_version}", "Public domain (blessing)", "https://sqlite.org/copyright.html | " + source,
                ["The author disclaims copyright to this source code."], {"sqlite3.c": blessing}, "Static / bundled SQLite")
        if name in ("winapi", "fallible-iterator", "fallible-streaming-iterator") and license == "MIT/Apache-2.0":
            license = "MIT OR Apache-2.0"
        packages[(name, version)] = (key.replace(" v", " "), license or "не определено",
                                     source, copyrights, docs, "Static / target dependency")
    rust = run(cargo_home / "bin/rustc.exe", "+nightly", "-Vv", capture=True)
    commit = re.search(r"commit-hash: (\w+)", rust)[1]
    base = f"https://raw.githubusercontent.com/rust-lang/rust/{commit}/"
    docs = {name: download(base + name) for name in ("LICENSE-APACHE", "LICENSE-MIT")}
    packages["Rust standard library", commit] = (
        "Rust standard library " + rust.splitlines()[0].removeprefix("rustc "),
        "MIT OR Apache-2.0", f"https://github.com/rust-lang/rust/tree/{commit}/library",
        ["Copyright The Rust Project Developers and contributors"], docs, "Static / build-std")
    sysroot = Path(run(cargo_home / "bin/rustc.exe", "+nightly", "--print", "sysroot", capture=True).strip())
    std_sources = sysroot / "lib/rustlib/src/rust/library"
    std_packages = [
        *[next((std_sources / "vendor").glob(f"{name}-*"))
          for name in ("cfg-if", "hashbrown", "rustc-demangle", "rustc-literal-escaper")],
        std_sources / "compiler-builtins/compiler-builtins",
        std_sources / "std_detect",
    ]
    for source in std_packages:
        data = tomllib.loads(read(source / "Cargo.toml"))["package"]
        name, version = data["name"], data["version"]
        package_docs = documents(source)
        if name == "compiler_builtins":
            package_docs["LICENSE.txt"] = read(source.parent / "LICENSE.txt")
        if name == "std_detect" and not package_docs:
            package_docs = docs
        package_license = data.get("license")
        if isinstance(package_license, dict):
            package_license = tomllib.loads(read((source.parent if name == "compiler_builtins" else std_sources)
                                                / "Cargo.toml"))["workspace"]["package"].get("license")
        relative = source.relative_to(std_sources).as_posix()
        source_url = (f"https://crates.io/crates/{name}/{version}" if relative.startswith("vendor/")
                      else f"https://github.com/rust-lang/rust/tree/{commit}/library/{relative}")
        package_copyright = list(dict.fromkeys(line.strip() for document in package_docs.values()
                                               for line in document.splitlines()
                                               if re.match(r"^\s*(?:Copyright\s*(?:\(c\)|©|\d)|©)", line, re.I)))
        packages.setdefault((name, version), (f"{name} {version}", package_license or "не определено",
                                             source_url, package_copyright, package_docs, "Static / build-std"))
    return list(packages.values())


def nuget_components(project="opc-server", title="Industrial OPC Bridge", binaries=None):
    assets = json.loads(read(Path(project) / "obj/project.assets.json"))
    frameworks = assets["targets"]
    target = next(frameworks[name] for name in ("net48/win-x86", ".NETFramework,Version=v4.8/win-x86",
                                                "net48", ".NETFramework,Version=v4.8") if name in frameworks)
    release = binaries or Path(project) / "bin/Release/net48"
    packages = []
    for key, item in target.items():
        if item["type"] != "package":
            continue
        name, version = key.split("/")
        relative = assets["libraries"][key]["path"]
        root = next(Path(folder) / relative for folder in assets["packageFolders"]
                    if (Path(folder) / relative).is_dir())
        nuspec, = root.glob("*.nuspec")
        metadata = ET.parse(nuspec).getroot().find("{*}metadata")
        get = lambda tag: (metadata.findtext("{*}" + tag) or "").strip()
        node = metadata.find("{*}license")
        license = node.text.strip() if node is not None and node.get("type") == "expression" else ""
        docs = documents(root)
        source = f"https://www.nuget.org/packages/{key}"
        repo = metadata.find("{*}repository")
        if repo is not None and repo.get("url"):
            url = repo.get("url").removesuffix(".git")
            if "github.com/" in url and repo.get("commit"):
                url += "/tree/" + repo.get("commit")
            source += " | " + url
        if node is not None and node.get("type") == "file":
            file = root / node.text.strip()
            docs[file.name] = read(file)
            if "Permission is hereby granted, free of charge" in docs[file.name].replace("\n", " "):
                license = "MIT"
            elif re.search(r"MIT License", docs[file.name], re.I):
                license = "MIT"
        if name in ("System.Data.SQLite.Core", "Stub.System.Data.SQLite.Core.NetFramework") and get("licenseUrl") == "https://www.sqlite.org/copyright.html":
            license = "Public Domain"
            docs["LICENSE"] = read(Path("opc-client/SQLite-Copyright.txt"))
        elif node is None or not any(notice.lower().startswith("license") for notice in docs):
            url = None
            if name == "S7netplus" and version == "0.20.0":
                url = S7_LICENSE
            elif name.startswith("Microsoft.NETFramework.ReferenceAssemblies") and get("licenseUrl"):
                url = MICROSOFT_LICENSE
            elif name.startswith("Polly.") and version == "8.4.2":
                url = POLLY_LICENSE
            elif license == "MIT" and name.startswith(("Microsoft.", "System.")):
                url = "https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/LICENSE.TXT"
            elif node is None and not docs:
                url = get("licenseUrl") or None
            if url:
                try:
                    docs[url] = download(url)
                except (OSError, ValueError) as error:
                    issues.add((title, key, "NuGet", str(error)))
        if not license and any(re.search(r"(?:MIT License|The MIT License|MIT licensed)", content[:1000], re.I) for content in docs.values()):
            license = "MIT"
        if name in {"Microsoft.NETFramework.ReferenceAssemblies", "Microsoft.NETFramework.ReferenceAssemblies.net48"}:
            issues.add((title, key, "Build only", "License URL covers the repository; inspect Microsoft framework reference assembly terms before redistributing reference assemblies. These are absent from the ZIP."))
        runtime = [Path(asset).name for asset in item.get("runtime", {}) if asset.endswith(".dll")]
        shipped = [file for file in runtime if (release / file).is_file()]
        method = "Dynamic .NET DLL: " + ", ".join(shipped) if shipped else "Restore/build only or supplied by .NET Framework"
        copyrights = [get("copyright")] if get("copyright") else []
        if name == "Stub.System.Data.SQLite.Core.NetFramework":
            method = "Dynamic .NET DLL: System.Data.SQLite.dll and x86/SQLite.Interop.dll"
        packages.append((name + " " + version, license or "не определено", source, copyrights, docs, method))
    return packages


def verify_x86(binary):
    with binary.open("rb") as file:
        file.seek(0x3c)
        start, = struct.unpack("<I", file.read(4))
        file.seek(start)
        if file.read(6) != b"PE\0\0\x4c\x01":
            raise ValueError(f"{binary} is not an x86 PE")


def review():
    map_evidence = []
    for slug, title in (("modbus-tools", "Modbus Tools"), ("modbus-simulator", "Modbus Simulator")):
        link_map = WORK / f"{slug}.map"
        if not link_map.exists():
            continue
        content = read(link_map)
        crates = set(re.findall(r"\b([\w-]+)-[a-f\d]{16}\.[\w.-]+(?=\s|$|:)", content))
        crates.discard("modbus_tools")
        map_evidence.append(f"- {title}: {len(crates)} имён Rust-крейтов в карте линковщика. Карта: `{link_map.as_posix()}`.")
        if re.search(r"\b(?:libcmt|libucrt|libvcruntime):", content):
            risks.add(("Microsoft Visual C++ / UCRT (версия объектов не установлена)",
                       "LicenseRef-Microsoft-Visual-Studio-Redistributable", title, "Static CRT"))
    rows = sorted(risks)
    lines = [
        "# Проверка лицензий выпусков",
        "",
        "## IEC 61850 MMS",
        "",
        "Актуальный выпуск Industrial OPC Bridge собран без драйвера MMS и libiec61850. DLL входила в архивы 0.1.41–0.1.51 и в аудиторскую пересборку 0.1.38. Штатный архив 0.1.37 её не содержал.",
        "",
        "## OPC Foundation",
        "",
        "В локальных пакетах OPCFoundation.NetStandard.Opc.Ua.* версии 2.0.2 nuspec указывает на пакетный LICENSE.txt. Он содержит OPC Foundation MIT License 1.00. Вывод относится к проверенной версии и пакетам, перечисленным в NOTICES. Историческая GPL-2.0 / RCL схема к ним не применена в пакетном тексте.",
        "https://www.nuget.org/packages/OPCFoundation.NetStandard.Opc.Ua.Client/2.0.2",
        "",
        "## Компоненты для проверки",
        "",
        "| Компонент | Лицензия | Программа | Подключение |",
        "| --- | --- | --- | --- |",
    ]
    lines.extend(f"| {name} | {license} | {title} | {method} |" for name, license, title, method in rows)
    lines += ["", "Для serialport указан исходный код конкретной версии. Встроенные шрифты egui имеют собственные лицензии в файле уведомлений.",
              "Rust: граф Cargo выбран для i686-win7-windows-msvc с теми же features. Граф консервативный, оптимизатор может удалить неиспользуемый код. В симуляторе исключены native-tls и schannel, которые обслуживают TLS читалки.",
              ""]
    if map_evidence:
        lines += ["", "## Карты линковщика", "", *map_evidence, "",
                  "Карта подтверждает наличие отдельных объектных модулей. После встраивания функций и констант код может остаться без собственного имени в карте, поэтому NOTICES включает и консервативный остаток графа Cargo.",
                  "Условия Microsoft для статической CRT: https://learn.microsoft.com/en-us/visualstudio/releases/2026/redistribution",
                  "", "## Неподтверждённые данные", ""]
    lines.extend(f"- {title} / {name} / {method}: {reason}" for title, name, method, reason in sorted(issues))
    if not issues:
        lines.append("- Пробелов в текстах лицензий генератор не обнаружил.")
    Path("LICENSE-REVIEW.md").write_text("\n".join(lines) + "\n", encoding="utf-8")


def client_release():
    version = ET.parse("opc-client/ScadoraUaClient.csproj").findtext("./PropertyGroup/Version")
    output = OUT / ("client-" + version)
    output.mkdir(exist_ok=True)
    release = Path("opc-client/bin/Release/net48")
    exe = release / "ScadoraUaClient.exe"
    verify_x86(exe)
    notice = output / "THIRD-PARTY-NOTICES.txt"
    title = "Scadora OPC UA Client"
    write_notices(notice, title + " " + version, nuget_components("opc-client", title))
    for issue in sorted(issues):
        if issue[2] != "Build only":
            print(issue)
    archive = output / f"scadora-opc-ua-client-{version}-x86.zip"
    native = release / "x86/SQLite.Interop.dll"
    verify_x86(native)
    with ZipFile(archive, "w", ZIP_DEFLATED) as package:
        package.write(native, "x86/SQLite.Interop.dll")
        for path in [exe, release / (exe.name + ".config"), *sorted(release.glob("*.dll")),
                     notice, Path("opc-client/README.md")]:
            package.write(path, path.name)
    with ZipFile(archive) as package:
        if package.testzip() or package.read(notice.name) != notice.read_bytes():
            raise ValueError("Client archive verification failed")
    hashes = "\n".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}" for p in [archive, notice])
    (output / "SHA256SUMS.txt").write_text(hashes + "\n", encoding="ascii")
    print(hashes)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    WORK.mkdir(parents=True, exist_ok=True)
    if sys.argv[1:] == ["--client-only"]:
        return client_release()
    bridge_version = ET.parse("opc-server/ModbusOpcServer.csproj").findtext("./PropertyGroup/Version")
    simulator_only = "--simulator-only" in sys.argv
    tools_only = "--tools-only" in sys.argv
    if sum([tools_only, simulator_only, "--bridge-only" in sys.argv]) > 1:
        raise ValueError("Choose one product")
    products = []
    if '--bridge-only' not in sys.argv:
        cargo_home = Path(os.environ["CARGO_HOME"])
        cargo = str(cargo_home / "bin/cargo.exe")
        packages = rust_components(cargo, cargo_home)
        tools_version = tomllib.loads(read(Path("Cargo.toml")))["package"]["version"]
        simulator_version = re.search(r'const VERSION: &str = "([^"]+)";', read(Path("src/bin/modbus-simulator.rs")))[1]
        products = [
            ("modbus-tools", "Modbus Tools", tools_version, "MODBUS_TOOLS_NOTICES"),
            ("modbus-simulator", "Modbus Simulator", simulator_version, "MODBUS_SIMULATOR_NOTICES"),
        ]
    if tools_only:
        products = [p for p in products if p[0] == "modbus-tools"]
    if simulator_only:
        products = [p for p in products if p[0] == "modbus-simulator"]
    for slug, title, version, var in products:
        # These bins share a Cargo package and feature set. The simulator has no TLS transport.
        components = [p for p in packages if slug != "modbus-simulator"
                      or p[0].split()[0] not in {"native-tls", "schannel"}]
        path = OUT / f"{slug}-{version}-THIRD-PARTY-NOTICES.txt"
        write_notices(path, f"{title} {version}", components,
                      f"Cargo target: {TARGET}. Normal target dependencies. Some graph nodes may be optimized out.")
    # Pass file names via the environment to avoid Windows environment-size limits.
    for slug, title, version, var in products:
        os.environ[var] = str((OUT / f"{slug}-{version}-THIRD-PARTY-NOTICES.txt").resolve())
    if "--notices-only" not in sys.argv:
        for slug, _, _, _ in products:
            link_map = str((WORK / f"{slug}.map").resolve())
            run(cargo, "+nightly", "rustc", "--release", "--locked", "--offline", "-Z", "build-std=std,panic_abort",
                "--target", TARGET, "--bin", slug, "--", "-C", f"link-arg=/MAP:{link_map}")
        for slug, title, version, var in products:
            binary = Path(os.environ["CARGO_TARGET_DIR"]) / TARGET / "release" / f"{slug}.exe"
            verify_x86(binary)
            notice = Path(os.environ[var]).read_bytes()
            if notice not in binary.read_bytes():
                raise ValueError(f"Notice not embedded in {binary}")
            shutil.copy2(binary, OUT / f"{slug}-{version}-win7-x86.exe")
    if tools_only or simulator_only:
        slug, _, version, key = products[0]
        artifacts = [Path(os.environ[key])]
        if "--notices-only" not in sys.argv:
            artifacts.append(OUT / f"{slug}-{version}-win7-x86.exe")
        for artifact in artifacts:
            print(hashlib.sha256(artifact.read_bytes()).hexdigest(), artifact)
        return
    bridge = nuget_components()
    notice = WORK / "THIRD-PARTY-NOTICES.txt"
    write_notices(notice, f"Industrial OPC Bridge {bridge_version}", bridge)
    review()
    if "--notices-only" in sys.argv:
        return
    release = Path("opc-server/bin/Release/net48")
    verify_x86(release / "ModbusOpcServer.exe")
    staging = OUT / ("bridge-" + bridge_version)
    staging.mkdir(exist_ok=True)
    archive = staging / f"industrial-opc-bridge-{bridge_version}-x86.zip"
    shutil.copy2(notice, staging / notice.name)
    files = [path for path in release.iterdir() if path.suffix in (".exe", ".dll", ".config") and "iec61850" not in path.name.lower()]
    files += [notice, Path("opc-server/Install-BridgeService.ps1")]
    files += list(Path("opc-server").glob("*.md"))
    files += [file for file in (Path("LICENSE"), Path("README.md"), Path("BRIDGE-CALCULATIONS.md"), Path("examples/modbus-simulator-demo.xml")) if file.is_file()]
    with ZipFile(archive, "w", ZIP_DEFLATED) as output:
        for file in files:
            output.write(file, file.name)
    with ZipFile(archive) as output:
        if any("iec61850" in name.lower() for name in output.namelist()):
            raise ValueError("IEC 61850 component in the release archive")
        if b"iec61850.dll" in output.read("ModbusOpcServer.exe").lower():
            raise ValueError("IEC 61850 native module declared by the release EXE")
        if output.testzip() or output.read(notice.name) != notice.read_bytes():
            raise ValueError("Archive verification failed")
    artifacts = [archive, staging / notice.name, Path("LICENSE-REVIEW.md")]
    for slug, _, version, _ in products:
        artifacts.extend([OUT / f"{slug}-{version}-win7-x86.exe",
                          OUT / f"{slug}-{version}-THIRD-PARTY-NOTICES.txt"])
    checksums = "\n".join(f"{hashlib.sha256(file.read_bytes()).hexdigest()}  {file.as_posix()}"
                          for file in artifacts)
    (staging / "SHA256SUMS.txt").write_text(checksums + "\n", encoding="ascii")
    print(checksums)


if __name__ == "__main__":
    main()
