# モデルの記述・検証・保存

bizspecはYAMLの構造をJSON Schemaで検査し、モデル全体の参照や経路を意味検証で確かめます。どちらの検証もCLIの `validate`、`export`、開発サーバーの読み込みで使います。

## YAMLの構造検証

対応するモデル形式は `schema_version: "0.1"` です。JSON Schemaの規格にはDraft 2020-12を使います。モデル形式のバージョンとJSON Schemaの規格のバージョンは別です。

スキーマは [schemas/](../schemas/) にあります。ファイル種別ごとのスキーマから `common.schema.json` の共通定義を参照します。同じファイルをCLIにリソースとして組み込み、実行時のスキーマ取得にネットワーク接続を使いません。

| ファイル | スキーマ |
|---|---|
| `bizspec.yaml` | `manifest.schema.json` |
| `business/actors.yaml` | `actors.schema.json` |
| `business/objects.yaml` | `objects.schema.json` |
| `business/tasks/*.yaml` | `task.schema.json` |
| `business/use-cases/*.yaml` | `business-use-case.schema.json` |
| `systems/*/system.yaml` | `system.schema.json` |
| `systems/*/ui/*.yaml` | `ui.schema.json` |
| `systems/*/use-cases/*.yaml` | `system-use-case.schema.json` |
| `layouts/class-diagram.yaml` | `class-diagram.schema.json` |

必須項目、型、列挙値、配列の最小件数、未知のキーを検査します。ユーザーシステムユースケースとサービスシステムユースケースでは、`kind` に応じて必要な項目と使用できない項目を区別します。

任意項目は省略できます。`null` は許可しません。名前やIDなどの必須文字列には空白だけの値を許可せず、任意の説明文には空文字列を許可します。配列の最小件数はスキーマに記載します。

YAMLをC#のモデルクラスへ変換する前に検証するため、省略と明示的な空値を区別できます。診断には対象ファイルと項目の位置を表示します。参照先の存在、IDの一意性、ファイル名とIDの一致、シナリオの実行可能性は、読み込み後の意味検証で確かめます。

表示用レイアウトの不正は警告として扱います。論理モデルにエラーがなければ文書を生成できます。

## エディターでの補完と検証

このリポジトリーをVS Codeで開き、推奨拡張機能のYAML（Red Hat）をインストールします。[設定](../.vscode/settings.json) の `yaml.schemas` でファイル種別とスキーマを関連付けています。

次の手順で補完と診断を確認できます。

1. `spec/business/tasks/` のYAMLを開き、`kind:` の値で補完を実行します。`user`、`service`、`manual` が候補になります。
2. 一時的に `kind: human` と書き、問題として表示されることを確認します。
3. 変更を戻し、`dotnet run --project src/BizSpec.Cli -- validate spec` でも検証します。

別のリポジトリーで使う場合は、`schemas/` とエディターの関連付け設定をコピーし、スキーマへのパスを合わせます。YAML Language Serverに対応する他のエディターでも、同じスキーマを関連付けられます。設定方法は [YAML Language Serverの説明](https://github.com/redhat-developer/yaml-language-server#associating-schemas) を参照してください。

## 経路の解釈

ビジネスシナリオではトークンの実行結果を検証、網羅率計算、図の強調表示で共有します。並列処理の遷移の組は、記述順の隣接ではなく因果関係で数えます。各枝が完了するまで合流後の処理へ進めません。

サービス処理と画面遷移には、それぞれの意味に沿った規則を使います。図の座標や色は描画処理が扱います。

## 保存時の検証と競合

開発モードでは画面を生成した時点のファイル情報を保存要求と照合します。IDEなどで変更されたファイルへの保存は拒否し、最新の内容を確認してから編集し直せるようにします。

テキストの変更は保存候補をモデル全体の検証に通してから書き込みます。任意項目を追加する場合も、編集対象外の値やコメントを保持します。レイアウトは専用の構造検証を行い、論理モデルの不正と分けて扱います。検証や競合判定で保存を拒否した場合は、元のファイルを保持します。

## 代表モデルのテスト

自分自身のモデルである `spec/` に加え、小さな独立モデルで分岐、並列処理、複数システム、共有画面、再試行、状態変化、任意項目を確認します。検証の成否に加え、診断箇所、網羅対象の集合と件数、生成文書に必要な情報、保存後に保持される内容をテストします。

テストは `dotnet test bizspec.slnx` で実行できます。これらのテストはbizspecの実装が記述規則に従うことを確認します。利用者の業務モデルの妥当性は、生成文書を読んだ人が判断します。
