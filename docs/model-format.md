# モデルの記述形式

論理モデル（SSOT）の物理ファイル構成・参照規約・YAML スキーマの定義です（[ADR-28](decisions.md#adr-28-論理モデルをssotとし物理ファイルは分割してコンテキストを絞れる構造にする)、[ADR-30](decisions.md#adr-30-論理モデルはyamlで記述し作業ユースケース単位のファイル分割とファイル名一致の論理id参照を採用する)）。

モデル形式0.1の機械可読な記述規則は [schemas/](../schemas/) にあります。必須項目、空値、種別ごとの構造はスキーマで検査します。適用方法と意味検証との分担は [モデルの記述・検証・保存](model-validation.md) を参照してください。

## 1. ディレクトリー構成

```text
<model-root>/
  bizspec.yaml                        # ルートマニフェスト
  business/
    actors.yaml                       # アクター定義
    objects.yaml                      # ビジネスオブジェクト定義
    tasks/
      <task-id>.yaml                  # 作業定義（1作業 = 1ファイル）
    use-cases/
      <buc-id>.yaml                   # ビジネスユースケース（1 BUC = 1ファイル）
    bpmn/                             # 省略可（業務の説明に使う追加のBPMN図）
      <definition-id>.yaml            # プロセスとコラボレーションの定義
  systems/
    <system-id>/
      system.yaml                     # システム定義（id はディレクトリー名と一致）
      ui/
        <ui-id>.yaml                  # ユーザーインターフェース（画面・画面遷移）
        <ui-id>/                      # 省略可（画面仕様を置くディレクトリー）
          <screen-id>.yaml            # 画面仕様（1画面 = 1ファイル）
          <screen-id>.png             # 省略可（画面イメージ。PNG / JPEG / GIF / WebP / SVG）
      use-cases/
        <suc-id>.yaml                 # システムユースケース（1 UC = 1ファイル）
  layouts/                            # 省略可（実装ビュー用の手動レイアウト定義）
    class-diagram.yaml                # クラス図のノード座標・配線指定（未指定時は自動レイアウト）
    bpmn.yaml                         # BPMN図の節点、接続線、ラベルの位置
    screens.yaml                      # 画面イメージ上で画面項目を指す位置
```

## 2. 参照と命名の規約

- 文字コード・拡張子: UTF-8（BOM なし）、改行 LF、モデルファイルの拡張子は小文字の `.yaml` とする（`.yml` や大文字の `.YAML` は読み込みエラーとする）。
- 論理 ID: 小文字英数字とハイフン（kebab-case、例：`validate-model`）。遷移 ID も `t1` のような連番ではなくシナリオの `path` を読んだだけで流れが伝わる意味のある名前（例：`start-design`、`revise-business`）を使うことを推奨する。
- 一意性: 種別（actor / object / task / business-use-case / system / ui / system-use-case）ごとに論理モデル全体で一意とする。遷移 ID・節点 ID・シナリオ ID・画面項目 ID・メッセージ ID は所属ファイル内で一意とする。画面項目 ID は入れ子の深さによらず画面仕様のファイル内で一意とする。
- ファイル名・ディレクトリー名一致: 1ファイル1定義のファイル（`tasks/`、`use-cases/`、`ui/`、`ui/<ui-id>/`）では拡張子を除いたファイル名と `id` を一致させ、`systems/<system-id>/system.yaml` では親ディレクトリー名と `id` を一致させる。画面仕様のディレクトリー名は同じ `ui/` にあるユーザーインターフェースの `id` と一致させる。
- 参照方式: 相対パスではなく論理 ID で参照する。ユーザーユースケースの `ui` は同一システム内のユーザーインターフェースを指す。

## 3. ファイル種別ごとのスキーマ（ビジネスレイヤー）

### `bizspec.yaml`

```yaml
schema_version: "0.1"
name: <対象プロジェクト名>
summary: <対象プロジェクトの概要>      # 省略可
```

### `business/actors.yaml`

```yaml
actors:
  - id: <actor-id>
    name: <表示名>
    role: <役割の説明>                # 省略可
```

### `business/objects.yaml`

```yaml
objects:
  - id: <object-id>
    name: <表示名>
    group: <グループ名>                # 省略可（クラス図のパッケージ枠）
    stereotype: <ステレオタイプ>       # 省略可（例: abstract）
    description: <説明>               # 省略可
    attributes:                       # 省略可（合意に要る主要属性）
      - name: <属性名>
        type: <型>                    # 省略可
        description: <説明>           # 省略可
    extends: <parent-object-id>       # 省略可（継承先のビジネスオブジェクト ID）
    relations:                        # 省略可（他ビジネスオブジェクトとの関係）
      - to: <target-object-id>
        kind: association | composition | aggregation | dependency
        label: <関係名>               # 省略可
        multiplicity: <多重度>        # 省略可（例: "0..*", "1"）
```

### `business/tasks/<task-id>.yaml`

```yaml
id: <task-id>
name: <作業名>
kind: user | service | manual
actor: <actor-id>
summary: <概要>                       # 省略可
preconditions:                        # 省略可
  - <事前条件>
objects:                              # 省略可
  - object: <object-id>
    access: [create | read | update]
decision_table:                       # 省略可（判断規則の決定表。ADR-64）
  conditions: [<条件名>, ...]         # 1件以上必須
  rules:                              # 1件以上必須
    - id: <rule-id>                   # 作業内で一意
      when: [<条件値>, ...]           # conditions と同じ件数
      outcome: <outcome-id>           # この作業の outcomes のいずれか
      excluded: <対象外にする理由>     # 省略可（シナリオで確かめない理由）
outcomes:                             # 1件以上必須
  - id: <outcome-id>
    name: <作業結果名>
    postconditions:                   # 省略可（システムユースケースとテスト仕様へ自動反映。ADR-62）
      - id: <同じ作業結果の中で一意のID>
        text: <事後条件>
process:                              # 省略可（kind: manual のみ指定可。独立 BPMN プロセス。ADR-69）
  nodes:                              # 2件以上必須（start / end / action / decision / merge。end の outcome は親 outcomes と 1 対 1）
    - id: <node-id>
      kind: start | end | action | decision | merge
      name: <処理名・分岐名>
      description: <処理の説明>
      outcome: <outcome-id>           # kind: end のとき必須
  transitions:                        # 1件以上必須
    - id: <transition-id>
      from: <node-id>
      guard: <条件>                   # from が kind: decision のとき必須
      to: <node-id>
  excluded_pairs:                     # 省略可
    - first: <transition-id>
      second: <transition-id>
      reason: <対象外とする合意理由>
  scenarios:                          # 省略可（テストケース ID は business/tasks/<task-id>/<scenario-id>）
    - id: <scenario-id>
      name: <シナリオ名>
      purpose: <目的>                 # 省略可
      preconditions: [<事前条件>, ...] # 省略可
      rules: [<rule-id>, ...]         # 省略可
      path: [<transition-id>, ...]
      outcome: <outcome-id>
      expected: <期待結果>            # 省略可
```

### `business/use-cases/<buc-id>.yaml`

```yaml
id: <buc-id>
name: <ビジネスユースケース名>
summary: <概要>                       # 省略可
trigger: <きっかけ>                   # 省略可
preconditions:                        # 省略可
  - <事前条件>

nodes:
  - id: <node-id>
    kind: start | end | fork | join | task
    task: <task-id>                   # kind: task のとき必須（1 BUC 内で重複不可）、それ以外は不可
    name: <終点名>                    # kind: end のとき必須、それ以外は不可
    terminate: true | false           # kind: end のとき任意（true で BPMN 終了イベント・全体終了。ADR-65）、それ以外は不可
    postconditions:                   # kind: end のとき任意、それ以外は不可
      - id: <同じ終点の中で一意のID>
        text: <事後条件>

transitions:
  - id: <transition-id>
    from: <node-id>
    outcome: <outcome-id>             # from が kind: task のとき必須、それ以外は不可
    to: <node-id>

excluded_pairs:                       # 省略可（連続する2遷移のうち意図的にシナリオ化しない組と理由）
  - first: <transition-id>
    second: <transition-id>           # first の遷移先と second の遷移元が接続していること
    reason: <対象外とする合意理由>     # 必須

scenarios:                            # 省略可
  - id: <scenario-id>
    name: <シナリオ名>
    purpose: <目的>                   # 省略可
    preconditions:                    # 省略可
      - <事前条件>
    rules:                            # 省略可（このシナリオで確認する判断規則。ADR-64）
      - task: <task-id>
        rule: <rule-id>
    path: [<transition-id>, ...]      # 静的モデル上で連続する遷移 ID 列（1件以上必須、手順表を自動導出）
    evidence:
      - end: <終点ID>
        condition: <終点の事後条件ID>
        transition: <作業から出る遷移ID>
        occurrence: 1                 # この遷移が経路に現れる回数を1から数える
        check: <作業結果の事後条件ID>
    expected: <期待結果>              # 省略可
```

業務の終点に事後条件があるときは、各条件をどの作業結果で確かめるかを `evidence` に書きます。同じ条件に複数の確認先を指定した場合は、すべての確認が必要です。未記入の条件は具体化の検査で不足として示します。経路に存在しない遷移や出現回数、未定義の条件を指定すると構造エラーになります。

在庫不足のように並行作業を中止して業務全体が終わる場合、その場で初めて確認できる条件があります。`terminate: true` の終点に直接入る作業の遷移では、`check` に `end/` と終点の事後条件 ID を書けます。例えば次の2行で、受注の処理状態と帳票準備の中止を分けて確認します。

```yaml
evidence:
  - { end: end-shortage, condition: pc-2, transition: t-stock-shortage, occurrence: 1, check: pc-1 }
  - { end: end-shortage, condition: pc-3, transition: t-stock-shortage, occurrence: 1, check: end/pc-3 }
```

1行目は在庫引当の作業結果にある `pc-1` を参照します。2行目は業務の終点にある `pc-3` を直接確認します。具体テストではそれぞれの手順に `post/pc-1` と `end/pc-3` を指定します。[受注管理の記述例](../examples/order-management/business/use-cases/order-fulfillment.yaml)

### `business/bpmn/<definition-id>.yaml`

参加者間のメッセージやタイマーなど、業務の説明に使うBPMN図を追加できます。ファイル名から拡張子を除いた部分を `id` に指定し、`processes` にプロセス、`collaborations` に参加者とそのやり取りを書きます。少なくとも一方に1件以上の定義が必要です。

この図は業務シナリオの経路や網羅率の計算には使いません。記述例と記法の一覧は[「BPMN図を作成する」](bpmn.md)にあります。

## 4. ファイル種別ごとのスキーマ（システムレイヤー）

### `systems/<system-id>/system.yaml`

```yaml
id: <system-id>                       # 親ディレクトリー名と一致
name: <システム名>
summary: <システムの概要>             # 省略可
```

### `systems/<system-id>/ui/<ui-id>.yaml`

```yaml
id: <ui-id>
name: <ユーザーインターフェース名>
description: <説明>                   # 省略可
initial_screen: <screen-id>

screens:                              # 1件以上必須
  - id: <screen-id>
    name: <画面名>
    description: <画面の説明>         # 省略可

transitions:
  - id: <transition-id>
    from: <screen-id> | "*"           # "*" は複合状態の内部遷移（to: "*"）またはローカル遷移（to: <screen-id>）
    event: <アクターの操作・イベント>  # 必要に応じ [ガード] を含める
    effect: <システムの振る舞い>       # 省略可（指定時は図上に「event / effect」で描画）
    to: <screen-id> | "*"             # to: "*" は from: "*" の内部遷移のみ指定可
    no_operation_item: <操作の画面項目を持たない理由>  # 省略可（外部操作や自動更新など画面項目がない理由。ADR-60）

excluded_pairs:                       # 省略可（UI 全体の画面間連続2遷移のうち意図的にシナリオ化しない組と理由。ADR-57）
  - first: <transition-id>
    second: <transition-id>           # first.to == second.from を満たす画面間遷移同士の組
    reason: <対象外とする合意理由>     # 必須
```

### `systems/<system-id>/ui/<ui-id>/<screen-id>.yaml`（画面仕様）

画面ごとの詳細設計です（[ADR-43](decisions.md#adr-43-画面仕様を画面ごとのファイルに詳細設計の水準で記述する)）。画面の名前と説明、画面遷移はユーザーインターフェースのファイルに書きます。画面イメージは同じディレクトリーの画像ファイルを指します。配布用の単一HTMLにはデータURIとして埋め込み、開発モードではローカルサーバーから配信します（[ADR-44](decisions.md#adr-44-画面イメージを画像ファイルで持ちhtmlに埋め込む)、[ADR-55](decisions.md#adr-55-開発モードでは画面イメージをローカルサーバーから配信する)）。画像上の位置から画面項目を開けるようにするには、[画面イメージの配置](#layoutsscreensyaml)に位置を指定します。

```yaml
id: <screen-id>                       # ユーザーインターフェースの画面 ID（ファイル名と一致）
image: <file-name>                    # 省略可（同じディレクトリーの画像。拡張子は png / jpg / jpeg / gif / webp / svg）

items:                                # 1件以上必須（画面項目。記述順に表示）
  - id: <item-id>
    name: <項目名>
    kind: input | display | action   # 入力 / 表示 / 操作
    control: <コントロール>           # 省略可（例: テキストボックス、ボタン、表）
    object: <object-id>               # 省略可（対応するビジネスオブジェクト）
    attribute: <属性名>               # 省略可（object の属性。継承元の属性も指定可。指定時は object 必須）
    type: <型>                        # 省略可
    length: <桁>                      # 省略可（1以上の整数、または "10,2" のような文字列）
    required: true | false            # kind: input のときだけ指定可
    initial: <初期値>                 # 省略可
    validations:                      # kind: input のときだけ指定可（1件以上）
      - id: <validation-id>           # 画面項目の中で一意（シナリオの入力値から指す）
        rule: <チェックの内容>
        message: <message-id>         # 省略可（違反時に表示するメッセージ）
        excluded: <対象外にする理由>   # 省略可（シナリオで確かめない理由。入力チェック確認の対象外になる）
    transitions: [<ui-transition-id>, ...]  # kind: action のときだけ指定可（起こす画面遷移。1件以上・重複不可）
    submits: true                     # kind: action のとき、画面の必須項目に入力例があるか確認する
    no_transition: <画面遷移を起こさない理由>  # kind: action のときだけ指定可（画面遷移として扱わない局所操作の理由。ADR-60）
    description: <説明>               # 省略可
    items:                            # 省略可（子の画面項目。表の列やまとまり）
      - ...

messages:                             # 省略可
  - id: <message-id>
    text: <文言>
    condition: <表示条件>             # 省略可
```

### `systems/<system-id>/use-cases/<suc-id>.yaml`（サービスユースケース）

```yaml
id: <suc-id>
kind: service
refines: <service-task-id>            # 対応するサービス作業 ID（1対1）
name: <サービスユースケース名>
summary: <概要>                       # 省略可
trigger: <きっかけ>                   # 省略可
preconditions:                        # 省略可
  - <事前条件>
objects:                              # 省略可
  - object: <object-id>
    usage: <このユースケースでの使い方>  # 省略可

nodes:
  - id: <node-id>
    kind: start | end | action | decision | merge
    name: <処理名・分岐名>            # kind: action のとき必須、kind: decision のとき任意、それ以外は不可
    description: <処理の説明>         # kind: action のとき必須（空白のみ不可）、それ以外は不可
    outcome: <outcome-id>             # kind: end のとき必須（refines 先作業の作業結果）、それ以外は不可

transitions:
  - id: <transition-id>
    from: <node-id>
    guard: <条件>                     # from が kind: decision のとき必須、それ以外は不可
    to: <node-id>

excluded_pairs:                       # 省略可（連続する2遷移のうち意図的にシナリオ化しない組と理由）
  - first: <transition-id>
    second: <transition-id>
    reason: <対象外とする合意理由>

scenarios:                            # 省略可
  - id: <scenario-id>
    name: <シナリオ名>
    purpose: <目的>                   # 省略可
    preconditions:                    # 省略可
      - <事前条件>
    outcome: <outcome-id>             # 終わり方（refines 先作業の作業結果）
    rules: [<rule-id>, ...]           # 省略可（refines 先作業の decision_table で確認する判断規則。ADR-64）
    path: [<transition-id>, ...]      # 静的モデル上で連続する処理遷移 ID 列（1件以上必須、手順表を自動導出）
    expected: <期待結果>              # 省略可
```

### `systems/<system-id>/use-cases/<suc-id>.yaml`（ユーザーユースケース）

```yaml
id: <suc-id>
kind: user
refines: <user-task-id>               # 対応するユーザー作業 ID（1対1）
ui: <ui-id>                           # 参照するユーザーインターフェース ID
name: <ユーザーユースケース名>
summary: <概要>                       # 省略可
trigger: <きっかけ>                   # 省略可
preconditions:                        # 省略可
  - <事前条件>
objects:                              # 省略可
  - object: <object-id>
    usage: <このユースケースでの使い方>  # 省略可
scope: [<ui-transition-id>, ...]      # 対象 UI の画面遷移 ID の集合（1件以上・重複不可）
entry: <ui-transition-id>             # 始点となる画面遷移 ID（scope に含まれる）

excluded_pairs:                       # 省略可（scope 内の画面間遷移同士の連続2遷移で対象外とする組と理由）
  - first: <ui-transition-id>
    second: <ui-transition-id>
    reason: <対象外とする合意理由>

scenarios:                            # 省略可
  - id: <scenario-id>
    name: <シナリオ名>
    purpose: <目的>                   # 省略可
    preconditions:                    # 省略可
      - <事前条件>
    outcome: <outcome-id>             # 終わり方（refines 先作業の作業結果）
    rules: [<rule-id>, ...]           # 省略可（refines 先作業の decision_table で確認する判断規則。ADR-64）
    path: [<ui-transition-id>, ...]   # scope 内の連続する画面遷移 ID 列（1件以上必須、手順表を自動導出）
    inputs:                           # 省略可（画面項目への入力値。ADR-45）
      - transition: <ui-transition-id>  # 入力のあとに起こす画面遷移（path に含まれる）
        occurrence: <n>               # 省略可（path にその画面遷移が複数回あるときは必須。何回目か）
        values:                       # 1件以上
          - item: <item-id>           # その画面遷移を起こす時点の画面にある、入力の画面項目
            value: <入力値>           # 空文字は未入力を表す
            violates: <validation-id> # 省略可（この値が違反する入力チェック）
    expected: <期待結果>              # 省略可
```

入力値を入れる画面は `transition` の画面遷移を起こす時点の画面です。遷移元が `"*"` の画面遷移では、それまでの `path` でアクターがいる画面になります。サービスユースケースのシナリオには `inputs` を書けません。

「登録」のように画面の値を送信する操作には `submits: true` を指定します。その操作のたびに、同じ画面で `required: true` とした項目の入力例を確認します。エラーを確かめるために空欄にする場合は `value: ""` と書きます。「中止」などで確認を省くには `submits: false` を指定します。指定がなければ、入力例がある手順で確認します。

必須項目の入力例が抜けると、シナリオとテスト手順に項目名が表示され、`validate --strict` は不合格になります。その項目を追加する前の実テスト結果は再確認が必要です。

## 5. レイアウト定義（任意・実装ビュー）

### `layouts/class-diagram.yaml`

論理モデル（`business/objects.yaml`）に座標を混ぜず、クラス図の配置と配線だけを任意で定義するファイルです。ファイルや対象ビューがない場合は自動レイアウトで描画します。開発モード（`bizspec serve`）からクラス箱をドラッグして保存することもできます。

```yaml
views:
  <view-key>:                         # 全体図は "all"、グループ図は "group:<グループ名>"
    bands:                            # 省略可（省略時は内包ノードから自動算出）
      <group-name>: { x: 30, y: 58, w: 1200, h: 820 }
    nodes:                            # 省略可
      <object-id>: { x: 430, y: 100, w: 220, h: 112 }  # w / h は省略可
    inheritances:                     # 省略可（継承ツリーの配線指定）
      <parent-object-id>:
        side: bottom | top | left | right
        anchor: 0.5                   # 0〜1 は比率、1 超は絶対座標
        bus: 784                      # 水平または垂直バス線
        bus_x: 985                    # 親の上下辺から垂直バス線へ折る場合の X 座標
        child_side: top | bottom | left | right  # 省略可（子ノード側の既定接続辺）
        child_sides:                  # 省略可（子ノードごとの接続辺上書き）
          <child-object-id>: left
        child_anchors:                # 省略可（子ノードごとの接続位置）
          <child-object-id>: 0.5
        label: <表示ラベル>
        label_pos: [590, 770]
    edges:                            # 省略可（特定関係線の配線指定）
      - from: <object-id>
        to: <object-id>
        label: <関係名>               # 同一ペアに複数関係がある場合の識別子
        from_side: top | bottom | left | right
        to_side: top | bottom | left | right
        from_pos: 146                 # 0〜1 は比率、1 超は絶対座標
        to_pos: 146
        points: [[175, 250], [690, 250]]
        label_pos: [430, 238]
        hide: true                    # 省略可（この関係線を非表示にする）
```

### `layouts/bpmn.yaml`

BPMN図で位置を決めたい要素だけを指定します。指定のない図や要素は自動で配置します。業務フローと、そのシナリオで強調表示する図には同じ配置を使います。

次の例は[受注例の取消処理](../examples/order-management/business/use-cases/cancel-order.yaml)で、開始位置より下に作業を置き、最初の矢印を途中で折り曲げます。

```yaml
views:
  use-cases/cancel-order:
    nodes:
      start: { x: 90, y: 64 }
      n-release: { x: 260, y: 110 }
      end-cancelled: { x: 600, y: 126 }
    edges:
      t-start:
        points: [[114, 76], [180, 76], [180, 138], [258, 138]]
```

`views` のキーは図の種類によって異なります。

- 業務フローは `use-cases/<ビジネスユースケースID>` です。
- マニュアル作業の内部手順は `tasks/<作業ID>` です。
- 追加したBPMN図は `diagrams/<定義ID>/<図のルートID>` です。

図の左上を原点とし、右向きに x、下向きに y が増えます。拡大・縮小前のSVGの座標で、どちらも0以上の数値です。

| 項目 | 指定方法 |
|---|---|
| `nodes` | 節点IDごとに、図形を囲む枠の左上を `x` と `y` で指定します。横幅 `w` と高さ `h` は0より大きい数値です。省くと自動で決まります。ラベルの中心は `label_pos` で指定します。 |
| `gateways` | 業務フローに補う排他ゲートウェイの位置を `nodes` と同じ形式で指定します。キーは作業結果が複数ある作業の節点IDか、入力が複数ある並行分岐の節点IDです。内部手順の分岐と合流は `nodes` に書きます。 |
| `edges` | 遷移IDごとに、線の始点から終点までの座標を `points` に2点以上並べます。ラベルの中心は `label_pos: [320, 90]` のように指定します。どちらか一方だけでも指定できます。 |

追加したBPMN図では `nodes` と `edges` のキーは要素のIDです。サブプロセスの展開は `expanded`、排他ゲートウェイの×印の表示は `marker_visible`、メッセージフローの封筒は `message_visible_kind` で指定できます。表示だけを指定するときは座標を省けます。[集荷依頼の配置例](../examples/order-management/layouts/bpmn.yaml)も参照してください。

業務フローのレーンはアクターの定義順に並びます。座標を指定したら、作業が担当者のレーンに収まり、矢印の両端が図形につながっているか、生成した図で確認してください。節点を移動しても、`points` に書いた座標は変わりません。

### `layouts/screens.yaml`

画面イメージ上に画面項目を開く印を置けます。対象の画面仕様には `image` が必要です。各項目の `system`、`ui`、`screen`、`item` に、システム、ユーザーインターフェース、画面、画面項目の ID を指定します。入れ子の項目も対象です。同じ画面項目には位置を1つ指定できます。

`x` は画像の左端からの割合、`y` は上端からの割合です。単位はパーセントで、どちらも 0 から 100 の数値を指定します。次は受注登録画面の顧客コードに印を置く例です。

```yaml
items:
  - system: order-sys
    ui: order-portal
    screen: order-form
    item: customer-code
    x: 83.11
    y: 36.06
```

画像を撮り直したときは、各項目の印が合うように座標を見直してください。[受注登録画面の配置例](../examples/order-management/layouts/screens.yaml)

## 6. 構造検証の基本規則

1. すべての外部参照（`actor`, `object`, `extends`, `relations[].to`, `task`, `outcome`, `refines`, `ui`, `scope`, `entry`, `rules`）と内部参照（`from`, `to`, `path`）が定義済み要素を指している。ユーザーユースケースの `ui` は同一システム内のユーザーインターフェースを指し、ビジネスオブジェクトの継承（`extends`）に循環がない。
2. 1ファイル1定義のファイル名と `id`、および `systems/<system-id>/system.yaml` の親ディレクトリー名と `id` が一致している。モデルファイルの拡張子は小文字の `.yaml` である。
3. 1つのビジネスユースケースに同じ `task` は 1回しか現れない（ADR-09）。
4. `from` が作業節点のとき、`outcome` はその作業に定義された作業結果であり、各作業結果から出る遷移はビジネスユースケースごとに**ちょうど1本**ある（ADR-11）。
5. 始点（`start`）はユースケースごとに**ちょうど1つ**存在し、始点へ入る遷移と終点（`end`）から出る遷移は存在しない。始点から出る遷移は**ちょうど1本**とし、すべての節点が始点から到達できる。ビジネスユースケースでは、終点と作業は入力1本以上、並行分岐（`fork`）は入力1本以上かつ出力2本以上、並行合流（`join`）は入力2本以上かつ出力ちょうど1本とする。サービスユースケースでは、終了は入力1本以上、処理（`action`）は入力1本以上かつ出力ちょうど1本、分岐（`decision`）は入力1本以上かつ出力2本以上、合流（`merge`）は入力2本以上かつ出力ちょうど1本とする。
6. シナリオの `path` は空でなく、`start` から始まり `end` で終わる実行可能な遷移列になっている。並行分岐（`fork`）と並行合流（`join`）を含む場合はトークン実行モデルで検証し、全入力枝が完了していない合流や未完了の枝を残した通常終了は構造エラーとする（ADR-41）。ただし `terminate: true` を持つ終点へ到達した場合は並行枝を含めて全体終了とし、到達後に別の遷移が続いた場合は構造エラーとする（ADR-65）。
7. システムユースケースの `refines` は、種別が一致する作業（`service` → サービス作業、`user` → ユーザー作業）を 1対1 で指す（ADR-19）。対応するシステムユースケースが存在しないユーザー作業・サービス作業は情報（`Info`）として示す。
8. システムユースケースシナリオの `outcome` は `refines` 先作業に定義された作業結果である。サービスユースケースでは `path` の終端 `end` 節点の `outcome` と一致し、すべての作業結果がいずれかの `end` 節点に対応している。
9. ユーザーユースケースの `entry` は `scope` に含まれ、シナリオの `path` はすべて `scope` 内の画面遷移からなり、`entry` から始まる連続した画面遷移列である。全画面共通の内部遷移（`from: "*"` かつ `to: "*"`）は現在の画面を維持したまま任意の画面から発火でき、`from != "*"` で `to: "*"` を指定した場合は構造エラーとする。どのユーザーユースケースの `scope` にも属さない画面遷移や画面がある場合は、情報（`Info`）として示す（ADR-57）。
10. 作業の `decision_table` では各ルールの `id` が作業内で一意であり、`when` の件数が `conditions` と一致し、`outcome` が同じ作業の作業結果を指す。シナリオの `rules` が指す判断規則の `outcome` は、システムシナリオではシナリオの `outcome` と、ビジネスシナリオでは `path` でその作業から出た遷移の `outcome` と一致している（ADR-64）。
11. `excluded_pairs` の各項目は定義済みの連続する遷移（`first.to == second.from`）を指し、重複がなく、除外理由（`reason`）を持つ。ユーザーユースケースでは `scope` 内の画面間遷移（`from != "*"` かつ `to != "*"` かつ `from != to`）同士の組だけを、ユーザーインターフェースではその UI 内の画面間遷移同士の組だけを指定できる（ADR-57）。
12. 画面仕様の `id` は同じユーザーインターフェースの画面を指し、1つの画面に画面仕様は1つだけある。画面項目の `object` と `attribute` は定義済みのビジネスオブジェクトとその属性（継承元を含む）を指す。入力チェックの `message` は同じ画面仕様のメッセージを指す。操作の画面項目の `transitions` は同じユーザーインターフェースの画面遷移で、遷移元がその画面か `"*"` である。入力チェックの `id` は画面項目の中で一意である。`image` のファイルは存在し、読み込める。
13. ビジネスオブジェクトの属性名はビジネスオブジェクトごとに重複しない。どの作業・システムユースケース・画面項目からも参照されず、継承やコンポジション経由でも辿れない非抽象ビジネスオブジェクトは情報（`Info`）として示す（ADR-61）。
14. シナリオの入力値の `transition` は `path` に含まれる。`path` に複数回あるときは `occurrence` で何回目かを指定する。入力する画面は画面仕様を持ち、`item` はその画面仕様にある入力の画面項目を指す。同じ回の入力値で同じ画面項目を繰り返さない。`violates` はその画面項目の入力チェックを指す。
15. 画面仕様のある画面から出る画面遷移に操作の画面項目も `no_operation_item` もないとき、操作の画面項目に `transitions` も `no_transition` もないとき、および操作の画面項目や `transitions` があるのに `no_operation_item` や `no_transition` が残っているときは警告（`Warning`）として示す（ADR-60）。
16. 入力チェックや判断規則の `excluded` は空でない理由である。`excluded` を持つ入力チェックや判断規則がシナリオで確認されているとき、および `excluded_pairs` の組が既にシナリオで通過済みであるときは、不要な対象外宣言を削除できることを警告（`Warning`）として示す（ADR-49、ADR-60、ADR-64）。
17. `layouts/class-diagram.yaml` に未定義のグループ名やビジネスオブジェクト ID があるときは、警告（`Warning`）として示す。`layouts/bpmn.yaml` で指定した図、節点、排他ゲートウェイ、遷移が存在しないときも警告する。
18. マニュアル作業の `process` にも、規則5のサービスユースケースと同じ節点と入出力の本数を適用する。分岐（`decision`）から出るすべての遷移に `guard` を書く。ほかの遷移には書かない。処理（`action`）には名前と説明を書く。`process` では、親の作業結果ごとに終点を1つずつ定義する。
19. 決定表の条件列の名前は表の中で重複させない。全列の条件値（`when`）が同じ行を複数定義すると、同じ作業結果の場合は重複、違う作業結果の場合は矛盾としてエラーになる。条件値は文字列で比較する。「任意」や金額の範囲を解釈して重なりを判定する処理は行わない。
20. 入力値に `violates` を指定した操作で別の画面に移る場合は警告を出す。違反した入力値、表示するメッセージ、遷移先が業務の意図と一致しているか確認する。
21. モデル形式は `schema_version: "0.1"` とする。ファイル名の拡張子の大小はOSにかかわらず区別する。たとえば `business/tasks/register.yml` は読み込みエラーになる。
22. `business/bpmn/` の各ファイル内で要素のIDが一意である。シーケンスフローは同じプロセス内の節点を結び、メッセージフローは異なる参加者を結ぶ。境界イベントには同じプロセス内のアクティビティを指定する。
