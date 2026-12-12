# bizspec

bizspecは、業務の流れをYAMLに書き、シナリオで確かめた範囲と、まだ確かめていない範囲を示すツールです。同じモデルから、図を含むHTML仕様書、テストケースのCSV、実テストの結果を記入するひな形を作れます。

## 受注から出荷までの流れで試す

.NET 10 SDK と Node.js 24 を用意し、このリポジトリーのルートで次のコマンドを実行します。

```bash
dotnet run --project src/BizSpec.Cli -- validate examples/order-management --strict
dotnet run --project src/BizSpec.Cli -- export examples/order-management -o out/orders.html
dotnet run --project src/BizSpec.Cli -- export-tests examples/order-management -o out/orders.csv
```

1. 検証結果を確認します。20件のシナリオが通る遷移は38本です。連続する2本の組は対象外の2組を除いて34組すべてを確認しています。
2. `out/orders.html` をブラウザーで開きます。「テスト」から「在庫を引き当てる」を選び、在庫が足りる場合と不足する場合の手順と期待結果を見比べます。
3. `out/orders.csv` で同じテストケースIDを探します。シナリオの各手順が1行ずつ並びます。

離れた分岐の組み合わせも調べるには、`export` に `--prime-paths` を付けます。受注例では「概要」の「長い経路」に「20 / 20」と表示されます。[シナリオを一つ外して違いを試す手順](docs/model-validation.md#長い経路を確認する)もあります。

[「概要」の表示例](spec/systems/bizspec-tool/ui/bizspec-cli-viewer/overview.png)は bizspec 自身の仕様書です。大きな図はドラッグや矢印キーで移動できます。「図全体」を押すと、図が表示枠に収まります。

### 仕様書を読む

| 章 | 確認できること |
|---|---|
| 概要 | 構造検証と網羅状況、実テストの合格件数、業務一覧と業務の全体像 |
| 業務 | 業務フロー、シナリオ、判断規則、関連システム、テスト |
| システム | システムごとのユースケース、画面遷移、画面仕様 |
| 業務データ | ビジネスオブジェクトと、それを使う業務、システム、画面項目、入力チェック、シナリオ、テスト |
| テスト | シナリオごとの手順と期待結果、取り込んだ実テストの結果 |
| 確認事項 | 構造検証の指摘、シナリオで未確認の項目と経路候補、対象外と省略の理由、実テストの問題 |

上部の検索欄では仕様とテストの本文を検索し、結果から該当箇所を開けます。

「業務」のフローでシナリオを選ぶと、経路と手順が連動します。2つのシナリオを比べるには、比較対象も選んでください。共通する経路と各シナリオだけが通る経路を図で区別できます。ミニマップで表示位置を変え、「次の未確認」でまだシナリオが通っていない遷移へ移動できます。

画面仕様では画像上の印から画面項目の詳細を開けます。印の位置は[画面イメージの配置](docs/model-format.md#layoutsscreensyaml)で指定します。

### BPMN図を調整する

「業務」で「集荷依頼と受付通知（BPMN）」を開くと、倉庫と運送会社のやり取りを確認できます。図の配置は自動です。位置を固定したい図形や矢印があれば、[配置ファイル](examples/order-management/layouts/bpmn.yaml)に座標を指定します。

`export-bpmn` で図をBPMN XMLに書き出し、`render-bpmn` でXMLからSVGを作れます。コマンドの例と対応する記法は[「BPMN図を作成する」](docs/bpmn.md)を参照してください。

### UML図を取り出す

`export-uml` でユースケース図、クラス図、ステートマシン図、アクティビティ図をXMIに保存できます。XMIから図を1枚選んでSVGにするには `render-uml` を使います。[受注登録の画面遷移を取り出す例](docs/uml.md)を参照してください。

### 確認漏れを見つける

[在庫引当の定義](examples/order-management/systems/inventory-sys/use-cases/allocate-stock.yaml) の末尾には、在庫不足に備えたシナリオ `allocate-shortage` があります。`examples/order-management` を `out/orders-model` にコピーし、コピーからこのシナリオだけを取り除いて実行します。

```bash
dotnet run --project src/BizSpec.Cli -- validate out/orders-model --strict --suggest
```

欠品を記録する経路の遷移2本が未確認になります。終了コードは1です。候補には、追加するシナリオの経路と作業結果が表示されます。業務上起こり得るなら、入力や期待結果を確かめてシナリオを戻します。対象外にできる項目と、その理由の書き方は[モデルの記述形式](docs/model-format.md)を参照してください。

### 実テストの結果を突き合わせる

```bash
dotnet run --project src/BizSpec.Cli -- export-results-template examples/order-management -o out/results.json
dotnet run --project src/BizSpec.Cli -- verify-tests examples/order-management --results examples/results/order-management-passed.json
dotnet run --project src/BizSpec.Cli -- verify-tests examples/order-management --results examples/results/order-management-mixed.csv
```

[合格例のJSON](examples/results/order-management-passed.json) と[不合格例のCSV](examples/results/order-management-mixed.csv) は架空の結果です。合格例では20件すべてが合格し、終了コードは0です。不合格例では失敗と未実行が各1件あり、終了コード1を返します。

作成した `out/results.json` の `status` に実テストの合否を記入し、`--results` にそのファイルを指定します。初期値は全件 `skipped` です。ひな形の出力先には新しいファイル名を指定してください。

JSON と CSV の実テスト結果には実行したテスト仕様を識別する `fingerprint` が必要です。テストケース ID が同じでも、現在の仕様と `fingerprint` が異なる結果は再確認が必要になり、突き合わせは不合格になります。詳しくは[実テストとの突き合わせ](docs/model-validation.md#実テストとの突き合わせ)を参照してください。

配布用仕様書に実テスト結果を載せるには、`export` に `--results` を指定してください。前版からの変更を確認するには、前版のモデルディレクトリーを `--baseline` に指定します。各オプションは単独でも使えます。[実テスト結果と前版比較を書き出す](docs/model-validation.md#実テスト結果と前版比較を書き出す)

`bizspec validate spec --baseline previous-spec --strict` は、前版の `previous-spec` にあったファイル、遷移、テストケースがなくなった場合も不合格にします。網羅率が100%のままでも、業務を丸ごと削除したことに気付けます。

## 別のリポジトリーで使う

[プレビュー版 0.1.0-preview.1](https://github.com/nuitsjp/bizspec/releases/tag/v0.1.0-preview.1) から、使うファイルと `SHA256SUMS` をダウンロードします。ファイルを置いたディレクトリーでハッシュ値を照合してください。

| 環境 | ダウンロードするファイル | 確認方法 |
|---|---|---|
| Windows x64 | `bizspec-0.1.0-preview.1-win-x64.zip` | PowerShellの `Get-FileHash` でファイルのSHA-256を求め、`SHA256SUMS` の該当行と比較します。 |
| Linux x64 | `bizspec-0.1.0-preview.1-linux-x64.tar.gz` | `sha256sum --check --ignore-missing SHA256SUMS` で対象のファイルが `OK` になることを確認します。 |
| .NET 10 SDK | `BizSpec.0.1.0-preview.1.nupkg` | 上記のうち、使用しているOSの方法で確認します。 |

ZIPまたはtar.gzを展開した場合は、そのディレクトリーで `./bizspec --version` を実行します。`bizspec 0.1.0-preview.1` と表示されたら、次の例の `dotnet bizspec` を実行ファイルのパスに置き換えて使えます。.NET SDKとNode.jsは不要です。

.NET 10 SDKでバージョンを固定する場合は、導入先のリポジトリーに `packages/` を作って `.nupkg` を置き、ルートで次のコマンドを実行します。ツールマニフェストが既にあれば1行目は不要です。

```bash
dotnet new tool-manifest
dotnet tool install BizSpec --source ./packages --version 0.1.0-preview.1
dotnet bizspec --version

# 最小の論理モデル雛形・JSON Schema・VS Code 設定をまとめて作成する
dotnet bizspec init

# 作成したモデルの構造を検証する
dotnet bizspec validate spec
# モデルの記述後にライブ画面で確認し、終了したら仕様書を書き出す
dotnet bizspec serve spec
dotnet bizspec export spec -o out/spec.html
dotnet bizspec export-tests spec -o out/test-cases.csv
dotnet bizspec export-results-template spec -o out/test-results.json

# 実テストの結果を記入してから突き合わせる
dotnet bizspec verify-tests spec --results out/test-results.json

# バージョンアップ後に JSON Schema だけ最新化する場合
dotnet bizspec export-schemas -o schemas
```

`init` 直後は業務の流れやシナリオが未記入です。まず `validate spec` で構造を確認し、シナリオを記述した後に `validate spec --strict` で未確認の項目を調べます。別の環境でツールを復元するには、同じパッケージを `packages/` に置いて `dotnet tool restore --add-source ./packages` を実行します。

`init` は既存のモデルを保持します。設定やスキーマが競合すると書き込みを始めず、該当箇所を知らせます。詳しくは[導入とスキーマ更新](docs/model-validation.md#導入とスキーマ更新)を参照してください。

## このリポジトリーでの開発・使い方

ソースからビルドするには .NET 10 SDK と Node.js 24 が必要です。ビルド時に npm で依存関係を導入し、ビューアーの JavaScript を生成します。ツールのバージョンとタスクは [mise.toml](mise.toml) で定義しています。

```bash
# 必要なツール（.NET / Node.js / Python）の導入
mise install

# 論理モデル（SSOT）の構造検証
mise run spec:validate

# 開発モード起動（YAML変更のリアルタイム反映＋UIからの軽微な文言書き戻し）
mise run spec:serve

# 配布用・単一自己完結HTMLの書き出し（1ファイルで共有可能）
mise run spec:export

# マニュアル作業を含む全シナリオをテストケースのCSV（out/test-cases.csv）に書き出す
mise run spec:tests

# 実業務の参考モデル（examples/order-management）をライブ開発モードで起動する
mise run example:serve

# 自己モデルの画面イメージをライブ UI から撮り直す（package.json で固定した playwright-cli を導入して使う）
mise run spec:screens

# .NET Tool パッケージ（out/nupkg/BizSpec.*.nupkg）を生成する
mise run pack

# テスト実行
mise run test

# 文書とモデルの用語や、文書内のリンクを検査する
mise run docs:check

# ビルド、テスト、2つのモデルの検証、書き出し、文書の検査をまとめて実行する
mise run ci

# 個別にワークフロー、ブラウザーの操作、パッケージの動作を確認する
mise run lint:actions
mise run test:browser
mise run test:package

# シナリオ数、作業を共有する業務数、継承関係を変え、条件ごとに3回測る
mise run benchmark
```

検証の終了コードとJSONの読み方は[モデルの記述・検証・保存](docs/model-validation.md)で説明しています。計測の手順と結果は[性能の測り方](docs/model-validation.md#性能の測り方)を参照してください。

## 構成

モデルは論理モデルと実装ビューからなります。

- 論理モデル：ビジネスレイヤーとシステムレイヤーで、業務とシステムの振る舞いを記述します。
- 実装ビュー：論理モデルをBPMNとUMLの図として表します。

文書やテストケースはモデルから導きます。詳しくは [概念モデル](docs/concept-model.md) を参照してください。

## ucspecとの関係

[ucspec](https://github.com/nuitsjp/ucspec) はユースケースごとに状態遷移モデル・シナリオ・網羅率を扱うCLIです。bizspecは業務全体を扱い、その中でシステムごとの状態遷移とシナリオを評価します。

## 文書

| 文書 | 内容 |
|---|---|
| [目的と保証範囲](docs/purpose.md) | 何のためのツールか、何を保証しないか |
| [概念モデル](docs/concept-model.md) | 構成方針、実装ビューとの対応、構造と網羅の規則 |
| [決定記録](docs/decisions.md) | 決定とその理由、採用しなかった案 |
| [検討事項と結論](docs/open-issues.md) | 過去の論点と、それぞれの判断を記録した文書 |
| [モデルの記述形式](docs/model-format.md) | 論理モデル（SSOT）のファイル分割・参照規約・YAMLスキーマ |
| [BPMN図を作成する](docs/bpmn.md) | 座標の指定、BPMN 2.0.2の対応範囲、XMLとSVGの出力、モジュールのテスト |
| [UML図を取り出す](docs/uml.md) | UML 2.5.1で使う記法、図のID、XMIとSVGの出力、.NETからの利用方法 |
| [モデルの記述・検証・保存](docs/model-validation.md) | JSON Schemaの適用、エディター補完、経路解釈、保存時の検証と競合検出 |
| [レビューチェックリスト](docs/review-checklist.md) | 仕様書・モデル・図の点検項目 |
| [bizspec自身の論理モデル](spec/bizspec.yaml) | bizspecの記述形式で作成したbizspec自身のSSOT（概念の定義・クラス図・仕様書記述例） |
| [法人受注・出荷管理の参考モデル](examples/order-management/bizspec.yaml) | 決定表・並列処理の全体終了・画面入力チェック・複数システムを含む実業務の参考モデル |

文書の中で、決定していない事項には【提案】【未決】と書いています。表記のないものは決定済みです。
