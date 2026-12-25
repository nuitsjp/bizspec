"""Publish the Windows app as a self-contained ZIP and extract it to out/app for the checks."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
project = root / "src/BizSpec.App"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--version", default="0.1.0")
parser.add_argument("--output", type=Path, default=root / "out/smoke")
args = parser.parse_args()


def licenses(target):
    """Copy the license and notice files of every package and runtime contained in the executable."""
    assets = json.loads((project / "obj/project.assets.json").read_bytes())
    packages = [name for name, library in assets["libraries"].items() if library["type"] == "package"]
    for framework in assets["project"]["frameworks"].values():
        packages += [f"{item['name']}/{item['version'].strip('[]').split(',')[0]}"
                     for item in framework.get("downloadDependencies", []) if ".Runtime." in item["name"]]
    folders = [Path(folder) for folder in assets["packageFolders"]]
    for name in packages:
        source = next(folder / name.lower() for folder in folders if (folder / name.lower()).is_dir())
        for file in source.iterdir():
            if file.is_file() and file.stem.upper() in ("LICENSE", "NOTICE", "THIRD-PARTY-NOTICES"):
                copy = target / name.split("/")[0] / file.name
                copy.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(file, copy)


with tempfile.TemporaryDirectory(prefix="bizspec-app-") as temp:
    published, content = Path(temp, "publish"), Path(temp, "content")
    subprocess.run(["dotnet", "publish", project, "-c", "Release", "-r", "win-x64", "--self-contained", "true",
                    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
                    "-p:EnableCompressionInSingleFile=true", "-p:PackAsTool=false",
                    f"-p:Version={args.version}", "-o", published], cwd=root, check=True)
    folder = content / "BizSpec.App"
    folder.mkdir(parents=True)
    shutil.copy2(published / "BizSpec.App.exe", folder)
    shutil.copy2(root / "LICENSE", folder / "LICENSE.txt")
    licenses(folder / "licenses")
    args.output.mkdir(parents=True, exist_ok=True)
    archive = shutil.make_archive(str(args.output.resolve() / f"bizspec-app-{args.version}-win-x64"), "zip", content)

extracted = root / "out/app"
shutil.rmtree(extracted, ignore_errors=True)
shutil.unpack_archive(archive, extracted)
with open(archive, "rb") as stream:
    print(f"{hashlib.file_digest(stream, 'sha256').hexdigest()}  {Path(archive).name}")
