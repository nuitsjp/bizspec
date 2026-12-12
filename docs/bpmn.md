# BPMN 図を作成する

bizspec はビジネスユースケースとマニュアル作業の内部手順から BPMN 図を作ります。図形や矢印の位置を指定するファイルは `layouts/bpmn.yaml` です。別の会社とのメッセージのやり取りやタイマーなどを図で説明するには、`business/bpmn/` に BPMN の定義を追加します。

## 受注管理の例を開く

リポジトリーのルートで次のコマンドを実行します。

```bash
dotnet run --project src/BizSpec.Cli -- serve examples/order-management
```

「ビジネス」の「集荷依頼と受付通知（BPMN）」を開きます。倉庫が運送会社に集荷を依頼した後、受付通知が届いた場合と、届かずに30分経過した場合の流れを確認できます。

図の実線の矢印は倉庫内の処理順、破線の矢印は会社間のメッセージ、点線の矢印は出荷台帳への書き込みを表します。

[集荷依頼の定義](../examples/order-management/business/bpmn/shipping.yaml)と[図の配置](../examples/order-management/layouts/bpmn.yaml)を別々に変更できます。配置ファイルで `send` の `x` を変えて保存すると、同じページに変更が反映されます。図中の座標はすべて図の左上が原点です。プールやサブプロセスの中でも原点は変わりません。

## 既存の業務フローの位置を指定する

`layouts/bpmn.yaml` の `views` に図ごとの位置を書きます。指定を省いた部分は自動配置です。シナリオで経路を強調する場合にも同じ位置を使います。

| 図 | `views` のキー | 図形と線の指定に使う ID |
|---|---|---|
| ビジネスユースケース | `use-cases/<ユースケースID>` | 節点と遷移の ID |
| マニュアル作業の内部手順 | `tasks/<作業ID>` | `process` 内の節点と遷移の ID |
| 追加した BPMN 図 | `diagrams/<定義ID>/<図のルートID>` | BPMN の要素の ID |

