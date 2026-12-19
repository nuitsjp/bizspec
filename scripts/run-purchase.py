"""Run the Windows purchase example after check-purchase.py generate."""
import json
from pathlib import Path
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
work = root / "out/purchase"
project = root / "examples/purchase/tests/PurchaseIntegration.csproj"
definitions = work / "definitions.json"
tests = json.loads(definitions.read_bytes())
cli = ["dotnet", root / "src/BizSpec.Cli/bin/Release/net10.0/bizspec.dll"]
model = root / "examples/purchase/model"
subprocess.run([*cli, "validate", model, "--strict", "--definitions", definitions], check=True)
session = Path(tempfile.mkdtemp(prefix="execution-", dir=work))
records = []
failed = []
for test in tests:
    scenario = test["Id"]
    result = subprocess.run(["dotnet", "run", "--project", project, "--no-build", "-c", "Release", "--",
                             work / "template.json", "run", scenario, "--keep-evidence"], cwd=session)
    matches = list((session / "runs").glob(f"*-{scenario}/record.json"))
    if len(matches) != 1:
        raise SystemExit(f"{scenario}: exit code {result.returncode}, expected 1 record.json, found {len(matches)} in {session / 'runs'}")
    record = matches[0]
    records.append(record.relative_to(session).as_posix())
    if result.returncode != 0:
        failed.append(scenario)
        print(f"{scenario}: exit code {result.returncode}, see {record}")

selection = session / "selection.json"
selection.write_text(json.dumps({"records": records}, indent=2), encoding="utf-8")
options = [model, "--definitions", definitions, "--results", selection]
subprocess.run([*cli, "export", *options, "-o", session / "purchase.html"], check=True)
subprocess.run([*cli, "verify-tests", *options], check=True)
if failed:
    raise SystemExit(f"Unsuccessful test processes: {', '.join(failed)}")
