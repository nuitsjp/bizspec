# bizspec

bizspecは、業務の流れをYAMLに書き、シナリオで確かめた範囲と、まだ確かめていない範囲を示すツールです。同じモデルから、図を含むHTML仕様書、テストケースのCSV、実テストの結果を記入するひな形を作れます。

## 受注から出荷までの流れで試す

.NET 10 SDK と Node.js 24 を用意し、このリポジトリーのルートで次のコマンドを実行します。

```bash
dotnet run --project tests/Specifications -c Release -- examples/order-management
dotnet run --project src/BizSpec.Cli -- export-tests examples/order-management -o out/orders.csv
```

1. 検証結果を確認します。20件のシナリオが通る遷移は38本です。連続する2本の組は対象外の2組を除いて34組すべてを確認しています。
2. `out/example-order-management.html` をブラウザーで開きます。「テスト」の一覧の「対象」から「在庫を引き当てる」を開き、在庫が足りる場合と不足する場合のシナリオで手順と期待結果を見比べます。
3. `out/orders.csv` で同じテストケースIDを探します。シナリオの各手順が1行ずつ並びます。

離れた分岐の組み合わせも調べるには、`export` に `--prime-paths` を付けます。受注例では「概要」の「長い経路」に「20 / 20」と表示されます。[シナリオを一つ外して違いを試す手順](docs/model-validation.md#長い経路を確認する)もあります。

[「概要」の表示例](spec/systems/bizspec-tool/ui/bizspec-cli-viewer/overview.png)は bizspec 自身の仕様書です。大きな図はドラッグや矢印キーで移動できます。「図全体」を押すと、図が表示枠に収まります。

### 仕様書を読む

| 章 | 確認できること |
|---|---|
| 概要 | 構造検証と網羅状況、実テストの合格件数、業務一覧と業務の全体像 |
| 業務 | 業務フロー、シナリオ、判断規則、関連システム |
| システム | システムごとのユースケース、シナリオ、画面遷移、画面仕様 |
| 業務データ | ビジネスオブジェクトと、それを使う業務、システム、画面項目、入力チェック、シナリオ |
| テスト | 全体の網羅状況、全テストケースの一覧と取り込んだ実テストの結果、対象外と省略の理由 |
| 確認事項 | 構造検証の指摘、シナリオで未確認の項目と経路候補、対象外と省略の理由、実テストの問題 |

シナリオごとの手順、期待結果、具体的なテスト仕様は「業務」と「システム」の各シナリオで確認できます。「テスト」の一覧からも同じシナリオを開けます。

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

配布用仕様書に実テスト結果を載せるには、`export` に `--results` を指定してください。前版からの変更を確認するには、前版のモデルディレクトリーを `--baseline` に指定します。各オプションは単独でも使えます。`--site` を付けると、画像と動画を別ファイルにして Web サーバーに置ける形で書き出します。[実テスト結果と前版比較を書き出す](docs/model-validation.md#実テスト結果と前版比較を書き出す)

`bizspec validate spec --definitions out/spec/definitions.json --baseline previous-spec --strict` は、前版の `previous-spec` にあったファイル、遷移、テストケースがなくなった場合も不合格にします。網羅率が100%のままでも、業務を丸ごと削除したことに気付けます。

## bizspec と受注管理の具体的なテスト仕様を読む

[テスト定義](tests/Specifications/)の C# には、準備するデータ、操作、期待結果、確認先を記述しています。モデルや定義を編集したら、リポジトリーのルートで該当するコマンドを実行します。テスト定義から JSON を作り、全件を厳格検証してから仕様書を書き出します。

```bash
dotnet run --project tests/Specifications -c Release -- spec
dotnet run --project tests/Specifications -c Release -- examples/order-management
```

| 対象 | 業務 | 機能 | 仕様書 | 具体的なテスト定義 |
|---|---:|---:|---|---|
| bizspec | 14 | 48 | `out/spec.html` | `out/spec/definitions.json` |
| 受注管理 | 8 | 12 | `out/example-order-management.html` | `out/order-management/definitions.json` |

「テスト」の一覧からシナリオを開き、手順と期待結果に続く「具体的なテスト仕様」を読みます。例えば受注管理の「上長承認後の在庫不足」では、商品 P-9001 を20個注文します。有効在庫は2個です。18個の不足が営業担当に届くことと、並行して作成していた帳票が中止されることを別々に確かめます。

### 実行して記録を残す

```bash
dotnet run --project tests/Specifications -c Release -- spec run-cli
dotnet run --project tests/Specifications -c Release -- spec run F-check-from-screen
dotnet run --project tests/Specifications -c Release -- examples/order-management run B-shortage-after-approval
```

最初のコマンドは、導入と結果照合の21件を自動実行します。テストごとに新しい作業場所を作ります。照合の入力には受注管理の架空の合否を使います。受注管理の実行記録としては扱いません。

残りの2行は、仕様書に載っている具体テスト ID を指定する例です。画面を確かめるときは、受注管理モデルのコピーをライブ画面で開きます。受注処理を確かめるときは、受注管理システムと在庫管理システムの検証環境が必要です。このリポジトリーには両システムの仕様が含まれます。注文や出荷はテスト用のデータで行ってください。

目視判定では、準備と手順を読み、実際に確かめた内容を `ok 受注番号 O-101、数量20` のように入力します。期待値と異なるときは `ng` の後に観測内容を記入します。`q` で中断できます。業務の途中では、受注番号や共有した版を次の作業に引き継ぎます。

実行ごとに作る `execution-*` フォルダーには、各テストの `record.json`、その回の記録を選んだ `selection.json`、結果付きの `report.html` が入ります。複数回の結果をまとめるには、採用する各記録の相対パスを `selection.json` の `records` に1件ずつ指定します。未実行のテストは合格に数えません。[検証と結果の照合](docs/model-validation.md#具体的なテスト仕様と実行記録)

## 備品購入で具体的なテスト仕様を確認する

[備品購入のモデル](examples/purchase/model/bizspec.yaml)には業務3件と機能8件のシナリオがあります。Windows でこのリポジトリーのルートから次のコマンドを実行すると、[テスト定義](examples/purchase/tests)を読み込み、画面操作の手順と期待値を含む仕様書を作れます。.NET 10 SDK、Node.js 24、Python 3.13 を使います。

```powershell
npm ci
dotnet build src/BizSpec.Cli -c Release
python scripts/check-purchase.py generate
```

`out/purchase/purchase.html` の「テスト」の一覧から「申請から承認まで」を開きます。手順13では、申請者が開いた明細を編集できないことを確認します。確認を削除すると、結果照会と、それを呼び出す業務3件に確認漏れが出ます。

Windows のデスクトップで `python scripts/run-purchase.py` を実行すると、テスト専用のデータベースを初期化し、画面操作を録画します。照合するのは今回の実行記録だけです。

`out/purchase/execution-*/purchase.html` を開くと、手順ごとに実測値と証跡を確認できます。画像と動画は HTML に埋め込まれるので、共有の前に画面に写った情報を確認してください。

仕様書を見ながらテストを実行し、過去の結果と比べるには、Windows 用のアプリを使います。

```powershell
dotnet build bizspec.windows.slnx -c Release
src/BizSpec.App/bin/Release/net10.0-windows/BizSpec.App.exe
```

「セットのファイルを開く…」で `examples/purchase.bizspec` を選びます。bizspec 自身は `bizspec.bizspec`、受注管理は `examples/order-management.bizspec` から開けます。

アプリの使い方と、別の WPF アプリのテストを書く手順は、[テストプロジェクトの作り方](docs/test-projects.md)を参照してください。

具体化の対象は全シナリオです。`validate` は `--definitions` で指定した JSON に具体的なテストがないケースと、必要な確認が欠けたケースを警告します。`--strict` では1件でも不足すれば終了コード1を返します。定義ファイルを指定しなかった場合は、対応を確認できないため全件を「未作成」と表示します。

## 別のリポジトリーで使う

[プレビュー版 0.1.0-preview.6](https://github.com/nuitsjp/bizspec/releases/tag/v0.1.0-preview.6) を、用途に合わせて導入します。

| 用途 | 導入するもの | 必要な環境 |
|---|---|---|
| モデルの検証と仕様書の書き出し | nuget.org の [BizSpec](https://www.nuget.org/packages/BizSpec)（.NET Tool） | .NET 10 SDK |
| 同上（.NET SDK を使わない場合） | `bizspec-0.1.0-preview.6-win-x64.zip` または `bizspec-0.1.0-preview.6-linux-x64.tar.gz` | Windows x64、Linux x64 |
| 仕様書を見ながらのテストの実行と履歴の確認 | `bizspec-app-0.1.0-preview.6-win-x64.zip` | Windows 11 x64、WebView2 ランタイム |
| WPF アプリのテストの作成 | nuget.org の [BizSpec.Testing](https://www.nuget.org/packages/BizSpec.Testing)、`BizSpec.Testing.Wpf`、`BizSpec.Testing.Capture` | .NET 10 SDK、Windows 11 22H2 以降、FFmpeg |

ダウンロードしたファイルは、同じ場所に置いた `SHA256SUMS` と照合します。Linux では `sha256sum --check --ignore-missing SHA256SUMS` を実行します。Windows では PowerShell の `Get-FileHash` で求めた値を、`SHA256SUMS` の該当行と比べます。

### アプリ

ZIP を展開して `BizSpec.App\BizSpec.App.exe` を起動し、仕様とテスト用プログラムのセットを選びます。.NET の導入は要りません。

- セットのファイル（`.bizspec`）がある製品では、「セットのファイルを開く…」で選びます。
- セットのファイルがない製品では、テスト用プログラムをビルドしてから「新しいセット…」で作ります。

一度開いたセットは「最近使ったセット」に並びます。

テスト結果は、既定では展開したフォルダーの `Share` に保存されます。新しいバージョンに入れ替えるときは `Share` を残すか、メニューの「結果の保存先…」で、製品ごとに別のフォルダーを選んでください。テスト用 exe の作り方とアプリの使い方は、[テストプロジェクトの作り方](docs/test-projects.md)で説明しています。

### CLI

ZIP または tar.gz を展開した場合は、そのディレクトリーで `./bizspec --version` を実行します。`bizspec 0.1.0-preview.6` と表示されたら、次の例の `dotnet bizspec` を実行ファイルのパスに置き換えて使えます。

.NET Tool としてバージョンを固定する場合は、導入先のリポジトリーのルートで次のコマンドを実行します。ツールマニフェストが既にあれば1行目は不要です。

```bash
dotnet new tool-manifest
dotnet tool install BizSpec --version 0.1.0-preview.6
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

`init` 直後は業務の流れやシナリオが未記入です。まず `validate spec` で構造を確認し、シナリオを記述した後に `validate spec --strict` で未確認の項目を調べます。別の環境では `dotnet tool restore` でツールを復元します。

`init` は既存のモデルを保持します。設定やスキーマが競合すると書き込みを始めず、該当箇所を知らせます。詳しくは[導入とスキーマ更新](docs/model-validation.md#導入とスキーマ更新)を参照してください。

## このリポジトリーでの開発・使い方

ソースからビルドするには .NET 10 SDK と Node.js 24 が必要です。ビルド時に npm で依存関係を導入し、ビューアーの JavaScript を生成します。ツールのバージョンとタスクは [mise.toml](mise.toml) で定義しています。

```bash
# 必要なツール（.NET / Node.js / Python）の導入
mise install

# bizspec のモデルと具体的なテスト仕様の厳格検証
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

## ライセンス

[MIT License](LICENSE) で公開しています。
