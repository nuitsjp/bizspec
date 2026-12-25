"""Project the reviewed concrete cases and exercise both positive and negative controls."""
import copy
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

cli = ["dotnet", "src/BizSpec.Cli/bin/Release/net10.0/bizspec.dll"]
project = ["dotnet", "run", "-c", "Release", "--project", "tests/Specifications", "--"]


def validate(model, tests, code):
    with tempfile.TemporaryDirectory() as temp:
        file = Path(temp) / "cases.json"
        file.write_text(json.dumps(tests, ensure_ascii=False), encoding="utf-8")
        result = subprocess.run([*cli, "validate", model, "--strict", "--json", "--definitions", file],
                                stdout=subprocess.PIPE)
        if result.returncode != code:
            raise RuntimeError(result.stdout.decode())
        return json.loads(result.stdout)


def check(model, count, *args):
    result = subprocess.run([*project, model, *args], stdout=subprocess.PIPE)
    output = result.stdout.decode()
    print(output, end="")
    result.check_returncode()
    folder = Path("out") / Path(model).name
    definitions = folder / "definitions.json"
    data = json.loads(definitions.read_bytes())
    full = validate(model, data, 0)
    assert full["coverage"]["complete"] and full["concrete"]["complete"]
    assert full["concrete"]["covered"] == full["concrete"]["total"] == count
    assert len(data) == len({t["CaseId"] for t in data}) == count
    if args:
        selection, = [Path(line) for line in output.splitlines() if line.endswith("selection.json")]
        runs = [json.loads((selection.parent / path).read_bytes())
                for path in json.loads(selection.read_bytes())["records"]]
        assert len(runs) == 21 and all(run["status"] == "合格" for run in runs)
        report = (selection.parent / "report.html").read_text(encoding="utf-8")
        assert len(re.findall("<p>実行結果　合格　[^<]+　自動モード</p>", report)) == 21
        assert report.count("<p>実行結果　未実行</p>") == 41
        # Only the CLI cases ran. A complete pass here would incorrectly certify manual cases.
        verify = subprocess.run([*cli, "verify-tests", model, "--definitions", definitions, "--results", selection],
                                capture_output=True)
        assert verify.returncode == 1 and "対象=62, 合格=21, 失敗=0, スキップ=41, 未対応=0, 孤立=0, 重複=0, 再確認が必要=0" in verify.stderr.decode(), verify.stderr.decode()
    return data


def remove_check(model, data, scenario, index, key, condition):
    edited = copy.deepcopy(data)
    call = next(t for t in edited if t["Id"] == scenario)["Calls"][index]
    for step in call["Steps"]:
        groups = [a["Checks"] for a in step["Assertions"]]
        if "ManualChecks" in step:
            groups.append(step["ManualChecks"])
        for checks in groups:
            if key in checks:
                checks.remove(key)
    gaps = [case for case in validate(model, edited, 1)["concrete"]["cases"] if case["missing"]]
    assert len(gaps) == 1 and gaps[0]["id"].endswith("/" + scenario[2:]), gaps
    assert any(condition in missing for missing in gaps[0]["missing"]), gaps


def check_guided(model, tests):
    # Test the recorder with scripted input in isolation. Never publish these as order test results.
    runner = Path("tests/Specifications/bin/Release/net10.0/Specifications.dll").resolve()
    with tempfile.TemporaryDirectory() as temp:
        shutil.copytree(model, Path(temp) / model)

        def simulate(text, expected, case="F-register-cancel"):
            result = subprocess.run(["dotnet", runner, model, "run", case], cwd=temp,
                                    input=text.encode(), capture_output=True)
            assert result.returncode == (0 if expected == "合格" else 1), result.stderr.decode()
            selection, = [Path(line) for line in result.stdout.decode().splitlines() if line.endswith("selection.json")]
            record, = json.loads(selection.read_bytes())["records"]
            data = json.loads((selection.parent / record).read_bytes())
            assert data["status"] == expected and (selection.parent / "report.html").is_file()
            return data["calls"]

        simulate("q\n", "中断")
        simulate("ok 受注一覧を確認\n", "中断")
        failed, = simulate("ok 受注一覧を確認\nng 登録画面が開かない\n", "不合格")
        assert failed["steps"][0]["judgment"]["comment"] == "登録画面が開かない"
        assert failed["steps"][1]["status"] is None
        passed, = simulate("ok 準備\nok\nok 登録画面\nok 一覧に戻る\nok 件数は不変\n", "合格")
        assert passed["steps"][0]["judgment"]["comment"] == "登録画面"
        assert passed["output"] == "件数は不変"

        # The shipping step needs two outputs. The invoice branch must start from approval.
        key = "B-happy-manual-approved"
        calls = next(t for t in tests if t["Id"] == key)["Calls"]
        script = "".join("ok 準備\n" + "ok 操作\n" * len(call["Steps"]) + f"ok 値{i}\n"
                         for i, call in enumerate(calls, 1))
        record = simulate(script, "合格", key)
        assert record[3]["input"] == record[4]["input"] == "値1\n値2\n値3"
        assert record[5]["input"] == "値1\n値2\n値3\n値4\n値5"


