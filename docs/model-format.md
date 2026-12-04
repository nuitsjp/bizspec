# モデルの記述形式

論理モデル（SSOT）の物理ファイル構成・参照規約・YAML スキーマの定義です（[ADR-28](decisions.md#adr-28-論理モデルをssotとし物理ファイルは分割してコンテキストを絞れる構造にする)、[ADR-30](decisions.md#adr-30-論理モデルはyamlで記述し作業ユースケース単位のファイル分割とファイル名一致の論理id参照を採用する)）。

モデル形式0.1の機械可読な記述規則は [schemas/](../schemas/) にあります。必須項目、空値、種別ごとの構造はスキーマで検査します。適用方法と意味検証との分担は [モデルの記述・検証・保存](model-validation.md) を参照してください。

## 1. ディレクトリー構成

```text
<model-root>/
  bizspec.yaml                        # ルートマニフェスト
  business/
    actors.yaml                       # アクター定義
    objects.yaml                      # ビジネスオブジェクト・状態軸・状態定義
    tasks/
      <task-id>.yaml                  # 作業定義（1作業 = 1ファイル）
    use-cases/
      <buc-id>.yaml                   # ビジネスユースケース（1 BUC = 1ファイル）
  systems/
    <system-id>/
      system.yaml                     # システム定義（id はディレクトリー名と一致）
      ui/
        <ui-id>.yaml                  # ユーザーインターフェース（画面・画面遷移）
      use-cases/
        <suc-id>.yaml                 # システムユースケース（1 UC = 1ファイル）
  layouts/                            # 省略可（実装ビュー用の手動レイアウト定義）
    class-diagram.yaml                # クラス図のノード座標・配線指定（未指定時は自動レイアウト）
```

## 2. 参照と命名の規約

- 文字コード: UTF-8（BOM なし）、改行 LF。
- 論理 ID: 小文字英数字とハイフン（kebab-case、例：`validate-model`）。遷移 ID も `t1` のような連番ではなくシナリオの `path` を読んだだけで流れが伝わる意味のある名前（例：`start-design`、`revise-business`）を使うことを推奨する。
- 一意性: 種別（actor / object / task / business-use-case / system / ui / system-use-case）ごとに論理モデル全体で一意とする。遷移 ID・節点 ID・シナリオ ID は所属ファイル内で一意とする。
- ファイル名・ディレクトリー名一致: 1ファイル1定義のファイル（`tasks/`、`use-cases/`、`ui/`）では拡張子を除いたファイル名と `id` を一致させ、`systems/<system-id>/system.yaml` では親ディレクトリー名と `id` を一致させる。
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
    state_axes:                       # 省略可（状態を持たない場合）
      - id: <axis-id>
        name: <軸の表示名>
        states:
          - id: <state-id>
            name: <状態の表示名>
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
    precondition_states:              # 省略可
      - axis: <axis-id>
        state: <state-id>
outcomes:                             # 1件以上必須
  - id: <outcome-id>
    name: <作業結果名>
    postconditions:                   # 省略可
      - <事後条件>
    state_changes:                    # 省略可
      - object: <object-id>
        axis: <axis-id>
        state: <state-id>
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
    task: <task-id>                   # kind: task のとき必須（1 BUC 内で重複不可）
    name: <終点名>                    # kind: end のとき必須
    postconditions:                   # kind: end のとき任意
      - <事後条件>
    state_changes:                    # kind: end のとき任意
      - object: <object-id>
        axis: <axis-id>
        state: <state-id>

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
    path: [<transition-id>, ...]      # 静的モデル上で連続する遷移 ID 列（1件以上必須、文書には非表示）
    steps:                            # 省略可
      - <人向けの手順説明>
    expected: <期待結果>              # 省略可
```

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
    name: <処理名>                    # kind: action のとき必須
    description: <処理の説明>         # kind: action のとき必須（空白のみ不可）
    outcome: <outcome-id>             # kind: end のとき必須（refines 先作業の作業結果）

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
    path: [<transition-id>, ...]      # 静的モデル上で連続する処理遷移 ID 列（1件以上必須、文書には非表示）
    steps:                            # 省略可（アクターとシステムの振る舞いを2列で記述。片方は省略可）
      - actor: <アクターの操作・振る舞い>
        system: <システムの応答・処理>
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
    path: [<ui-transition-id>, ...]   # scope 内の連続する画面遷移 ID 列（1件以上必須、文書には非表示）
    steps:                            # 省略可（アクターとシステムの振る舞いを2列で記述。片方は省略可）
      - actor: <アクターの操作・振る舞い>
        system: <システムの応答・処理>
    expected: <期待結果>              # 省略可
```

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

## 6. 構造検証の基本規則

1. すべての外部参照（`actor`, `object`, `axis`, `state`, `extends`, `relations[].to`, `task`, `outcome`, `refines`, `ui`, `scope`, `entry`）と内部参照（`from`, `to`, `path`）が定義済み要素を指している。ユーザーユースケースの `ui` は同一システム内のユーザーインターフェースを指し、ビジネスオブジェクトの継承（`extends`）に循環がない。
2. 1ファイル1定義のファイル名と `id`、および `systems/<system-id>/system.yaml` の親ディレクトリー名と `id` が一致している。
3. 1つのビジネスユースケースに同じ `task` は 1回しか現れない（ADR-09）。
4. `from` が作業節点のとき、`outcome` はその作業に定義された作業結果であり、各作業結果から出る遷移はビジネスユースケースごとに**ちょうど1本**ある（ADR-11）。
5. 始点（`start`）へ入る遷移と終点（`end`）から出る遷移は存在しない。ビジネスユースケースでは、始点は出力1本以上、終点と作業は入力1本以上、並行分岐（`fork`）は入力1本以上かつ出力2本以上、並行合流（`join`）は入力2本以上かつ出力ちょうど1本とする。サービスユースケースでは、開始は出力1本以上、終了は入力1本以上、処理（`action`）は入力1本以上かつ出力ちょうど1本、分岐（`decision`）は入力1本以上かつ出力2本以上、合流（`merge`）は入力2本以上かつ出力ちょうど1本とする。
6. シナリオの `path` は空でなく、`start` から始まり `end` で終わる実行可能な遷移列になっている。並行分岐（`fork`）と並行合流（`join`）を含む場合はトークン実行モデルで検証し、全入力枝が完了していない合流や未完了の枝を残した終了は構造エラーとする（ADR-41）。
7. システムユースケースの `refines` は、種別が一致する作業（`service` → サービス作業、`user` → ユーザー作業）を 1対1 で指す（ADR-19）。対応するシステムユースケースが存在しないユーザー作業・サービス作業は情報（`Info`）として示す。
8. システムユースケースシナリオの `outcome` は `refines` 先作業に定義された作業結果である。サービスユースケースでは `path` の終端 `end` 節点の `outcome` と一致し、すべての作業結果がいずれかの `end` 節点に対応している。
9. ユーザーユースケースの `entry` は `scope` に含まれ、シナリオの `path` はすべて `scope` 内の画面遷移からなり、`entry` から始まる連続した画面遷移列である。全画面共通の内部遷移（`from: "*"` かつ `to: "*"`）は現在の画面を維持したまま任意の画面から発火でき、`from != "*"` で `to: "*"` を指定した場合は構造エラーとする。
10. システムユースケースシナリオの `steps` 各項目は `actor` と `system` の少なくとも一方を記述する。
11. `excluded_pairs` の各項目は定義済みの連続する遷移（`first.to == second.from`）を指し、重複がなく、除外理由（`reason`）を持つ。ユーザーユースケースでは `scope` 内の画面間遷移（`from != "*"` かつ `to != "*"` かつ `from != to`）同士の組だけを指定できる。
