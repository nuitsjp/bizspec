# WPF アプリのテストプロジェクトを作る

`BizSpec.Testing` は、C# で書いたテスト仕様書を読みながら実行するためのライブラリである。人の判定を待たずに進む自動モードと、手順ごとに合否を入力する伴走モードがある。

| プロジェクト | 役割 | 動作環境 |
|---|---|---|
| [BizSpec.Testing](../src/BizSpec.Testing) | 機能（`Feature`）と業務（`Business`）のシナリオ、期待値、DB 照合、実行と記録、アプリとの通信 | Windows、Linux |
| [BizSpec.Testing.Wpf](../src/BizSpec.Testing.Wpf) | WPF アプリの起動と接続 | Windows |
| [BizSpec.Testing.Capture](../src/BizSpec.Testing.Capture) | 録画と操作前後の画像 | Windows 11 22H2 以降 |

WPF アプリのテストには .NET 10 SDK、PATH 上の FFmpeg、WebView2 ランタイムが必要になる。

## プロジェクトの作成

[CounterTests](../tests/CounterTests) はパッケージだけを参照する最小の例である。

1. コンソールアプリを作り、[CounterTests.csproj](../tests/CounterTests/CounterTests.csproj) と同じ設定にする。
2. nuget.org から3つのパッケージを加える。バージョンはアプリとそろえる。

   ```powershell
   foreach ($package in 'BizSpec.Testing', 'BizSpec.Testing.Wpf', 'BizSpec.Testing.Capture') { dotnet add package $package --version 0.1.0-preview.6 }
   ```

3. 対象アプリを操作するクラスと、起動と終了を行うファクトリーを作る（[CounterSystem.cs](../tests/CounterTests/CounterSystem.cs)）。
4. `Feature` を継承してシナリオを書く（[CountUp.cs](../tests/CounterTests/CountUp.cs)）。
5. `Program.cs` から `TestHost.Run` を呼ぶ。

bizspec のモデルと対応させる方法は、[備品購入のテストプロジェクト](../examples/purchase/tests)を参照する。

このリポジトリーの CounterTests は、開発中のライブラリを確かめるために `out/packages` のパッケージを使う。先に `python scripts/check-windows-tests.py packages` を実行すると、パッケージの作成からテストの実行までをまとめて確かめられる。

## 操作後の画像を撮る時機

操作後の画像は、画面の変化が止まったときに自動で撮る。新しいウィンドウが開いた手順では 0.3 秒、ほかの手順では 0.1 秒、変化がなければ止まったとみなす。

データの読み込みなどで表示が遅れる手順には、`CaptureWhen` で撮影の条件を付ける。付けないと、中身が出る前の画面が残ることがある。

```csharp
s.Step("リセットを始める", "「リセット」を押す。")
 .Do(x => x.Reset())
 .CaptureWhen(x => x.ConfirmationShown)
 .Expect("確認ダイアログが開く。", x => [Expect.True("確認ダイアログ", x.Confirming)]);
```

- 条件を満たすまで待ってから画像を撮り、期待値を確かめる。10 秒以内に満たさなければ、その手順は不合格になる。
- 条件には、ウィンドウの有無ではなく、読み込んだ値やボタンなど、画像に写したい内容が表示されたことを書く。
- 条件を付けた手順では、変化が止まるのを長めに待つ処理を省く。

## 実行

```powershell
dotnet run --project tests/CounterTests -c Release -- run C-01                  # 自動モードで実行する
dotnet run --project tests/CounterTests -c Release -- run C-01 --keep-evidence  # 合格しても画像と動画を残す
```

`run` の終了コードは、合格が0、不合格が1、中断とエラーが2である。

記録は起動したフォルダーの `runs/<開始日時>-<乱数>-<シナリオID>/record.json` に保存する。画像と動画は、合格した呼び出しの分を削除し、不合格や中断になった呼び出しの分だけを残す。

