# UML図を取り出す

bizspec が業務モデルから作るUML図はユースケース図、クラス図、ステートマシン図、アクティビティ図の4種類です。`export-uml` でモデルと図の配置をXMIファイルに保存し、`render-uml` で図を1枚選ぶとブラウザーで開けるSVGを作れます。

## 受注登録の画面遷移を開く

リポジトリーのルートで次のコマンドを実行します。

```bash
dotnet run --project src/BizSpec.Cli -- export-uml examples/order-management -o out/orders.xmi
dotnet run --project src/BizSpec.Cli -- render-uml out/orders.xmi --diagram systems/order-sys/ui/order-portal -o out/order-portal.svg
```

最初のコマンドは受注管理の図を8枚書き出し、それぞれのIDと名前を表示します。2つ目のコマンドは受注ポータルのステートマシン図を取り出します。

`out/order-portal.svg` を開き、「受注登録」で「登録」を押したときの動きを見てください。入力に不備がなければ受注を保存して一覧に戻ります。不備があれば同じ画面で入力エラーを表示します。このときの操作と処理は「受注登録」の枠の中にある内部遷移です。

[画面遷移の定義](../examples/order-management/systems/order-sys/ui/order-portal.yaml)ではどちらの操作も `event` に書いてあります。操作名の後に空白を置いて `[入力不備あり]` のように条件を書くと、bizspec はこの部分をガードとして取り出します。`effect` は遷移の効果です。

## 図を選ぶ

`--diagram` には一覧に出たIDを指定します。たとえば与信審査のアクティビティ図は `systems/order-sys/activities/credit-check` です。

| 図のID | 図から分かること |
|---|---|
| `business` | 業務のユースケース図で、作業の担当者がどの業務に関わるかを確認できます。 |
| `systems/<system-id>/use-cases` | システムのユースケース図で、担当者が使う機能を確認できます。 |
| `classes` | クラス図でビジネスオブジェクトの属性、継承、関連、多重度を確認できます。 |
| `systems/<system-id>/ui/<ui-id>` | ステートマシン図で初期画面と、操作や条件によって遷移する先を確認できます。 |
| `systems/<system-id>/activities/<use-case-id>` | サービスユースケースごとのアクティビティ図で、処理の順序、分岐条件、作業結果を確認できます。 |

`export-uml` にも `--diagram` を指定できます。XMIに図が1枚だけ入っていれば `render-uml` でIDを省略できます。

```bash
dotnet run --project src/BizSpec.Cli -- export-uml examples/order-management --diagram classes -o out/classes.xmi
dotnet run --project src/BizSpec.Cli -- render-uml out/classes.xmi
```

出力先を省略すると `export-uml` は `out/model.xmi` に保存します。`render-uml` は入力ファイルの名前を使います。この例の出力先は `out/classes.svg` です。

## 仕様書とXMIの関係

- クラス図には [クラス図の配置ファイル](../spec/layouts/class-diagram.yaml)の `all` を使います。`hide: true` で線を隠しても、関連の定義はXMIに残ります。
- 画面遷移で `from` と `to` がともに `"*"` のときは、全画面を含む複合状態の内部遷移です。`from` だけが `"*"` のときは、複合状態から指定の画面へ向かう局所遷移です。
- 複数のシナリオが同じ図を使う場合もXMIには1枚だけ保存します。ページへのリンク、シナリオの強調、テストの網羅状況はHTMLで確認してください。
- シナリオの検査と網羅率の計算には[論理モデル](concept-model.md)を使います。XMIを編集してもYAMLには反映されません。業務手順の図を取り出すには[「BPMN図を作成する」](bpmn.md)を参照してください。

## UMLの対応範囲

対象は [OMG UML 2.5.1](https://www.omg.org/spec/UML/2.5.1/) です。XMIにはUMLの要素と関係を記録します。図形とラベルの位置、線の折れ点はUMLの図の交換形式（UMLDI）で記録します。

[BizSpec.Uml](../src/BizSpec.Uml/) は単独でも利用できます。次の表には業務モデルから生成する記法と、モジュールのAPIで指定できる記法を挙げました。

| 図 | モジュールで扱う主な要素 |
|---|---|
| ユースケース図 | アクター、対象の境界、ユースケース、関連、汎化、包含（`include`）、拡張（`extend`）、拡張点と条件 |
| クラス図 | パッケージ、クラス、インターフェース、属性、操作、引数、可視性、多重度、汎化、関連、集約、合成、依存、実現 |
| ステートマシン図 | 状態、複合状態、直交する領域、疑似状態、終状態、トリガー、ガード、効果、外部遷移、内部遷移、局所遷移 |
| アクティビティ図 | アクション、開始と終了、分岐と合流、並行処理と同期、制御フロー、オブジェクトフロー、ピン、パーティション、割り込み可能な領域 |

[UML仕様の第2章](https://www.omg.org/spec/UML/2.5.1/PDF)は抽象構文、具体構文、モデルの交換、図の交換、意味論の5つに分けて適合条件を定めています。ここで検証するのは上記4種類で使う要素と記法の範囲です。任意のUMLプロファイルの適用や振る舞いの実行、他のツール独自の拡張には対応していません。

## .NETから使う

.NET 10のプロジェクトで `BizSpec.Uml` を参照します。次の例ではユースケース図を作り、XMIを読み戻してSVGにします。

```csharp
using BizSpec.Uml;

var diagram = new UmlUseCaseDiagram("orders", "受注管理",
    [new("staff", "受注担当者")],
    [new("register", "受注を登録する")],
    [new("link", "staff", "register", UmlUseCaseLinkKind.Association)])
{
    Subject = new("portal", "受注ポータル")
};
var view = UmlView.Create(diagram);
var xmi = UmlXmi.Write(new UmlDocument("受注管理", [view]));
var document = UmlXmi.Read(xmi);
File.WriteAllText("orders.svg", UmlSvg.Render(document.Diagrams[0]));
```

`UmlView.Create` はモデルを検証して図を自動配置します。先に問題の一覧を取得したい場合は `UmlValidator.Validate` を使います。業務モデルをUMLに変換するのは [BizSpec.Document の UmlMapper](../src/BizSpec.Document/UmlMapper.cs) です。

```bash
dotnet test tests/BizSpec.Uml.Tests
dotnet test tests/BizSpec.Tests --filter FullyQualifiedName~UmlIntegrationTests
```

[単体テスト](../tests/BizSpec.Uml.Tests/)では別のUML実装 `uml4net.xmi` でデータを読み、参照先や条件式を確認します。[結合テスト](../tests/BizSpec.Tests/UmlIntegrationTests.cs)では受注管理とbizspec自身の仕様を使い、XMIを読み戻しても図形、線、ラベルの位置が変わらないことを確かめます。