[受注取消の例](model-format.md#layoutsbpmnyaml)では作業、始点、終点の位置と1本の矢印の経路を指定しています。

- `nodes` の `x` と `y` は図形を囲む枠の左上です。横幅を `w`、高さを `h` で指定できます。単位は拡大・縮小する前の SVG と同じです。
- `gateways` は業務フローの変換時に補う排他ゲートウェイの配置です。作業結果が複数ある作業、または入力が複数ある並行分岐の節点 ID を使います。
- `edges` の `points` は始点と終点を含む2点以上の座標です。節点を移動しても、指定した座標は固定されます。
- 図形と線の `label_pos` はラベルの中心です。ラベルの左上が図の外に出ないように指定してください。XML に保存する際に位置を検査します。

位置を固定したら、線が別の図形を横切っていないか、作業が正しいレーン内にあるかを確認してください。実線に付いた「!」はシナリオで未確認の遷移です。図の「未確認を強調」で確認済みの経路を薄く表示できます。

## BPMN 図を追加する

`business/bpmn/<定義ID>.yaml` を作ります。定義 ID は英小文字で始め、英小文字と数字からなる語をハイフンでつなぎます。ファイル名から拡張子を除いた部分が `id` です。

各要素の ID は英字かアンダースコアで始め、続く文字には英数字、アンダースコア、ピリオド、ハイフンを使えます。同じ定義ファイル内では別のプロセスの中でも ID が重複しないようにします。

次の例を `business/bpmn/review.yaml` として保存すると、承認が必要な場合だけ審査を行う図ができます。

```yaml
id: review
name: 申請の審査
processes:
  - id: approval
    name: 審査の要否
    nodes:
      - { id: start, kind: start }
      - { id: choice, kind: exclusive, default_flow: skip }
      - { id: check, kind: user_task, name: 申請を審査する }
      - { id: finish, kind: end, name: 手続き完了 }
    flows:
      - { id: begin, from: start, to: choice }
      - { id: assess, from: choice, to: check, name: 要審査, condition: "approvalRequired" }
      - { id: skip, from: choice, to: finish, name: 審査不要 }
      - { id: reviewed, from: check, to: finish }
```

図のルートはコラボレーション、または参加者から参照されていないプロセスです。折り畳んだサブプロセスの内部は同じページの別の図に表示します。上の例では `diagrams/review/approval` が配置のキーになります。

`target_namespace` にはXMLで使う名前空間を指定します。省略時は `urn:bizspec:bpmn` です。プロセスのレーン集合にIDを付けるには `lane_set_id`、子レーンの集合には `child_lane_set_id` を使います。サブプロセスの `body` にもプロセスと同じように `lanes`、`nodes`、`flows` を書けます。`body` 自体にはIDを付けません。

追加した図の `nodes` にはプール、レーン、注釈、データの ID も使えます。次の表示設定は座標を省いても有効です。

- `nodes` で `expanded: false` を指定するとサブプロセスを折り畳みます。`marker_visible: false` は排他ゲートウェイの×印を消す指定です。
- `edges` のメッセージフローに `message_visible_kind` を指定すると線の中点に封筒を描きます。`initiating` は白、`non_initiating` は塗りつぶしです。

### BPMN 2.0.2 の対応範囲

[OMG BPMN 2.0.2 の表2.1と表2.2](https://www.omg.org/spec/BPMN/2.0.2/PDF#page=33)にある Descriptive と Analytic を対象にしています。次の表は要素の種類と、[YAML スキーマ](../schemas/bpmn-model.schema.json)で使う名前との対応です。各要素に `id`、名前に `name`、説明に `documentation` を使います。

| 規格の区分 | 要素 | YAML での指定 |
|---|---|---|
| Descriptive | 参加者、プール、レーン | `collaborations[].participants` から `process_ref` でプロセスを参照します。参照を省くとプールの内部を表示しません。`processes[].lanes` は `children` で階層を作り、節点の `lane` で所属を示します。 |
| Descriptive | タスク、呼び出し、サブプロセス | `kind` に `task`、`user_task`、`service_task`、`call_activity`、`sub_process` を指定します。呼び出し先は `called_element`、内部手順は `body` に書きます。既存のマニュアル作業には `manual_task` を使います。 |
| Descriptive | 排他・並列ゲートウェイ、シーケンスフロー | `exclusive`、`parallel` を使います。`flows` で `from` と `to` を結びます。線の `kind` を省くと `sequence` になります。 |
| Descriptive | メッセージフロー | `collaborations[].flows` で `kind: message` を指定し、異なる参加者を結びます。 |
| Descriptive | データ、注釈、グループ | `data_object_reference` は `data_object`、`data_store` は `data_stores`、`group` は `categories[].values` の ID を `reference` で参照します。注釈（`annotation`）の本文は `name` に書きます。コラボレーション全体に付ける注釈やグループは `artifacts` に書きます。 |
| Descriptive | 関連とデータ関連 | `association` の向きは `direction` で `none`、`one`、`both` を選びます。`data_association` はデータと作業やイベントを結び、XML 出力時に入出力の要素を作ります。 |
| Descriptive | 開始と終了 | `start`、`end` を使い、必要に応じて `event` を指定します。開始には `message` と `timer`、終了には `message` と `terminate` を指定できます。 |
| Analytic | 送受信、ループ、複数インスタンス | `send_task`、`receive_task` を使います。アクティビティの `loop` には `standard`、`sequential`、`parallel` を指定できます。 |
| Analytic | 包括・イベントベースゲートウェイ、条件と既定の経路 | `inclusive`、`event_based` を使います。排他・包括ゲートウェイから出る線に `condition`、ゲートウェイに `default_flow` を指定します。イベントベースの分岐先は受信タスクまたは中間捕捉イベントです。 |
| Analytic | メッセージとイベントの参照先 | `messages`、`signals`、`errors`、`escalations` に定義します。節点からは `reference`、メッセージフローからは `message_ref` を使います。 |

Analytic では次のイベントも指定できます。タイマーの値、条件式、リンク名は `expression` に書きます。タイマーの種別（`timer`）は `duration`、`date`、`cycle` のいずれかです。境界イベントは `attached_to` に取り付け先の ID を書き、処理を中断しない場合は `cancel_activity: false` を指定します。

| 位置 | `kind` | 追加で指定できる `event` |
|---|---|---|
| 開始 | `start` | `signal`、`conditional` |
| 終了 | `end` | `signal`、`error`、`escalation` |
| 中間捕捉 | `catch` | `message`、`timer`、`signal`、`conditional`、`link` |
| 中間送出 | `throw` | `message`、`signal`、`escalation`、`link` |
| 境界 | `boundary` | `message`、`timer`、`signal`、`conditional`、中断する `error`、中断しない `escalation` |

同じ階層には開始イベントと終了イベントを両方置くか、両方を省略します。埋め込みサブプロセスの開始イベントにはトリガーを付けません。追加図の検証では参照先、接続できる要素、イベントとゲートウェイの組み合わせなどを調べます。

条件式の評価、タイマーの発火、メッセージの配送などを実行する機能はありません。業務のシナリオと網羅率はビジネスユースケースとマニュアル作業の内部手順から求めます。追加図の線や、図に補ったゲートウェイの線は数えません。追加図だけのモデルは `validate` で検証します。`--strict` での網羅判定にはシナリオと遷移が必要です。

### データの入出力や再利用する作業を表す

表2.1と表2.2の範囲に加えて、次の記法も使えます。

- プロセスの入力は `data_input`、出力は `data_output` です。最上位のプロセスの `nodes` に書きます。たとえば申請の審査では入力を「申請」、出力を「審査結果」とします。入力から作業へ、作業から出力へ `data_association` を引きます。業務ルールに従って判定する作業には `business_rule_task` を使えます。
- データの型は `item_definitions` に定義し、データやデータストアの `item_subject_ref` で型の ID を参照します。外部の型を使う場合は型の名前を `structure_ref`、名前空間を `structure_namespace` に書きます。物品を表す型には `physical: true` を指定します。
- データの状態を `data_state` に書くと、名前の後ろに `[受付済]` のように表示します。複数件のデータを表すには型、データオブジェクト、プロセスの入出力に `is_collection: true` を指定できます。データオブジェクトや入出力に指定すると図に縦線が3本付きます。
- 複数のプロセスから呼び出すタスクは `global_tasks` に定義します。`kind` は `task`、`manual_task`、`user_task` のいずれかです。`user_task` には `implementation` も指定できます。`call_activity` の `called_element` にタスクの ID を書くと、その種類の記号を表示します。プロセスの ID を書くと、折り畳んだ図では「＋」が付きます。
- 作業から出る線にも `condition` を指定できます。どの条件にも当てはまらないときに通る線は、作業の `default_flow` で指定します。境界の `escalation` では `cancel_activity: true` で作業を中断することもできます。

## BPMN XML と SVG を書き出す

次の例では最初に業務フローをまとめて出力し、次に集荷依頼の追加図を別のファイルに出力します。最後のコマンドで集荷依頼の XML を SVG に描画します。

```bash
dotnet run --project src/BizSpec.Cli -- export-bpmn examples/order-management -o out/orders.bpmn
dotnet run --project src/BizSpec.Cli -- export-bpmn examples/order-management --definitions shipping -o out/shipping.bpmn
dotnet run --project src/BizSpec.Cli -- render-bpmn out/shipping.bpmn -o out/shipping.svg
```

`export-bpmn` は業務フローと呼び出し先の独立プロセスを1つのファイルに保存します。`--definitions` に指定するのは追加図の定義 ID です。

`render-bpmn` で複数の図を含む XML を指定した場合は、表示された図の ID から1つを選び、`--diagram <ID>` を付けて実行します。図の定義がない XML ではプロセスとコラボレーションを自動配置します。

XML の読み書きには同梱の [BPMN 2.0 の XML スキーマ](../src/BizSpec.Bpmn/Interchange/Schemas/)を使います。図形の枠、線の折れ点、ラベルの位置の保存形式は [BPMN Diagram Interchange（DI）](https://www.omg.org/spec/BPMN/2.0.2/PDF#page=397) です。DI に `BPMNLabel` がない場合はその名前を表示せず、要素があって位置を省略した場合は自動で配置します。ラベルの枠があれば、明示した改行を保ちながら枠に合わせて文字を折り返します。

### 交換時の注意点

- 表2.2の `eventGatewayType` は XML スキーマに従ってイベントベースゲートウェイに指定します。YAML では `instantiate: true` でプロセスを開始し、`parallel_events: true` で並列型を選びます。包括ゲートウェイにはこの属性を出力しません。
- 関連、データ関連、グループの名前と定義全体の説明は、標準スキーマに同じ用途の属性がないため `urn:bizspec:bpmn:extensions` の拡張属性に保存します。ほかのツールではこの情報が表示されないことがあります。
- 1つのプロセスで使えるレーン集合は1つです。子レーンで階層を表せます。同じプロセスに複数のレーン集合を並べた XML は読み込めません。
- 外部モデルの参照は `imports` の `namespace`、`location`、`import_type` に保存します。bizspec は参照先のファイルを読み込みません。プロセスの入出力を XML に書き出すときは、入力を1つの `inputSet`、出力を1つの `outputSet` にまとめます。
- トランザクション、補償、イベントサブプロセス、コレオグラフィーは対象外です。他製品の拡張属性や、実行に必要な設定の保持は保証しません。XML から bizspec の業務シナリオやテストケースを復元する機能はありません。

## モジュールを単体で検証する

[BizSpec.Bpmn](../src/BizSpec.Bpmn/) は [業務モデルの変換処理](../src/BizSpec.Core/Generation/BpmnMapper.cs) から独立しています。`BpmnValidator.Validate` でモデルを検証し、`BpmnAutoLayout.CreateAll` で図を作ります。`BpmnRenderer.Render` の戻り値は単独で表示できる SVG です。`BpmnFile.Load` と `BpmnFile.Save` は XML スキーマとモデルを検証します。

```bash
dotnet test tests/BizSpec.Bpmn.Tests
dotnet test tests/BizSpec.Tests --filter FullyQualifiedName~Bpmn
```

[単体テスト](../tests/BizSpec.Bpmn.Tests/)で接続規則、座標、SVG の記号、XML の読み書きとスキーマ検証を確認します。[結合テスト](../tests/BizSpec.Tests/BpmnIntegrationTests.cs)で業務フローからの変換、シナリオの強調、追加図と網羅率の分離、CLI の出力を確認します。
