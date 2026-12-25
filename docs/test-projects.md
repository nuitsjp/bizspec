# WPF アプリのテストプロジェクトを作る

`BizSpec.Testing` は、C# で書いたテスト仕様書を読みながら実行するためのライブラリである。人の判定を待たずに進む自動モードと、手順ごとに合否を入力する伴走モードがある。

| プロジェクト | 役割 | 動作環境 |
|---|---|---|
| [BizSpec.Testing](../src/BizSpec.Testing) | 機能（`Feature`）と業務（`Business`）のシナリオ、期待値、DB 照合、実行と記録 | Windows、Linux |
| [BizSpec.Testing.Wpf](../src/BizSpec.Testing.Wpf) | WPF アプリの起動と接続 | Windows |
| [BizSpec.Testing.Capture](../src/BizSpec.Testing.Capture) | 録画と操作前後の画像 | Windows 11 22H2 以降 |
| [BizSpec.Testing.Studio](../src/BizSpec.Testing.Studio) | テストを読み、実行し、履歴を見るウィンドウとコマンドライン | Windows |

WPF アプリのテストには .NET 10 SDK、PATH 上の FFmpeg、WebView2 ランタイムが必要になる。

## プロジェクトの作成

[CounterTests](../tests/CounterTests) はパッケージだけを参照する最小の例である。パッケージは nuget.org に公開していないので、リポジトリーのルートで作る。

```powershell
foreach ($project in 'BizSpec.Testing', 'BizSpec.Testing.Wpf', 'BizSpec.Testing.Capture', 'BizSpec.Testing.Studio') { dotnet pack "src/$project" -c Release }
```

1. コンソールアプリを作り、[CounterTests.csproj](../tests/CounterTests/CounterTests.csproj) と同じ設定にする。`Product` は Studio の見出しになる。
2. [nuget.config](../tests/CounterTests/nuget.config) のように、`out/packages` をパッケージの取得先に加える。
3. 対象アプリを操作するクラスと、起動と終了を行うファクトリーを作る（[CounterSystem.cs](../tests/CounterTests/CounterSystem.cs)）。
4. `Feature` を継承してシナリオを書く（[CountUp.cs](../tests/CounterTests/CountUp.cs)）。
5. `Program.cs` から `TestHost.Run` を呼ぶ。

bizspec のモデルと対応させる方法は、[備品購入のテストプロジェクト](../examples/purchase/tests)を参照する。

## 実行

```powershell
dotnet run --project tests/CounterTests -c Release                              # Studio を開く
dotnet run --project tests/CounterTests -c Release -- run C-01                  # 自動モードで実行する
dotnet run --project tests/CounterTests -c Release -- run C-01 --keep-evidence  # 合格しても画像と動画を残す
```

`run` の終了コードは、合格が0、不合格が1、中断とエラーが2である。

記録は起動したフォルダーの `runs/<開始日時>-<乱数>-<シナリオID>/record.json` に保存する。画像と動画は、合格した呼び出しの分を削除し、不合格や中断になった呼び出しの分だけを残す。

`record.json` の `environment` には、実行した対象と環境を残す。

| 項目 | 内容 |
|---|---|
| `commit`、`modified` | テスト用 exe をビルドしたときのコミットと、未コミットの変更の有無。Git で管理していないプロジェクトでは `null` |
| `app`、`library` | 実行を指示したアプリと `BizSpec.Testing` のバージョン。Studio とコマンドラインからの実行では `app` は `null` |
| `user`、`machine` | 実行した人のログイン名と PC 名。仕様書には出力しない |
| `os`、`runtime` | OS と .NET のバージョン |

コミットはテストプロジェクトのあるリポジトリーから取得する。対象アプリを別のリポジトリーでビルドした場合、そのコミットは記録されない。

Studio で変えた分類、手順のグループ、実行設定は、テストプロジェクトの `bizspec.testing.json` に保存する。コミットすると、ほかの担当者の Studio とコマンドラインにも同じ設定が使われる。

## アプリからの実行と結果の共有

試作中の Windows アプリ（[BizSpec.App](../src/BizSpec.App)）では、仕様書を見ながらテストを実行できる。

```powershell
src/BizSpec.App/bin/Release/net10.0-windows/BizSpec.App.exe examples/purchase/model --tests <テストの exe>
```

実行中の記録は `%LOCALAPPDATA%\BizSpec\tests\<exe の名前>` に置く。実行が終わると、メニューの「結果の保存先…」で選んだフォルダーに次の構成でコピーする。保存先は `%APPDATA%\BizSpec\settings.json` に利用者ごとに保存し、選ばなければ手元だけに残す。

```text
<保存先>/<製品名>/<テストID>/<終了日時（UTC）>-<実行ID>/record.json
```

- 仕様書には、テストごとに終了日時が最も新しい記録を表示する。ほかの人の結果は、アプリの起動時、自分の実行が終わったとき、「結果を更新」を選んだときに反映する。
- 保存先に接続できない間も、テストの実行と仕様書の表示を続けられる。保存できなかった記録は、次に更新したときにコピーする。
- コピーするのはアプリから実行した記録だけである。Studio とコマンドラインで試した記録は含めない。
- 保存先の記録は自動では削除しない。
- 製品名はモデルの `bizspec.yaml` の `name` から取る。名前を変えたときは、保存先のフォルダー名も変える。

仕様書に結果を表示するには、`TestHost.Run` の `definitions` に、モデルに対応する具体的なテスト定義を返す関数を渡す。[備品購入の例](../examples/purchase/tests/Program.cs)を参照する。

## 録画の条件

- 画面を取得できる Windows のデスクトップが必要になる。リモートデスクトップを切断したセッションでは「ウィンドウの画面を取得できません。」というエラーで終わる。
- 対象アプリのウィンドウと、同じプロセスが開いたダイアログを録画する。ほかのウィンドウに隠れていても、対象のウィンドウの内容が映る。
- ダイアログをウィンドウ単位で録画できない環境では、モニターの録画からその範囲を切り出す。重なっているほかのアプリの画面が映ることがある。
- Studio は実行中だけ画面の取り込みから外れる。その間は画面共有やスクリーンショットにも映らない。

実行順序、失敗時の後処理、操作と録画の方式を選んだ理由は、統合前の[設計資料](https://github.com/nuitsjp/SpecRipresa/blob/6ae36693af287b4ac55eee373552d0e25e8fbf89/docs/design.md)と[技術検証の結果](https://github.com/nuitsjp/SpecRipresa/blob/6ae36693af287b4ac55eee373552d0e25e8fbf89/docs/phase3.md)に記録がある。

## 動作確認

`python scripts/check-windows-tests.py purchase` は、備品購入の11件が合格することと、対象アプリに不具合を起こした2件が不合格になり、必要な証跡を残すことを確かめる。先に `python scripts/check-purchase.py generate` を実行しておく。`packages` を指定すると、パッケージを作って CounterTests から使えることを確かめる。CI でも同じ検査を実行する。
