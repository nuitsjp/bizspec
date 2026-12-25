"""Validate the Windows projection against this checkout, including negative controls."""
import copy
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile

model = "examples/purchase/model"
cli = ["dotnet", "src/BizSpec.Cli/bin/Release/net10.0/bizspec.dll"]
folder = Path("out/purchase")
folder.mkdir(exist_ok=True, parents=True)
definitions = folder / "definitions.json"
stamp = folder / "origin.json"
revision = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()

if sys.argv[1] == "generate":
    template = folder / "template.json"
    subprocess.run([*cli, "export-template", model, "-o", template], check=True)
    subprocess.run(["dotnet", "run", "--project", "examples/purchase/tests", "-c", "Release", "--",
                    template, "definitions", definitions], check=True)
    # The standalone seed uses F-07's quote. F-06 supplies its own reason, independently of F-05.
    with tempfile.TemporaryDirectory() as temp:
        changed = Path(temp) / "template.json"
        output = Path(temp) / "definitions.json"
        items = json.loads(template.read_bytes())
        quote = next(t for t in items if t["Id"].endswith("/f-07"))
        quote["Fingerprint"] = "changed"
        reason = next(t for t in items if t["Id"].endswith("/f-06"))["Inputs"]
        next(i for i in reason if i["Transition"] == "return")["Value"] = "different reason"
        changed.write_text(json.dumps(items), encoding="utf-8")
        subprocess.run(["dotnet", "run", "--project", "examples/purchase/tests", "-c", "Release", "--no-build",
                        "--", changed, "definitions", output], check=True)
        calls = {t["Id"]: t["Calls"][0] for t in json.loads(output.read_bytes())}
        for feature in ("F-05", "F-06"):
            assert quote["Id"] + "/changed" in calls[feature]["BoundValues"]
        tables = calls["F-06"]["DatabaseExpectation"]["Comparison"]["tables"]
        request = next(t for t in tables if t["id"] == "PurchaseRequest")
        assert request["rows"][0]["expected"]["Reason"] == "different reason"
    stamp.write_text(json.dumps([revision, hashlib.sha256(definitions.read_bytes()).hexdigest()]), encoding="utf-8")
elif sys.argv[1] != "verify":
    raise SystemExit("Specify generate or verify")

if json.loads(stamp.read_text(encoding="utf-8")) != [revision, hashlib.sha256(definitions.read_bytes()).hexdigest()]:
    raise SystemExit("Wrong revision or modified definitions")

data = json.loads(definitions.read_bytes())


def validate(tests, code, strict=True):
    with tempfile.TemporaryDirectory() as temp:
        file = Path(temp) / "definitions.json"
        file.write_text(json.dumps(tests), encoding="utf-8")
        args = [*cli, "validate", model, "--definitions", file, "--json"]
        result = subprocess.run(args + (["--strict"] if strict else []), stdout=subprocess.PIPE)
        report = json.loads(result.stdout)
        if result.returncode != code:
            raise RuntimeError(report)
        return report


full = validate(data, 0)
assert full["concrete"]["covered"] == full["concrete"]["total"] == 11
assert full["coverage"]["complete"]
partial = [test for test in data if test["Id"] in ("B-01", "F-01", "F-04", "F-08")]
assert validate(partial, 0, strict=False)["concrete"]["covered"] == 4
assert validate(partial, 1)["concrete"]["covered"] == 4

incomplete = copy.deepcopy(data)
for test in incomplete:
    for call in test["Calls"]:
        for step in call["Steps"]:
            for assertion in step["Assertions"]:
                if "post/read-only" in assertion["Checks"]:
                    assertion["Checks"].remove("post/read-only")
report = validate(incomplete, 1)
assert report["coverage"] == full["coverage"]
assert {c["id"].split("/")[-1] for c in report["concrete"]["cases"] if c["missing"]} == {
    "f-08", "b-01", "b-02", "b-03"}

repeated = copy.deepcopy(data)
calls = next(t["Calls"] for t in repeated if t["Id"] == "B-03")
assert calls[4]["Feature"] == "F-07"
for step in calls[4]["Steps"]:
    for assertion in step["Assertions"]:
        if "post/resubmitted" in assertion["Checks"]:
            assertion["Checks"].remove("post/resubmitted")
gaps = [c for c in validate(repeated, 1)["concrete"]["cases"] if c["missing"]]
assert len(gaps) == 1 and gaps[0]["id"].endswith("/b-03")
assert "B-03 / end/same-request" in gaps[0]["missing"]

for key in ("validation/invalid/1/amount/positive", "response/submit/1"):
    incomplete = copy.deepcopy(data)
    for step in next(t for t in incomplete if t["Id"] == "F-03")["Calls"][0]["Steps"]:
        for assertion in step["Assertions"]:
            if key in assertion["Checks"]:
                assertion["Checks"].remove(key)
    gaps = [c for c in validate(incomplete, 1)["concrete"]["cases"] if c["missing"]]
    assert len(gaps) == 1 and gaps[0]["id"].endswith("/f-03") and key in gaps[0]["missing"][0]

misplaced = copy.deepcopy(data)
steps = next(t for t in misplaced if t["Id"] == "F-03")["Calls"][0]["Steps"]
key = "validation/invalid/1/amount/positive"
next(a for s in steps for a in s["Assertions"] if key in a["Checks"])["Checks"].remove(key)
steps[-1]["Assertions"][0]["Checks"].append(key)
gaps = [c for c in validate(misplaced, 1)["concrete"]["cases"] if c["missing"]]
assert len(gaps) == 1 and key in gaps[0]["missing"][0]

invalid = copy.deepcopy(data)
next(t for t in invalid if t["Id"] == "B-01")["Calls"][1]["Sources"][0]["Call"] = 3
assert "error" in validate(invalid, 1, strict=False)
for name, value in (("Initialize", True), ("Clean", True)):
    invalid = copy.deepcopy(data)
    next(t for t in invalid if t["Id"] == "B-01")["Calls"][1][name] = value
    assert "error" in validate(invalid, 1, strict=False)
invalid = copy.deepcopy(data)
invalid[0]["Fingerprint"] = "old"
assert "error" in validate(invalid, 1, strict=False)
subprocess.run([*cli, "export", model, "--definitions", definitions, "-o", folder / "purchase.html"], check=True)
print("Purchase: 11 complete cases, partial coverage, read-only, repetition, validation, input and freshness checks passed")