def check_order_inputs(model, tests):
    # Changing a standalone example must not change the amount or the credit rule of a business case.
    runner = Path("tests/Specifications/bin/Release/net10.0/Specifications.dll").resolve()
    with tempfile.TemporaryDirectory() as temp:
        folder = Path(temp) / model
        shutil.copytree(model, folder)
        registration = folder / "systems/order-sys/use-cases/register-order.yaml"
        text = registration.read_text(encoding="utf-8")
        registration.write_text(text.replace("value: 100000 ", "value: 50000 ", 1)
                                 .replace("value: 500000 ", "value: 250000 ", 1), encoding="utf-8")
        subprocess.run(["dotnet", runner, model], cwd=temp, stdout=subprocess.PIPE, check=True)
        changed = json.loads((Path(temp) / "out/order-management/definitions.json").read_bytes())
        by_id = {t["Id"]: t for t in changed}
        assert "250000" in by_id["F-register-happy"]["Calls"][0]["Steps"][1]["Action"]
        for test in tests:
            if test["Id"].startswith("F-") and test["Id"] != "F-register-happy":
                assert by_id[test["Id"]] == test, test["Id"]
        registration, credit = by_id["B-happy-manual-approved"]["Calls"][:2]
        assert "1500000" in registration["Steps"][1]["Action"]
        assert credit["BoundValues"] == ["r2", "既存", "C-1001", "1500000"]


spec = check("spec", 62, "run-cli")
remove_check("spec", spec, "B-revise-business-after-review", -1, "post/coverage", "spec-agreed/pc-2")
remove_check("spec", spec, "B-revise-business-after-review", -2, "post/pc-2", "spec-agreed/pc-3")
remove_check("spec", spec, "F-compare-entry-routes", 0, "response/tr-open-suc/3", "response/tr-open-suc/3")

model = "examples/order-management"
orders = check(model, 20)
reversed_steps = copy.deepcopy(orders)
next(t for t in reversed_steps if t["Id"] == "F-register-validation-recovery")["Calls"][0]["Steps"].reverse()
assert any("遷移順" in missing for case in validate(model, reversed_steps, 1)["concrete"]["cases"]
           for missing in case["missing"])

combined = copy.deepcopy(orders)
steps = next(t for t in combined if t["Id"] == "B-stock-shortage-terminate")["Calls"][-1]["Steps"]
end_step = steps.pop(-2)
assert end_step["ManualChecks"] == ["end/pc-1"]
steps[-2]["ManualChecks"].extend(end_step["ManualChecks"])
assert validate(model, combined, 0)["concrete"]["complete"]
steps.append(end_step)
assert "重複" in validate(model, combined, 1)["error"]
check_guided(model, orders)
check_order_inputs(model, orders)
remove_check(model, orders, "B-happy-manual-approved", -1, "post/pc-1", "end-shipped/pc-1")
remove_check(model, orders, "B-stock-shortage-terminate", -1, "post/pc-2", "end-shortage/pc-4")
remove_check(model, orders, "F-register-validation-recovery", 0,
             "validation/tr-submit-err/1/total-amount/total-amount-positive", "total-amount-positive")
remove_check(model, orders, "F-new-under-100k", 0, "rule/credit-check/r3", "rule/credit-check/r3")

remove_check(model, orders, "B-shortage-after-approval", -1, "end/pc-3", "end-shortage/pc-3")
wrong = copy.deepcopy(orders)
ship = next(t for t in wrong if t["Id"] == "B-happy-manual-approved")["Calls"][-1]
assert [s["Call"] for s in ship["Sources"]] == [4, 5]
html = Path("out/example-order-management.html").read_text(encoding="utf-8")
assert "B-happy-manual-approved · 作業6 · 手作業" in html
assert "入力元　作業4（F-allocate-happy）、作業5（prepare-invoice-prepared）" in html
ship["Sources"].pop(0)
assert "error" in validate(model, wrong, 1)

wrong = copy.deepcopy(orders)
call = next(t for t in wrong if t["Id"] == "B-auto-credit-rejected")["Calls"][0]
call["Steps"][1]["Title"] = "中止"
gaps = [case for case in validate(model, wrong, 1)["concrete"]["cases"] if case["missing"]]
assert len(gaps) == 1 and "F-register-happy の手順構成" in gaps[0]["missing"][0], gaps

# Different credit rules can give the same outcome. The business scenario still needs its own rule.
wrong = copy.deepcopy(orders)
calls = next(t for t in wrong if t["Id"] == "B-happy-auto-approved")["Calls"]
other = next(t for t in wrong if t["Id"] == "F-new-under-100k")["Calls"][0]
calls[1].update({key: other[key] for key in ("Feature", "CaseId", "Fingerprint", "Steps")})
calls[2]["Sources"][0]["Feature"] = calls[3]["Sources"][0]["Feature"] = other["Feature"]
gaps = [case for case in validate(model, wrong, 1)["concrete"]["cases"] if case["missing"]]
assert len(gaps) == 1 and "credit-check/r1" in gaps[0]["missing"][0], gaps
print("82 concrete cases, 21 CLI executions and negative controls passed")
