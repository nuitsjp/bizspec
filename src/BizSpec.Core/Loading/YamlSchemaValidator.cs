using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BizSpec.Core.Validation;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Core.Loading;

/// <summary>Validates parsed YAML values against the same embedded schemas used by editors.</summary>
public static class YamlSchemaValidator
{
    private const int MaxYamlNodes = 100_000;
    private static readonly Lazy<IReadOnlyDictionary<string, JsonSchema>> Schemas = new(LoadSchemas);

    private static readonly HashSet<string> ContainerOnlyKeywords = new(StringComparer.Ordinal)
    {
        "properties",
        "patternProperties",
        "items",
        "prefixItems",
        "allOf",
        "then",
        "else",
        "if",
        "propertyNames",
    };

    private static readonly Regex HexIntRegex = new(@"^0x[0-9a-fA-F]+\z", RegexOptions.Compiled);
    private static readonly Regex OctIntRegex = new(@"^0o[0-7]+\z", RegexOptions.Compiled);
    private static readonly Regex DecIntRegex = new(@"^[+-]?[0-9]+\z", RegexOptions.Compiled);
    private static readonly Regex FloatRegex = new(@"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.Compiled);
    private static readonly Regex NonZeroDigitRegex = new(@"[1-9]", RegexOptions.Compiled);

    public static IReadOnlyList<Diagnostic> Validate(string relativeFile, string text,
        DiagnosticSeverity severity = DiagnosticSeverity.Error)
    {
        var normalized = relativeFile.Replace('\\', '/');
        var name = SchemaName(normalized);
        if (name is null)
            return [new Diagnostic(severity, relativeFile, "", "このモデルファイルに対応するスキーマが定義されていません。")];
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text));
            if (yaml.Documents.Count != 1)
                return [new Diagnostic(severity, relativeFile, "", "YAML ファイルにはちょうど 1 つのドキュメントが必要です。")];
            var nodeCount = 0;
            var value = ConvertNode(yaml.Documents[0].RootNode, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance), ref nodeCount);
            var result = Schemas.Value[name].Evaluate(JsonSerializer.SerializeToElement(value),
                new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
            return CollectErrors(result)
                .Select(e => new Diagnostic(severity, relativeFile, e.Location, FormatSchemaError(e.Keyword, e.Detail, e.EvaluationPath)))
                .Distinct()
                .ToList();
        }
        catch (YamlException ex)
        {
            return [new Diagnostic(severity, relativeFile, $"line {ex.Start.Line}", $"YAML 構文またはスキーマエラー: {ex.Message}")];
        }
        catch (InvalidDataException ex)
        {
            return [new Diagnostic(severity, relativeFile, "", ex.Message)];
        }
    }

    private static string FormatSchemaError(string keyword, string detail, string evaluationPath)
    {
        if (keyword == "" && evaluationPath.EndsWith("/additionalProperties", StringComparison.Ordinal))
            return $"スキーマ違反 (additionalProperties): 未定義の項目は指定できません（{detail}）";
        return keyword switch
        {
            "required" => $"スキーマ違反 (required): 必須項目が不足しています（{detail}）",
            "additionalProperties" => $"スキーマ違反 (additionalProperties): 未定義の項目は指定できません（{detail}）",
            "const" => $"スキーマ違反 (const): 仕様で定められた値と一致しません（{detail}）",
            "enum" => $"スキーマ違反 (enum): 許可されていない値です（{detail}）",
            "type" => $"スキーマ違反 (type): 値の型が一致しません（{detail}）",
            "pattern" => $"スキーマ違反 (pattern): 形式または空白制約を満たしていません（{detail}）",
            "minItems" => $"スキーマ違反 (minItems): 要素数が不足しています（{detail}）",
            "maxItems" => $"スキーマ違反 (maxItems): 要素数が上限を超えています（{detail}）",
            "uniqueItems" => $"スキーマ違反 (uniqueItems): 要素が重複しています（{detail}）",
            "anyOf" => $"スキーマ違反 (anyOf): いずれかの条件を満たす必要があります（{detail}）",
            "propertyNames" => $"スキーマ違反 (propertyNames): キー名の形式が仕様を満たしていません（{detail}）",
            "exclusiveMinimum" => $"スキーマ違反 (exclusiveMinimum): 下限を超過する値が必要です（{detail}）",
            "" => $"スキーマ違反 (false): この種別では指定できない項目です（{detail}）",
            _ => $"スキーマ違反 ({keyword}): {detail}",
        };
    }

    private static IEnumerable<(string Location, string Keyword, string Detail, string EvaluationPath)> CollectErrors(EvaluationResults result)
    {
        if (result.IsValid) yield break;

        var hasAnyOfError = result.Errors is not null && result.Errors.ContainsKey("anyOf");
        var emittedChildAdditionalProperty = false;
        var emittedAnyChild = false;

        if (result.Details is not null)
        {
            foreach (var child in result.Details)
            {
                if (child.IsValid) continue;
                var childEvalPath = child.EvaluationPath.ToString();
                if (hasAnyOfError && (childEvalPath.Contains("/anyOf/", StringComparison.Ordinal) || childEvalPath.EndsWith("/anyOf", StringComparison.Ordinal)))
                {
                    continue;
                }
                foreach (var error in CollectErrors(child))
                {
                    emittedAnyChild = true;
                    if (error.Keyword == "" && error.EvaluationPath.EndsWith("/additionalProperties", StringComparison.Ordinal))
                    {
                        emittedChildAdditionalProperty = true;
                    }
                    yield return error;
                }
            }
        }

        if (result.Errors is { Count: > 0 })
        {
            var location = result.InstanceLocation.ToString();
            var evalPath = result.EvaluationPath.ToString();
            foreach (var (keyword, detail) in result.Errors)
            {
                if (emittedAnyChild && ContainerOnlyKeywords.Contains(keyword)) continue;
                if (keyword == "additionalProperties" && emittedChildAdditionalProperty) continue;
                yield return (location, keyword, detail, evalPath);
            }
        }
    }

    private static JsonNode? ConvertNode(YamlNode node, HashSet<YamlNode> ancestors, ref int nodeCount)
    {
        if (++nodeCount > MaxYamlNodes)
            throw new InvalidDataException("YAML のノード数が上限を超えています（多重エイリアス展開または過大なファイル）。");
        if (!ancestors.Add(node))
            throw new InvalidDataException("循環参照する YAML エイリアスは JSON として表現できません。");
        try { return ConvertValue(node, ancestors, ref nodeCount); }
        finally { ancestors.Remove(node); }
    }

    private static JsonNode? ConvertValue(YamlNode node, HashSet<YamlNode> ancestors, ref int nodeCount)
    {
        var tag = node.Tag.IsEmpty ? null : node.Tag.Value;

        if (node is YamlMappingNode map)
        {
            if (tag is not null && tag != "tag:yaml.org,2002:map")
                throw new InvalidDataException($"未対応の YAML マッピングタグです: {tag}");
            var obj = new JsonObject();
            foreach (var (key, value) in map.Children)
            {
                if (key is not YamlScalarNode scalar || scalar.Value is null)
                    throw new InvalidDataException("YAML マッピングのキーは文字列である必要があります。");
                if (obj.ContainsKey(scalar.Value))
                    throw new InvalidDataException($"YAML マッピングのキー '{scalar.Value}' が重複しています。");
                obj.Add(scalar.Value, ConvertNode(value, ancestors, ref nodeCount));
            }
            return obj;
        }
        if (node is YamlSequenceNode sequence)
        {
            if (tag is not null && tag != "tag:yaml.org,2002:seq")
                throw new InvalidDataException($"未対応の YAML シーケンスタグです: {tag}");
            var arr = new JsonArray();
            foreach (var itemNode in sequence.Children)
            {
                arr.Add(ConvertNode(itemNode, ancestors, ref nodeCount));
            }
            return arr;
        }

        var item = (YamlScalarNode)node;
        var str = item.Value;
        if (tag == "tag:yaml.org,2002:str") return JsonValue.Create(str ?? "");
        if (tag is not null && tag is not ("tag:yaml.org,2002:int" or "tag:yaml.org,2002:float" or "tag:yaml.org,2002:bool" or "tag:yaml.org,2002:null"))
            throw new InvalidDataException($"未対応の YAML スカラータグです: {tag}");
        if (tag == "tag:yaml.org,2002:bool")
        {
            if (!TryParseYamlBool(str, out var taggedBoolean))
                throw new InvalidDataException("無効な YAML 真偽値です。");
            return JsonValue.Create(taggedBoolean);
        }
        if (tag == "tag:yaml.org,2002:null")
        {
            if (str is not (null or "" or "~" or "null" or "Null" or "NULL"))
                throw new InvalidDataException("無効な YAML null 値です。");
            return null;
        }
        if (tag == "tag:yaml.org,2002:int")
        {
            if (str is null || !TryParseYamlInt(str, out var taggedInt))
                throw new InvalidDataException("無効な YAML 整数値です。");
            return taggedInt;
        }
        if (tag == "tag:yaml.org,2002:float")
        {
            if (str is null || !TryParseYamlFloat(str, out var taggedFloat))
                throw new InvalidDataException("無効な YAML 浮動小数点値です。");
            return taggedFloat;
        }
        if (item.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (str is null or "" or "~" or "null" or "Null" or "NULL") return null;
            if (TryParseYamlBool(str, out var boolean)) return JsonValue.Create(boolean);
            if (TryParseYamlInt(str, out var intNode)) return intNode;
            if (TryParseYamlFloat(str, out var floatNode)) return floatNode;
        }
        return JsonValue.Create(str ?? "");
    }

    private static bool TryParseYamlBool(string? str, out bool value)
    {
        if (str is "true" or "True" or "TRUE")
        {
            value = true;
            return true;
        }
        if (str is "false" or "False" or "FALSE")
        {
            value = false;
            return true;
        }
        value = false;
        return false;
    }

    private static bool TryParseYamlInt(string str, out JsonNode? node)
    {
        if (HexIntRegex.IsMatch(str))
        {
            node = ParseRadix(str[2..], 16);
            return true;
        }
        if (OctIntRegex.IsMatch(str))
        {
            node = ParseRadix(str[2..], 8);
            return true;
        }
        if (DecIntRegex.IsMatch(str))
        {
            node = JsonNode.Parse(BigInteger.Parse(str, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
            return true;
        }
        node = null;
        return false;
    }

    private static JsonNode? ParseRadix(string digits, int radix)
    {
        BigInteger integer = 0;
        foreach (var digit in digits)
        {
            var value = digit <= '9' ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10;
            integer = integer * radix + value;
        }
        return JsonNode.Parse(integer.ToString(CultureInfo.InvariantCulture));
    }

    private static bool TryParseYamlFloat(string str, out JsonNode? node)
    {
        if (str is ".nan" or ".NaN" or ".NAN"
            or ".inf" or ".Inf" or ".INF"
            or "+.inf" or "+.Inf" or "+.INF"
            or "-.inf" or "-.Inf" or "-.INF")
            throw new InvalidDataException("無限大や NaN などの非有限 YAML 数値は JSON として表現できません。");

        if (!FloatRegex.IsMatch(str))
        {
            node = null;
            return false;
        }

        if (decimal.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && (number != 0m || !NonZeroDigitRegex.IsMatch(str)))
        {
            node = JsonValue.Create(number);
            return true;
        }
        if (double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var floating))
        {
            if (!double.IsFinite(floating))
                throw new InvalidDataException("無限大や NaN などの非有限 YAML 数値は JSON として表現できません。");
            node = JsonValue.Create(floating);
            return true;
        }
        node = null;
        return false;
    }

    public static bool IsKnownModelFile(string relativePath) => SchemaName(relativePath.Replace('\\', '/')) is not null;

    private static string? SchemaName(string path)
    {
        var parts = path.Split('/');
        if (path == "bizspec.yaml") return "manifest";
        if (path == "business/actors.yaml") return "actors";
        if (path == "business/objects.yaml") return "objects";
        if (path == "layouts/class-diagram.yaml") return "class-diagram";
        if (parts.Length == 3 && parts[0] == "business" && IsYamlFileName(parts[2]))
            return parts[1] switch { "tasks" => "task", "use-cases" => "business-use-case", _ => null };
        if (parts.Length == 3 && parts[0] == "systems" && !string.IsNullOrEmpty(parts[1]) && parts[2] == "system.yaml")
            return "system";
        if (parts.Length == 4 && parts[0] == "systems" && !string.IsNullOrEmpty(parts[1]) && IsYamlFileName(parts[3]))
            return parts[2] switch { "ui" => "ui", "use-cases" => "system-use-case", _ => null };
        if (parts.Length == 5 && parts[0] == "systems" && !string.IsNullOrEmpty(parts[1]) && parts[2] == "ui"
            && !string.IsNullOrEmpty(parts[3]) && IsYamlFileName(parts[4]))
            return "screen";
        return null;
    }

    private static bool IsYamlFileName(string fileName) =>
        fileName.Length > ".yaml".Length && fileName.EndsWith(".yaml", StringComparison.Ordinal);

    private static IReadOnlyDictionary<string, JsonSchema> LoadSchemas()
    {
        var assembly = typeof(YamlSchemaValidator).Assembly;
        string ReadWithVirtualId(string name)
        {
            var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name + ".schema.json", StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var node = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
            node["$id"] = $"https://bizspec.local/schemas/0.1/{name}.schema.json";
            return node.ToJsonString();
        }
        var options = new BuildOptions { Dialect = Dialect.Draft202012, SchemaRegistry = new SchemaRegistry() };
        JsonSchema.FromText(ReadWithVirtualId("common"), options);
        return new[] { "manifest", "actors", "objects", "task", "business-use-case", "system", "ui", "screen", "system-use-case", "class-diagram" }
            .ToDictionary(name => name, name => JsonSchema.FromText(ReadWithVirtualId(name), options));
    }
}
