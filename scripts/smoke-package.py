"""Publish for the current host, extract the archive and exercise the shipped programs."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "src/BizSpec.Cli/BizSpec.Cli.csproj"
HOST = {("win32", "amd64"): "win-x64", ("linux", "x86_64"): "linux-x64"}
EXE = "bizspec.exe" if os.name == "nt" else "bizspec"


def run(*args, cwd=ROOT):
    subprocess.run(args, cwd=cwd, check=True)


def check_version(command, version, work, env=None):
    reported = subprocess.check_output([*command, "--version"], cwd=work, env=env, text=True).strip()
    if reported != f"bizspec {version}":
        raise RuntimeError(f"Expected bizspec {version}, got {reported!r}")


def smoke_local_tool(source, version, temp):
    work = temp / "workspace"
    work.mkdir()
    env = {**os.environ, "NUGET_PACKAGES": str(temp / "local-packages"), "DOTNET_CLI_HOME": str(temp / "home")}

    def dotnet(*args):
        subprocess.run(["dotnet", *args], cwd=work, env=env, check=True)

    dotnet("new", "tool-manifest")
    dotnet("tool", "install", "BizSpec", "--source", source, "--version", version)
    check_version(["dotnet", "bizspec"], version, work, env)
    env.update(NUGET_PACKAGES=str(temp / "restored"), DOTNET_CLI_HOME=str(temp / "restored-home"))
    (work / "NuGet.Config").write_text("<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")
    dotnet("tool", "restore", "--add-source", source)
    check_version(["dotnet", "bizspec"], version, work, env)
    dotnet("bizspec", "init")
    dotnet("bizspec", "validate", "spec")
    dotnet("bizspec", "export", "spec", "--prime-paths", "-o", "out/spec.html")
    dotnet("bizspec", "export-tests", "spec", "-o", "out/test-cases.csv")
    if not (work / "out/spec.html").is_file() or not (work / "out/test-cases.csv").is_file():
        raise RuntimeError("The local tool did not write the expected HTML and CSV files")


def smoke(executable, work, version):
    work.mkdir()
    check_version([executable], version, work)
    run(executable, "init", cwd=work)
    run(executable, "validate", "spec", cwd=work)
    model = ROOT / "examples/order-management"
    definitions = ROOT / "out/order-management/definitions.json"
    run(executable, "validate", model, "--strict", "--definitions", definitions, cwd=work)
    run(executable, "export", model, "--definitions", definitions, "-o", "example.html", cwd=work)
    run(executable, "export-bpmn", model, "--definitions", "shipping", "-o", "shipping.bpmn", cwd=work)
    run(executable, "render-bpmn", "shipping.bpmn", "-o", "shipping.svg", cwd=work)
    run(executable, "export-uml", model, "-o", "model.xmi", cwd=work)
    run(executable, "render-uml", "model.xmi", "--diagram", "classes", "-o", "classes.svg", cwd=work)
    uml = ET.parse(work / "classes.svg").getroot()
    if uml.tag != "{http://www.w3.org/2000/svg}svg" or uml.find("{http://www.w3.org/2000/svg}style") is None:
        raise RuntimeError("The UML class diagram is missing or has no embedded styles")
    if ET.parse(work / "shipping.svg").getroot().find(".//*[@data-bpmn-id='accepted']") is None:
        raise RuntimeError("Exported BPMN message event is missing in the SVG")
    run(executable, "export-tests", model, "-o", "example.csv", cwd=work)
    run(executable, "export-results-template", model, "-o", "results.json", cwd=work)
    if not (work / "example.csv").read_bytes().startswith(b"\xef\xbb\xbf"):
        raise RuntimeError("CSV has no UTF-8 BOM")
    if "<html" not in (work / "example.html").read_text(encoding="utf-8"):
        raise RuntimeError("HTML document is missing")
    results = work / "results.json"
    sample = json.loads(results.read_text(encoding="utf-8"))
    for case in sample["results"]:
        if not re.fullmatch(r"[0-9a-f]{64}", case["fingerprint"]):
            raise RuntimeError(f"Invalid test fingerprint: {case['id']}")
        case["status"] = "passed"
    results.write_text(json.dumps(sample), encoding="utf-8")
    run(executable, "verify-tests", model, "--results", results, cwd=work)
    run(executable, "export", model, "--results", results, "--baseline", model,
        "-o", "compared.html", cwd=work)
    sample["results"][0]["fingerprint"] = "0" * 64
    results.write_text(json.dumps(sample), encoding="utf-8")
    stale = subprocess.run([executable, "verify-tests", model, "--results", results],
                           cwd=work, capture_output=True)
    if stale.returncode != 1 or sample["results"][0]["id"].encode("ascii") not in stale.stderr:
        raise RuntimeError("A result with a stale fingerprint was not reported")


def build(version, rid, pack, temp, output):
    output.mkdir(parents=True, exist_ok=True)
    run("dotnet", "run", "-c", "Release", "--project", "tests/Specifications", "--", "examples/order-management")
    options = ["--configuration", "Release", f"-p:Version={version}"]
    if pack:
        run("dotnet", "pack", PROJECT, *options, "--output", temp / "packages")
        package, = (temp / "packages").glob("*.nupkg")
        smoke_local_tool(package.parent, version, temp)
        subprocess.run(["dotnet", "tool", "install", "BizSpec", "--source", package.parent, "--version", version,
                        "--tool-path", temp / "tools"], cwd=temp, check=True,
                       env={**os.environ, "NUGET_PACKAGES": str(temp / "tool-packages")})
        smoke(temp / "tools" / EXE, temp / "installed", version)
        shutil.copy2(package, output)

    run("dotnet", "publish", PROJECT, *options, "--runtime", rid, "--self-contained", "true",
        "-p:PublishSingleFile=true", "-p:PublishReadyToRun=true", "-p:PublishReadyToRunComposite=false",
        "-p:PackAsTool=false", "--output", temp / "publish")
    program = temp / "publish" / EXE
    archive = shutil.make_archive(str(output / f"bizspec-{version}-{rid}"),
                                  "zip" if os.name == "nt" else "gztar", program.parent, program.name)
    shutil.unpack_archive(archive, temp / "extracted")
    smoke(temp / "extracted" / EXE, temp / "standalone", version)
    with open(archive, "rb") as stream:
        print(f"{hashlib.file_digest(stream, 'sha256').hexdigest()}  {Path(archive).name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default=ET.parse(PROJECT).findtext(".//Version"))
    parser.add_argument("--pack", action="store_true", help="also install and test the .NET tool")
    parser.add_argument("--output", type=Path, default=ROOT / "out/smoke")
    args = parser.parse_args()
    if not re.fullmatch(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?", args.version):
        parser.error("invalid package version")
    rid = HOST.get((sys.platform, platform.machine().lower()))
    if not rid:
        parser.error("supported hosts: Windows x64 and Linux x64")
    with tempfile.TemporaryDirectory(prefix="bizspec-smoke-") as temp:
        build(args.version, rid, args.pack, Path(temp), args.output.resolve())


if __name__ == "__main__":
    main()
