#!/usr/bin/env python3
"""リポジトリー内の文書・仕様モデルに .yomiyasu-words/flag.txt の見直す語が含まれていないかを検査する。"""

from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parent.parent
FLAG_FILE = ROOT / ".yomiyasu-words" / "flag.txt"


def load_flags() -> list[tuple[str, str]]:
    flags: list[tuple[str, str]] = []
    for raw in FLAG_FILE.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t", 1)
        word = parts[0].strip()
        suggestion = parts[1].strip() if len(parts) > 1 else ""
        if word:
            flags.append((word, suggestion))
    return flags


def iter_target_files() -> list[Path]:
    targets: list[Path] = []
    readme = ROOT / "README.md"
    if readme.is_file():
        targets.append(readme)
    for folder, pattern in (("docs", "*.md"), ("spec", "*.yaml"), ("examples", "*.yaml"), ("schemas", "*.json")):
        base = ROOT / folder
        if base.is_dir():
            targets.extend(sorted(base.rglob(pattern)))
    return targets


def main() -> int:
    flags = load_flags()
    hits: list[str] = []
    for path in iter_target_files():
        rel = path.relative_to(ROOT).as_posix()
        for line_no, line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
            for word, suggestion in flags:
                if word in line:
                    hint = f"（推奨: {suggestion}）" if suggestion else ""
                    hits.append(f"{rel}:{line_no}: 「{word}」が含まれています{hint}")

    if hits:
        for h in hits:
            print(h, file=sys.stderr)
        print(f"用語検査失敗: {len(hits)} 件の見直す語が見つかりました。", file=sys.stderr)
        return 1

    print(f"用語検査合格: {len(iter_target_files())} ファイルを検査しました。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
