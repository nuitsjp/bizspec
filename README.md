# bizspec

業務をモデルとして記述し、「このシステムで業務が回ることを、どこまで確かめれば十分と言えるか」を決定論的に測るためのツールセットです。

> 状態：フェーズ1実装（構造検証・開発モードライブUI・単一HTML配布出力・抽象テストケース書き出し・実テスト結果突合・外部リポジトリー導入）
> C#（.NET 10+）による CLI（`init` / `export-schemas` / `validate` / `serve` / `export` / `export-tests` / `verify-tests`）を実装し、`spec/` の自己記述モデルおよび `examples/order-management/` の実業務参考モデルに対して動作を確認しています。

## 別のリポジトリーで使う

.NET 10 SDK が入っている環境では、.NET Tool（パッケージ ID `BizSpec`）として導入できます。

```bash
# ローカルツールとして導入する場合
dotnet new tool-manifest
dotnet tool install BizSpec

# 最小の論理モデル雛形・JSON Schema・VS Code 設定をまとめて作成する
dotnet bizspec init

# 構造検証・仕様書生成・実テスト結果突合
dotnet bizspec validate spec
dotnet bizspec serve spec
dotnet bizspec export spec -o out/spec.html
dotnet bizspec export-tests spec -o out/test-cases.csv
dotnet bizspec verify-tests spec --results test-results.json

# バージョンアップ後に JSON Schema だけ最新化する場合
dotnet bizspec export-schemas -o schemas
```

.NET SDK を使わない環境では GitHub Releases の自己完結バイナリ（`win-x64` / `linux-x64` / `osx-arm64`）から `bizspec` を直接実行できます。

## このリポジトリーでの開発・使い方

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

# ビジネスとシステムのシナリオを抽象テストケースの CSV（out/test-cases.csv）に書き出す
mise run spec:tests

# 実業務の参考モデル（examples/order-management）をライブ開発モードで起動する
mise run example:serve

# 自己モデルの画面イメージをライブ UI から撮り直す（package.json で固定した playwright-cli を導入して使う）
mise run spec:screens

# .NET Tool パッケージ（out/nupkg/BizSpec.*.nupkg）を生成する
mise run pack

# テスト実行
mise run test

# 文書とモデルの禁止用語チェック
mise run docs:check

# CI 相当の一括検証（ビルド・テスト・検証・書き出し・用語チェック）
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
| [概念モデル](docs/concept-model.md) | 構成方針、実装ビューとの対応、構造と網羅の規則 |
| [決定記録](docs/decisions.md) | 決定とその理由、採用しなかった案 |
| [未決事項](docs/open-issues.md) | これから決める事項 |
| [モデルの記述形式](docs/model-format.md) | 論理モデル（SSOT）のファイル分割・参照規約・YAMLスキーマ |
| [モデルの記述・検証・保存](docs/model-validation.md) | JSON Schemaの適用、エディター補完、経路解釈、保存時の検証と競合検出 |
| [レビューチェックリスト](docs/review-checklist.md) | 仕様書・モデル・図の点検項目 |
| [bizspec自身の論理モデル](spec/bizspec.yaml) | bizspecの記述形式で作成したbizspec自身のSSOT（概念の定義・クラス図・仕様書記述例） |
| [法人受注・出荷管理の参考モデル](examples/order-management/bizspec.yaml) | 決定表・並列処理の全体終了・画面入力チェック・複数システムを含む実業務の参考モデル |

文書の中で、決定していない事項には【提案】【未決】と書いています。表記のないものは決定済みです。
