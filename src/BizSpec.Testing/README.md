# BizSpec.Testing

C# で書いたテスト仕様書を読みながら、WPF アプリのテストを実行するためのライブラリです。人の判定を待たずに進む自動モードと、手順ごとに合否を入力する伴走モードがあります。

| パッケージ | 役割 | 動作環境 |
|---|---|---|
| `BizSpec.Testing` | 機能と業務のシナリオ、期待値、DB 照合、実行と記録、アプリとの通信 | Windows、Linux |
| `BizSpec.Testing.Wpf` | WPF アプリの起動と接続 | Windows |
| `BizSpec.Testing.Capture` | 録画と操作前後の画像。動画の書き出しに PATH 上の FFmpeg を使う | Windows 11 22H2 以降 |

3つのパッケージと bizspec アプリには、同じバージョンを使います。

[テストプロジェクトの作り方](https://github.com/nuitsjp/bizspec/blob/main/docs/test-projects.md)と[最小の例](https://github.com/nuitsjp/bizspec/tree/main/tests/CounterTests)を参照してください。
