# bizspec

業務をモデルとして記述し、「このシステムで業務が回ることを、どこまで確かめれば十分と言えるか」を決定論的に測るためのツールセットです。

> 状態：フェーズ1実装（構造検証・開発モードライブUI・単一HTML配布出力）
> C#（.NET 10+）による CLI（`validate` / `serve` / `export` / `export-tests`）を実装し、`spec/` に置いた bizspec 自身の論理モデル（SSOT）に対して動作を確認しています。

## 使い方

使用するツールのバージョンとタスクは [mise.toml](mise.toml) で定義しています。

```bash
# 必要なツール（.NET / Node.js / Python）の導入
mise install

# 論理モデル（SSOT）の構造検証
mise run spec:validate

# 開発モード起動（YAML変更のリアルタイム反映＋UIからの軽微な文言書き戻し）
mise run spec:serve

# 配布用・単一自己完結HTMLの書き出し（1ファイルで共有可能）
mise run spec:export

# システムシナリオを抽象テストケースの CSV（out/test-cases.csv）に書き出す
mise run spec:tests

# 自己モデルの画面イメージをライブ UI から撮り直す（package.json で固定した playwright-cli を導入して使う）
mise run spec:screens

# テスト実行
mise run test

# CI 相当の一括検証（ビルド・テスト・検証・書き出し）
mise run ci
```

## 構成

モデルは論理モデルと実装ビューからなります。

- 論理モデル：ビジネスレイヤーとシステムレイヤーで、業務とシステムの振る舞いを記述します。
- 実装ビュー：論理モデルをBPMNとUMLの図として表します。

文書やテストケースはモデルから導きます。詳しくは [概念モデル](docs/concept-model.md) を参照してください。

## ucspecとの関係

[ucspec](https://github.com/nuitsjp/ucspec) はユースケースごとに状態遷移モデル・シナリオ・網羅率を扱うCLIです。bizspecは業務全体を扱い、ucspecを内包します。

## 文書

| 文書 | 内容 |
|---|---|
| [目的と保証範囲](docs/purpose.md) | 何のためのツールか、何を保証しないか |
| [概念モデル](docs/concept-model.md) | 概念の定義、構造の規則 |
| [概念モデルの図](docs/concept-overview/bizspec-concept-overview.html) | 構想時のクラス図と、経費精算を題材にした仕様書の記述例。`mise run docs:overview` で生成する |
| [決定記録](docs/decisions.md) | 決定とその理由、採用しなかった案 |
| [未決事項](docs/open-issues.md) | これから決める事項 |
| [モデルの記述形式](docs/model-format.md) | 論理モデル（SSOT）のファイル分割・参照規約・YAMLスキーマ |
| [モデルの記述・検証・保存](docs/model-validation.md) | JSON Schemaの適用、エディター補完、経路解釈、保存時の検証と競合検出 |
| [レビューチェックリスト](docs/review-checklist.md) | 仕様書・記述例・概念モデル図の点検項目 |
| [bizspec自身の論理モデル](spec/bizspec.yaml) | bizspecの記述形式で作成したbizspec自身のSSOT |

文書の中で、決定していない事項には【提案】【未決】と書いています。表記のないものは決定済みです。
