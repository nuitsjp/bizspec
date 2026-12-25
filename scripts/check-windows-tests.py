"""Run the WPF examples unattended and check the verdicts and the evidence they leave."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parents[1]
framework = "bin/Release/net10.0-windows10.0.22621.0"
work = root / "out/windows-tests"
work.mkdir(parents=True, exist_ok=True)
revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=root, text=True).strip()
modified = bool(subprocess.check_output(["git", "status", "--porcelain"], cwd=root))


def run(command, scenario, expected, **defect):
    folder = Path(tempfile.mkdtemp(prefix=f"{scenario}-", dir=work))
    code = subprocess.run([*command, "run", scenario], cwd=folder, env={**os.environ, **defect}).returncode
    records = list(folder.glob("runs/*/record.json"))
    if code != expected or len(records) != 1:
        raise SystemExit(f"{scenario} {defect}: exit code {code} (expected {expected}), {len(records)} records in {folder}")
    record = json.loads(records[0].read_bytes())
    environment = record["environment"]
    assert environment["commit"] == revision and environment["modified"] is modified, environment
    files = {file.name for file in records[0].parent.iterdir()}
    print(f"{scenario} {defect or ''}: exit code {code}, {len(files)} files", flush=True)
    return record, files


def purchase():
    """Requires out/purchase/template.json and definitions.json from check-purchase.py generate."""
    subprocess.run(["dotnet", "build", "examples/purchase/tests", "-c", "Release", "--nologo"], cwd=root, check=True)
    command = [root / f"examples/purchase/tests/{framework}/PurchaseIntegration.exe", root / "out/purchase/template.json"]
    for test in json.loads((root / "out/purchase/definitions.json").read_bytes()):
        _, files = run(command, test["Id"], 0)
        assert files == {"record.json"}, files

    record, files = run(command, "F-01", 1, PURCHASEAPP_DEFECT="status")
    assert record["calls"][0]["database"]["status"] == "ng" and "F-01.webm" in files, files

    # Only the failed call keeps its evidence. The last call still removes the test data.
    record, files = run(command, "B-01", 1, PURCHASEAPP_DEFECT="approve")
    calls = record["calls"]
    assert [call.get("status") for call in calls] == ["ok", "ng", None]
    assert calls[2]["after"][1]["status"] == "ok"
    numbers = [step["number"] for step in calls[1]["steps"]]
    assert files == {"F-04.webm", "record.json", "c1-account-before.png", "c1-account-after.png",
                     *(f"{n:02}-{side}.png" for n in numbers for side in ("before", "after"))}, files


def packages():
    """Build the test libraries as packages and use them from a project that has no project references to them."""
    version = os.environ.get("PACKAGE_VERSION") or "0.1.0"
    for project in ("BizSpec.Testing", "BizSpec.Testing.Wpf", "BizSpec.Testing.Capture"):
        subprocess.run(["dotnet", "pack", f"src/{project}", "-c", "Release", "--nologo", f"-p:Version={version}"], cwd=root, check=True)
    # The version stays the same between builds, so do not reuse packages from the shared cache.
    cache = tempfile.mkdtemp(prefix="packages-", dir=work)
    subprocess.run(["dotnet", "build", "tests/CounterTests", "-c", "Release", "--nologo",
                    f"-p:BizSpecTestingVersion={version}"], cwd=root, check=True,
                   env={**os.environ, "NUGET_PACKAGES": cache})
    command = [root / f"tests/CounterTests/{framework}/CounterTests.exe"]
    run(command, "C-01", 0)
    # The dialog draws its content late. Its image must match the one taken without the delay.
    sizes = []
    for delay in ({}, {"COUNTERAPP_DELAY": "700"}):
        _, files = run(command, "C-01", 1, COUNTERAPP_DEFECT="reset", **delay)
        assert "03-after.png" in files, files
        latest = max(work.glob("C-01-*/runs/*/03-after.png"), key=lambda file: file.stat().st_mtime)
        sizes.append(latest.stat().st_size)
    assert sizes[1] > sizes[0] * 0.8, f"The dialog was captured before its content appeared: {sizes}"


checks = {"purchase": purchase, "packages": packages}
if len(sys.argv) != 2 or sys.argv[1] not in checks:
    raise SystemExit("Specify purchase or packages")
checks[sys.argv[1]]()
