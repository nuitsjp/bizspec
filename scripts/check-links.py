#!/usr/bin/env python3
"""README.md と docs/ の Markdown の相対リンクを検査する。"""

from __future__ import annotations

import argparse
import html
import re
import sys
import unicodedata
from collections import Counter
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import unquote, urlsplit


FENCE_RE = re.compile(r"^\s{0,3}(`{3,}|~{3,})")
HEADING_RE = re.compile(r"^\s{0,3}(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$")
SETEXT_RE = re.compile(r"^\s{0,3}(=+|-+)[ \t]*$")
ANCHOR_RE = re.compile(
    r"\b(?:id|name)\s*=\s*(?:(\"|')(.*?)\1|([^\s\"'=<>`]+))",
    re.IGNORECASE,
)
INLINE_LINK_RE = re.compile(r"!?\[[^\]\n]*\]\(\s*(<[^>\n]*>|[^\s)\n]+)(?:\s+[^)]*)?\)")
REFERENCE_DEFINITION_RE = re.compile(
    r"^\s{0,3}\[([^\]\n]+)\]:\s*(<[^>\n]*>|\S+)(?:\s+.*)?$"
)
REFERENCE_LINK_RE = re.compile(r"!?\[([^\]\n]+)\]\[([^\]\n]*)\]")
REFERENCE_SHORTCUT_RE = re.compile(r"(?<![!\\])\[([^\]\n]+)\](?![\[(])")


@dataclass(frozen=True)
class Link:
    line: int
    target: str


@dataclass(frozen=True)
class Issue:
    path: str
    line: int
    message: str


def target_from_capture(value: str) -> str:
    value = value.strip()
    if len(value) >= 2 and value[0] == "<" and value[-1] == ">":
        return value[1:-1].strip()
    return value


def mask_inline_code(line: str) -> str:
    """インラインコードを空白に置き換え、行番号と列位置を保つ。"""
    result = list(line)
    index = 0
    while index < len(line):
        if line[index] != "`":
            index += 1
            continue
        end = index
        while end < len(line) and line[end] == "`":
            end += 1
        fence = line[index:end]
        close = line.find(fence, end)
        if close < 0:
            index = end
            continue
        for position in range(index, close + len(fence)):
            result[position] = " "
        index = close + len(fence)
    return "".join(result)


def visible_lines(text: str) -> list[str]:
    """コードフェンス内を空白にした本文を返す。"""
    visible: list[str] = []
    fence_char: str | None = None
    for line in text.splitlines():
        match = FENCE_RE.match(line)
        if match:
            marker = match.group(1)[0]
            if fence_char is None:
                fence_char = marker
            elif marker == fence_char:
                fence_char = None
            visible.append("")
        elif fence_char is not None:
            visible.append("")
        else:
            visible.append(line)
    return visible


def github_slug(text: str) -> str:
    """GitHub の見出しアンカーに合わせた slug を作る。"""
    text = re.sub(r"\s+\{#[^}]+\}\s*$", "", text)
    text = re.sub(r"!\[([^]]*)\]\([^)]*\)", r"\1", text)
    text = re.sub(r"\[([^]]+)\]\([^)]*\)", r"\1", text)
    text = re.sub(r"<[^>]+>", "", text)
    text = text.replace("`", "")
    text = html.unescape(text).strip().lower()
    # GitHub は句読点と記号を除去する。ASCII のハイフンとアンダースコアは
    # 既存の見出しアンカーと同じく残し、日本語の句読点もカテゴリで扱う。
    text = "".join(
        character
        for character in text
        if character in "-_"
        or not unicodedata.category(character).startswith(("P", "S"))
    )
    return re.sub(r"\s+", "-", text)


def collect_anchors(text: str) -> set[str]:
    lines = visible_lines(text)
    anchors: set[str] = set()
    used_slugs: Counter[str] = Counter()
    for index, line in enumerate(lines):
        for match in ANCHOR_RE.finditer(line):
            value = match.group(2) if match.group(1) else match.group(3)
            anchors.add(unquote(value))

        heading = HEADING_RE.match(line)
        if heading:
            raw = heading.group(2)
            explicit = re.search(r"\{#([^}]+)\}\s*$", raw)
            if explicit:
                anchors.add(unquote(explicit.group(1)))
            base = github_slug(raw)
        elif index + 1 < len(lines) and line.strip() and SETEXT_RE.match(lines[index + 1]):
            base = github_slug(line.strip())
        else:
            continue

        if not base:
            continue
        suffix = used_slugs[base]
        anchors.add(base if suffix == 0 else f"{base}-{suffix}")
        used_slugs[base] += 1
    return anchors


