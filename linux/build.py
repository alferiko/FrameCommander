"""Build a portable Linux x86-64 preview from Linux or Windows. Requires Python 3.9+ and dotnet SDK."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
PROJECT = HERE / "FrameCommander.Linux.csproj"
ROOT = HERE.parent
RID = "linux-x64"
VERSION = ElementTree.parse(PROJECT).findtext("PropertyGroup/Version")


def licenses(dest):
    assets = json.loads((HERE / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
    packages = [item["path"] for item in assets["libraries"].values() if item["type"] == "package"]
    for framework in assets["project"]["frameworks"].values():
        for item in framework.get("downloadDependencies", []):
            if item["name"].endswith(".Runtime." + RID):
                packages.append(item["name"].lower() + "/" + item["version"].split(",")[0].lstrip("["))
    dest.mkdir()
    for package in packages:
        for folder in assets["packageFolders"]:
            src = Path(folder) / package
            if not src.is_dir():
                continue
            for f in src.iterdir():
                if f.is_file() and re.fullmatch(r"(licen[cs]e|notice|third-party-notices)(\..*)?", f.name, re.I):
                    shutil.copyfile(f, dest / (package.replace("/", "-") + "-" + f.name))
            break
    catalog = ROOT / "vendor/FramePort-Catalog.zip"
    shutil.copyfile(catalog, dest / catalog.name)
    for f in (ROOT / "vendor").glob("*-LICENSE.txt"):
        shutil.copyfile(f, dest / f.name)


def permissions(info):
    if not info.isfile() and not info.isdir():
        raise ValueError(f"Unexpected link or special file in archive: {info.name}")
    info.uname = info.gname = "root"
    info.uid = info.gid = 0
    info.mode = 0o755 if info.isdir() or info.name.endswith(("/FrameCommander", "/resources/frame-commander")) else 0o644
    return info


def build():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=ROOT / "out")
    parser.add_argument("--repository", default="", metavar="OWNER/REPO", help="GitHub repository for releases")
    parser.add_argument("--framework-dependent", action="store_true", help="Require a system installation of ASP.NET Core Runtime 8")
    args = parser.parse_args()
    if args.repository and not re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/(?!\.{1,2}\Z)[A-Za-z0-9_.-]{1,100}", args.repository):
        parser.error("Expected a GitHub repository in the form owner/repo")
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", VERSION or ""):
        raise ValueError("Expected a three-part release version")
    if VERSION != ElementTree.parse(ROOT / "FrameControlCenter.csproj").findtext("PropertyGroup/Version"):
        raise ValueError("Windows and Linux project versions differ")
    label = RID + ("-framework" if args.framework_dependent else "")
    name = "FrameCommander-" + label
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=True)
    (HERE / "obj").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=HERE / "obj") as tmp:
        stage = Path(tmp) / name
        resources = stage / "resources"
        publish = ["dotnet", "publish", str(PROJECT), "-c", "Release", "-r", RID,
                   "--self-contained", str(not args.framework_dependent).lower(),
                   "-p:UseSharedCompilation=false", "-p:PublishDocumentationFiles=false",
                   "-p:SatelliteResourceLanguages=en%3Bru", "-o", str(resources)]
        if args.repository:
            publish.append("-p:CommanderRepository=" + args.repository)
        subprocess.run(publish, cwd=HERE, check=True)
        for f in ("frame-commander", "libhostfxr.so", "libcoreclr.so"):
            if f != "frame-commander" and args.framework_dependent:
                continue
            with (resources / f).open("rb") as binary:
                header = binary.read(20)
                if header[:6] != b"\x7fELF\x02\x01" or header[18:20] != b"\x3e\x00":
                    raise ValueError(f"{f} is not x86-64 ELF")
        if any(f.name.startswith(("Microsoft.Web.WebView2", "System.Windows.Forms")) for f in resources.iterdir()):
            raise ValueError("Windows desktop dependency found")
        launcher = stage / "FrameCommander"
        launcher.write_bytes((HERE / "FrameCommander").read_bytes().replace(b"\r\n", b"\n"))
        for f in (launcher, resources / "frame-commander"):
            f.chmod(0o755)
        licenses(resources / "licenses")
        shutil.copyfile(HERE / "README.md", stage / "README.md")
        shutil.copyfile(ROOT / "SSH.md", resources / "SSH.md")
        for doc in ("LICENSE", "LICENSE.md", "THIRD_PARTY_NOTICES.md", "NOTICE.md"):
            if (ROOT / doc).is_file():
                shutil.copyfile(ROOT / doc, resources / doc)
        # Only the fresh stage is archived. An existing output folder may contain user data.
        archive = out / f"FrameCommander-{VERSION}-{label}-preview.tar.gz"
        with tarfile.open(Path(tmp) / archive.name, "w:gz", compresslevel=9) as tar:
            tar.add(stage, arcname=name, filter=permissions)
        shutil.copy2(Path(tmp) / archive.name, archive)
        checksum = hashlib.sha256(archive.read_bytes()).hexdigest()
        Path(str(archive) + ".sha256").write_bytes(f"{checksum}  {archive.name}\n".encode("ascii"))
        shutil.copytree(stage, out / name, dirs_exist_ok=True)
        print(out / name)
        print(f"{archive} ({archive.stat().st_size/1048576:.1f} MiB)")
        print("SHA256", checksum)


if __name__ == "__main__":
    build()