`record.json` の `environment` には、実行した対象と環境を残す。

| 項目 | 内容 |
|---|---|
| `commit`、`modified` | テスト用 exe をビルドしたときのコミットと、未コミットの変更の有無。Git で管理していないプロジェクトでは `null` |
| `app`、`library` | 実行を指示したアプリと `BizSpec.Testing` のバージョン。コマンドラインからの実行では `app` は `null` |
| `user`、`machine` | 実行した人のログイン名と PC 名。仕様書には出力しない |
| `os`、`runtime` | OS と .NET のバージョン |

コミットはテストプロジェクトのあるリポジトリーから取得する。対象アプリを別のリポジトリーでビルドした場合、そのコミットは記録されない。

アプリで変えた手順のグループと実行設定は、テストプロジェクトの `bizspec.testing.json` に保存する。コミットすると、ほかの担当者のアプリとコマンドラインにも同じ設定が使われる。

## アプリからの実行

Windows アプリでは、仕様書を見ながらテストを実行し、過去の結果と比べられる。[リリース](https://github.com/nuitsjp/bizspec/releases)の `bizspec-app-<バージョン>-win-x64.zip` を展開して起動し、仕様とテスト用 exe のセットを選ぶ。

セットは、製品のリポジトリーに置く `.bizspec` ファイルで表す。モデルのフォルダーとテスト用 exe の場所を、このファイルからの相対パスで書く。コミットしておけば、ほかの担当者や別の作業ツリーでも同じ組み合わせで開ける。

```json
{
  "model": "purchase/model",
  "tests": "purchase/tests/bin/Release/net10.0-windows10.0.22621.0/PurchaseIntegration.exe"
}
```

- 初めて使うときは、起動画面の「新しいセット…」で `bizspec.yaml`、テスト用 exe、ファイルの保存場所を順に選ぶ。exe と通信できた場合だけファイルを作る。既にファイルがあれば「セットのファイルを開く…」で選ぶ。
- 次からは「最近使ったセット」で開く。`BizSpec.App.exe <セットのファイル>` のように指定すると、一覧を表示せずに開く。
- 別のセットは、メニューの「セットを開く…」で別のウィンドウに開く。元のウィンドウのテストは続く。
- 1つの exe を複数のモデルで使うときは、モデルごとにファイルを置く。
- ビルド構成や対象フレームワークを変えて exe の場所が変わったら、ファイルも直す。
- exe をビルドする前でも仕様書は開ける。ビルドした後に「結果を更新」を選ぶと、テストも表示する。

- 仕様書を開くと、対応する具体的なテスト定義を受け取るためにテスト用 exe を起動する。セットを初めて開くときと、セットの exe の場所が変わったときは、起動する前に場所を表示して確認を求める。
- 「テスト」には、モデルの業務とシステムの構成に沿ってテストを並べる。仕様書の具体的なテスト仕様からも、同じテストを開ける。
- 「合格した画像と動画も残す」を選んで実行すると、次からは実行前にも手順ごとの画面と動画を確認できる。
- 実行中にアプリを閉じると、中断するかを確認する。中断した場合は、後処理と結果の保存を終えてから閉じる。

## 結果の保存と履歴

実行中の記録は、セットごとに `%LOCALAPPDATA%\BizSpec\sets` の下のフォルダーに置き、終わると次の構成で保存先に移す。

```text
<保存先>/<製品名>/<テストID>/<終了日時（UTC）>-<実行ID>/record.json
```

- 保存先はアプリの直下の `Share` である。複数人で結果を共有するときは、メニューの「結果の保存先…」で全員が書き込めるフォルダーを選ぶ。選んだ場所は、製品と利用者ごとに `%LOCALAPPDATA%\BizSpec\products` に保存する。同じ製品の別の作業ツリーも、同じ保存先を使う。
- 仕様書には、テストごとに終了日時が最も新しい記録を表示する。ほかの人の結果は、アプリの起動時、自分の実行が終わったとき、「結果を更新」を選んだときに反映する。
- 保存先に接続できない間も、テストの実行と仕様書の表示を続けられる。保存できなかった記録は次に更新したときに移す。
- 仕様とテスト定義が同じなら、別の作業ツリーで実行した結果も最新の結果として表示する。どのコミットで実行したかは「実行履歴」で確かめる。
- 起動画面の「一覧から外す」は、保存先へ移していない記録を移してから、手元のデータを消す。保存先の結果とセットのファイルは残る。
- 「実行履歴」で同じテストの記録を2件選ぶと、手順ごとの結果と実測値を比べられる。
- 記録は自動では削除しない。「実行履歴」で選んだ記録を、1件ずつ、またはまとめて削除する。共有している場合は、ほかの利用者の履歴からも消える。
- コマンドラインから実行した記録は、保存先に移さない。
- 製品名はモデルの `bizspec.yaml` の `name` から取る。名前を変えたときは、保存先のフォルダー名も変える。

## モデルとの対応

仕様書に結果を表示するには、`TestHost.Run` に `TestModel` を渡す。`Definitions` はモデルに対応する具体的なテスト定義の JSON を返し、`Identify` は実行記録にテストケースの ID と指紋を設定する。[備品購入の例](../examples/purchase/tests/Catalog.cs)を参照する。

画面を自動で確認できないテストは、人が操作して判定する。シナリオの `Mode` を `Runner.Guided` にすると伴走モードだけで実行でき、判定のたびに実測内容の入力を求める。前提条件と事後条件に `Confirm` を渡すと、その確認も人が行う。[bizspec と受注管理のテスト](../tests/Specifications/Specifications.cs)で使っている。

## 録画の条件

- 画面を取得できる Windows のデスクトップが必要になる。リモートデスクトップを切断したセッションでは「ウィンドウの画面を取得できません。」というエラーで終わる。
- 対象アプリのウィンドウと、同じプロセスが開いたダイアログを録画する。ほかのウィンドウに隠れていても、対象のウィンドウの内容が映る。
- ダイアログをウィンドウ単位で録画できない環境では、モニターの録画からその範囲を切り出す。重なっているほかのアプリの画面が映ることがある。
- 実行中のセットのウィンドウは画面の取り込みから外れ、画面共有やスクリーンショットにも映らない。同時に開いた別のセットのウィンドウは外れないため、モニターの録画から切り出す環境では対象アプリに重ねない。

実行順序、失敗時の後処理、操作と録画の方式を選んだ理由は、統合前の[設計資料](https://github.com/nuitsjp/SpecRipresa/blob/6ae36693af287b4ac55eee373552d0e25e8fbf89/docs/design.md)と[技術検証の結果](https://github.com/nuitsjp/SpecRipresa/blob/6ae36693af287b4ac55eee373552d0e25e8fbf89/docs/phase3.md)に記録がある。

## 動作確認

`python scripts/check-windows-tests.py purchase` は、備品購入の11件が合格することと、対象アプリに不具合を起こした2件が不合格になり、必要な証跡を残すことを確かめる。先に `python scripts/check-purchase.py generate` を実行しておく。`packages` を指定すると、パッケージを作って CounterTests から使えることを確かめる。CI でも同じ検査を実行する。

`python scripts/package-app.py` は、配布用の ZIP を `out/smoke` に作り、`out/app` に展開する。環境変数 `BIZSPEC_APP` に展開した exe を指定すると、次の検査を配布用のアプリで実行できる。

`node scripts/check-app.mjs` は、アプリの画面を操作して実行、判定、異常終了を確かめる。引数に `share`（共有、比較、削除）、`first`（起動画面、初回の確認、既定の保存先）、`sets`（2つのセットの同時使用）、`all`（備品購入の全件）、`models`（bizspec と受注管理）、`overlap`（録画への映り込み）を渡すと、それぞれの検査を行う。