def collect_links(text: str) -> list[Link]:
    lines = visible_lines(text)
    definitions: dict[str, str] = {}
    for line in lines:
        definition = REFERENCE_DEFINITION_RE.match(line)
        if definition:
            definitions[definition.group(1).strip().casefold()] = target_from_capture(
                definition.group(2)
            )

    links: list[Link] = []
    for line_number, line in enumerate(lines, start=1):
        masked = mask_inline_code(line)
        for match in INLINE_LINK_RE.finditer(masked):
            links.append(Link(line_number, target_from_capture(match.group(1))))
        for match in REFERENCE_LINK_RE.finditer(masked):
            key = (match.group(2) or match.group(1)).strip().casefold()
            if key in definitions:
                links.append(Link(line_number, definitions[key]))
        if REFERENCE_DEFINITION_RE.match(line):
            continue
        for match in REFERENCE_SHORTCUT_RE.finditer(masked):
            key = match.group(1).strip().casefold()
            if key in definitions:
                links.append(Link(line_number, definitions[key]))
    return links


def is_external(target: str) -> bool:
    parsed = urlsplit(target)
    return bool(parsed.scheme or parsed.netloc or target.startswith("//"))


def check_file(root: Path, source: Path, anchors_by_file: dict[Path, set[str]]) -> list[Issue]:
    issues: list[Issue] = []
    text = source.read_text(encoding="utf-8")
    source_rel = source.relative_to(root).as_posix()
    for link in collect_links(text):
        target = unquote(link.target.strip())
        if not target or is_external(target):
            continue

        parsed = urlsplit(target)
        fragment = parsed.fragment
        relative = parsed.path
        target_path = source if not relative else source.parent / relative
        try:
            resolved = target_path.resolve(strict=False)
            resolved.relative_to(root.resolve())
        except ValueError:
            issues.append(Issue(source_rel, link.line, f"リンク先がリポジトリー外です: {target}"))
            continue

        if not resolved.exists():
            issues.append(Issue(source_rel, link.line, f"リンク先ファイルがありません: {target}"))
            continue
        if fragment and resolved.suffix.lower() == ".md":
            anchors = anchors_by_file.get(resolved)
            if anchors is None:
                anchors = collect_anchors(resolved.read_text(encoding="utf-8"))
                anchors_by_file[resolved] = anchors
            normalized = unquote(fragment)
            if normalized not in anchors and normalized.casefold() not in {a.casefold() for a in anchors}:
                issues.append(
                    Issue(source_rel, link.line, f"見出しアンカーがありません: {target}")
                )
    return issues


def iter_targets(root: Path) -> list[Path]:
    targets: list[Path] = []
    readme = root / "README.md"
    if readme.is_file():
        targets.append(readme)
    docs = root / "docs"
    if docs.is_dir():
        targets.extend(sorted(path for path in docs.rglob("*.md") if path.is_file()))
    return targets


def main() -> int:
    parser = argparse.ArgumentParser(description="README.md と docs/ の Markdown リンクを検査します。")
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parent.parent)
    args = parser.parse_args()
    root = args.root.resolve()
    targets = iter_targets(root)
    if not targets:
        print("リンク検査失敗: README.md または docs/ の Markdown がありません。", file=sys.stderr)
        return 1

    anchors_by_file = {
        path.resolve(): collect_anchors(path.read_text(encoding="utf-8"))
        for path in targets
    }
    issues: list[Issue] = []
    for source in targets:
        issues.extend(check_file(root, source, anchors_by_file))

    if issues:
        for issue in issues:
            print(f"{issue.path}:{issue.line}: {issue.message}", file=sys.stderr)
        print(f"リンク検査失敗: {len(issues)} 件", file=sys.stderr)
        return 1

    print(f"リンク検査合格: {len(targets)} ファイルを検査しました。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
