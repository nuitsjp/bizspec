# bizspec リポジトリー指針

- 仕様書・記述例・概念モデル図を作成、変更、またはレビューするときは、[docs/review-checklist.md](docs/review-checklist.md) を確認し、該当する観点に漏れがないか点検すること。
- 新たに見つかった設計・記述上のチェックポイントがあれば、[docs/review-checklist.md](docs/review-checklist.md) へ追記することを検討すること。
- 設計上の決定を追加・変更する場合は [docs/decisions.md](docs/decisions.md) のルール（既存項目を書き換えず新しいADRを追加する）に従うこと。
- [docs/concept-overview/bizspec-concept-overview.html](docs/concept-overview/bizspec-concept-overview.html) は生成物なので直接編集せず、[docs/concept-overview/template.html](docs/concept-overview/template.html)・[docs/concept-overview/gen.js](docs/concept-overview/gen.js)・[docs/concept-overview/ex.py](docs/concept-overview/ex.py)・[docs/concept-overview/sysex.py](docs/concept-overview/sysex.py) を編集して [docs/concept-overview/build.sh](docs/concept-overview/build.sh) の手順（`gen.js` → `ex.py` → `sysex.py`）で再生成すること。
- 「正本」という用語は使わないこと。意図に応じて具体的な用語を使い分けること（例：単一の情報源を指す場合は「SSOT」と記載する）。
- ドキュメント・仕様書・`spec/` 配下の日本語本文・PR の説明文・コミットメッセージを書いたり直したりするときは、常に `yomiyasu` スキル（[.agents/skills/yomiyasu/SKILL.md](.agents/skills/yomiyasu/SKILL.md)）で推敲すること。コードを直したあとの作業報告には使わなくてかまわない。
