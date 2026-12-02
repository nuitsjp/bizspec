# bizspec リポジトリー指針

- 仕様書・記述例・概念モデル図を作成、変更、またはレビューするときは、[docs/review-checklist.md](docs/review-checklist.md) を確認し、該当する観点に漏れがないか点検すること。
- 新たに見つかった設計・記述上のチェックポイントがあれば、[docs/review-checklist.md](docs/review-checklist.md) へ追記することを検討すること。
- 設計上の決定を追加・変更する場合は [docs/decisions.md](docs/decisions.md) のルール（既存項目を書き換えず新しいADRを追加する）に従うこと。
- [model/bizspec-concept-overview.html](model/bizspec-concept-overview.html) は生成物なので直接編集せず、[model/template.html](model/template.html)・[model/gen.js](model/gen.js)・[model/ex.py](model/ex.py)・[model/sysex.py](model/sysex.py) を編集して [model/build.sh](model/build.sh) の手順（`gen.js` → `ex.py` → `sysex.py`）で再生成すること。
