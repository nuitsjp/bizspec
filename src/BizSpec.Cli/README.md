# bizspec

bizspecはYAMLに記述した業務の流れとシナリオを照合します。未確認の分岐を調べたり、図を含むHTML仕様書とテストケースのCSVを作ったりできます。

## 空のディレクトリーで試す

.NET 10 SDKを用意し、ローカルツールとして導入した後に次のコマンドを実行します。

```bash
dotnet bizspec init
dotnet bizspec validate spec
dotnet bizspec export spec -o out/spec.html
dotnet bizspec export-tests spec -o out/test-cases.csv
```

`init` は `spec/` に最小モデルを作成します。業務の流れとシナリオを記述したら、`dotnet bizspec validate spec --strict` で未確認の項目を調べます。

[導入方法と受注管理の例](https://github.com/nuitsjp/bizspec#readme) と [モデルの記述方法](https://github.com/nuitsjp/bizspec/blob/main/docs/model-format.md) を参照してください。
