using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BizSpec.Core.Validation;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace BizSpec.Yaml.Loading;

/// <summary>Validates parsed YAML values against the same embedded schemas used by editors.</summary>
public static partial class YamlSchemaValidator
{
    private const int MaxYamlNodes = 100_000;
    private static readonly Lazy<IReadOnlyDictionary<string, JsonSchema>> Schemas = new(LoadSchemas);

    private static readonly EvaluationOptions FlagOptions = new() { OutputFormat = OutputFormat.Flag };
    private static readonly EvaluationOptions HierarchicalOptions = new() { OutputFormat = OutputFormat.Hierarchical };

    internal static readonly JsonSerializerOptions ModelJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false),
            new FlexibleScalarStringConverter()
        },
    };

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

    [GeneratedRegex(@"^0x[0-9a-fA-F]+\z")]
    private static partial Regex HexIntRegex();

    [GeneratedRegex(@"^0o[0-7]+\z")]
    private static partial Regex OctIntRegex();

    [GeneratedRegex(@"^[+-]?[0-9]+\z")]
    private static partial Regex DecIntRegex();

    [GeneratedRegex(@"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex FloatRegex();

    [GeneratedRegex(@"[1-9]")]
    private static partial Regex NonZeroDigitRegex();

    public static IReadOnlyList<Diagnostic> Validate(string relativeFile, string text,
        DiagnosticSeverity severity = DiagnosticSeverity.Error)
    {
        var (doc, diagnostics) = ValidateAndParse(relativeFile, text, severity);
        doc?.Dispose();
        return diagnostics;
    }

    internal static (JsonDocument? Document, IReadOnlyList<Diagnostic> Diagnostics) ValidateAndParse(
        string relativeFile,
        string text,
        DiagnosticSeverity severity = DiagnosticSeverity.Error,
        YamlDocument? parsed = null)
    {
        var normalized = relativeFile.Contains('\\') ? relativeFile.Replace('\\', '/') : relativeFile;
        var name = SchemaName(normalized);
        if (name is null)
            return (null, [new Diagnostic(severity, relativeFile, "", "このモデルファイルに対応するスキーマが定義されていません。")]);

        JsonDocument doc;
        try
        {
            parsed ??= ParseDocument(text);
            var buffer = new ArrayBufferWriter<byte>(Math.Max(256, text.Length));
            using (var writer = new Utf8JsonWriter(buffer))
            {
                var nodeCount = 0;
                WriteNode(writer, parsed.RootNode, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance), ref nodeCount);
            }

            doc = JsonDocument.Parse(buffer.WrittenMemory);
        }
        catch (YamlException ex)
        {
            return (null, [new Diagnostic(severity, relativeFile, $"line {ex.Start.Line}", $"YAML 構文またはスキーマエラー: {ex.Message}")]);
        }
        catch (InvalidDataException ex)
        {
            return (null, [new Diagnostic(severity, relativeFile, "", ex.Message)]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return (null, [new Diagnostic(severity, relativeFile, "", $"YAML を読み込めませんでした。{ex.Message}")]);
        }

        try
        {
            var schema = Schemas.Value[name];
            var fastResult = schema.Evaluate(doc.RootElement, FlagOptions);
            if (fastResult.IsValid)
                return (doc, []);

            var detailed = schema.Evaluate(doc.RootElement, HierarchicalOptions);
            var rawErrors = new List<(string Location, string Keyword, string Detail, string EvaluationPath)>();
            CollectErrors(detailed, rawErrors);
            var diagnostics = new List<Diagnostic>(rawErrors.Count);
            var seen = new HashSet<Diagnostic>();
            foreach (var e in rawErrors)
            {
                var diag = new Diagnostic(severity, relativeFile, e.Location, FormatSchemaError(e.Keyword, e.Detail, e.EvaluationPath));
                if (seen.Add(diag)) diagnostics.Add(diag);
            }
            doc.Dispose();
            return (null, diagnostics);
        }
        catch
        {
            doc.Dispose();
            throw;
        }
    }

    internal static YamlDocument ParseDocument(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        if (yaml.Documents.Count != 1)
            throw new InvalidDataException("YAML ファイルにはちょうど 1 つのドキュメントが必要です。");
        return yaml.Documents[0];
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
            "minimum" => $"スキーマ違反 (minimum): 下限以上の値が必要です（{detail}）",
            "exclusiveMinimum" => $"スキーマ違反 (exclusiveMinimum): 下限を超過する値が必要です（{detail}）",
            "" => $"スキーマ違反 (false): この種別では指定できない項目です（{detail}）",
            _ => $"スキーマ違反 ({keyword}): {detail}",
        };
    }

    private static void CollectErrors(
        EvaluationResults result,
        List<(string Location, string Keyword, string Detail, string EvaluationPath)> output)
    {
        if (result.IsValid) return;

        var hasAnyOfError = result.Errors is not null && result.Errors.ContainsKey("anyOf");
        var emittedChildAdditionalProperty = false;
        var emittedAnyChild = false;

        if (result.Details is not null)
        {
            foreach (var child in result.Details)
            {
                if (child.IsValid) continue;
                if (hasAnyOfError)
                {
                    var childEvalPath = child.EvaluationPath.ToString();
                    if (childEvalPath.Contains("/anyOf/", StringComparison.Ordinal)
                        || childEvalPath.EndsWith("/anyOf", StringComparison.Ordinal))
                    {
                        continue;
                    }
                }
                var before = output.Count;
                CollectErrors(child, output);
                if (output.Count > before)
                {
                    emittedAnyChild = true;
                    for (var i = before; i < output.Count; i++)
                    {
                        if (output[i].Keyword == ""
                            && output[i].EvaluationPath.EndsWith("/additionalProperties", StringComparison.Ordinal))
                        {
                            emittedChildAdditionalProperty = true;
                            break;
                        }
                    }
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
                output.Add((location, keyword, detail, evalPath));
            }
        }
    }

    private static void WriteNode(Utf8JsonWriter writer, YamlNode node, HashSet<YamlNode> ancestors, ref int nodeCount)
    {
        if (++nodeCount > MaxYamlNodes)
            throw new InvalidDataException("YAML のノード数が上限を超えています（多重エイリアス展開または過大なファイル）。");
        if (!ancestors.Add(node))
            throw new InvalidDataException("循環参照する YAML エイリアスは JSON として表現できません。");
        try { WriteValue(writer, node, ancestors, ref nodeCount); }
        finally { ancestors.Remove(node); }
    }

    private static void WriteValue(Utf8JsonWriter writer, YamlNode node, HashSet<YamlNode> ancestors, ref int nodeCount)
    {
        var tag = node.Tag.IsEmpty ? null : node.Tag.Value;

        if (node is YamlMappingNode map)
        {
            if (tag is not null && tag != "tag:yaml.org,2002:map")
                throw new InvalidDataException($"未対応の YAML マッピングタグです: {tag}");
            writer.WriteStartObject();
            var seenKeys = map.Children.Count > 1
                ? new HashSet<string>(map.Children.Count, StringComparer.Ordinal)
                : null;
            foreach (var (key, value) in map.Children)
            {
                if (key is not YamlScalarNode scalar || scalar.Value is null)
                    throw new InvalidDataException("YAML マッピングのキーは文字列である必要があります。");
                if (seenKeys is not null && !seenKeys.Add(scalar.Value))
                    throw new InvalidDataException($"YAML マッピングのキー '{scalar.Value}' が重複しています。");
                writer.WritePropertyName(scalar.Value);
                WriteNode(writer, value, ancestors, ref nodeCount);
            }
            writer.WriteEndObject();
            return;
        }

        if (node is YamlSequenceNode sequence)
        {
            if (tag is not null && tag != "tag:yaml.org,2002:seq")
                throw new InvalidDataException($"未対応の YAML シーケンスタグです: {tag}");
            writer.WriteStartArray();
            foreach (var itemNode in sequence.Children)
            {
                WriteNode(writer, itemNode, ancestors, ref nodeCount);
            }
            writer.WriteEndArray();
            return;
        }

        var item = (YamlScalarNode)node;
        var str = item.Value;
        if (tag == "tag:yaml.org,2002:str")
        {
            writer.WriteStringValue(str ?? "");
            return;
        }
        if (tag is not null && tag is not ("tag:yaml.org,2002:int" or "tag:yaml.org,2002:float" or "tag:yaml.org,2002:bool" or "tag:yaml.org,2002:null"))
            throw new InvalidDataException($"未対応の YAML スカラータグです: {tag}");

        if (tag == "tag:yaml.org,2002:bool")
        {
            if (!TryParseYamlBool(str, out var taggedBoolean))
                throw new InvalidDataException("無効な YAML 真偽値です。");
            writer.WriteBooleanValue(taggedBoolean);
            return;
        }
        if (tag == "tag:yaml.org,2002:null")
        {
            if (str is not (null or "" or "~" or "null" or "Null" or "NULL"))
                throw new InvalidDataException("無効な YAML null 値です。");
            writer.WriteNullValue();
            return;
        }
        if (tag == "tag:yaml.org,2002:int")
        {
            if (str is null || !TryWriteYamlInt(writer, str))
                throw new InvalidDataException("無効な YAML 整数値です。");
            return;
        }
        if (tag == "tag:yaml.org,2002:float")
        {
            if (str is null || !TryWriteYamlFloat(writer, str))
                throw new InvalidDataException("無効な YAML 浮動小数点値です。");
            return;
        }

        if (item.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (str is null or "" or "~" or "null" or "Null" or "NULL")
            {
                writer.WriteNullValue();
                return;
            }
            if (TryParseYamlBool(str, out var boolean))
            {
                writer.WriteBooleanValue(boolean);
                return;
            }
            var first = str[0];
            if ((first >= '0' && first <= '9') || first is '+' or '-' or '.')
            {
                if (TryWriteYamlInt(writer, str)) return;
                if (TryWriteYamlFloat(writer, str)) return;
            }
        }
        writer.WriteStringValue(str ?? "");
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

    private static bool TryWriteYamlInt(Utf8JsonWriter writer, string str)
    {
        if (str.Length >= 3 && str[0] == '0')
        {
            if (str[1] == 'x' && HexIntRegex().IsMatch(str))
            {
                WriteRadix(writer, str.AsSpan(2), 16);
                return true;
            }
            if (str[1] == 'o' && OctIntRegex().IsMatch(str))
            {
                WriteRadix(writer, str.AsSpan(2), 8);
                return true;
            }
        }
        if (DecIntRegex().IsMatch(str))
        {
            if (long.TryParse(str, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var longVal))
            {
                writer.WriteNumberValue(longVal);
            }
            else
            {
                var big = BigInteger.Parse(str, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                writer.WriteRawValue(big.ToString(CultureInfo.InvariantCulture), skipInputValidation: true);
            }
            return true;
        }
        return false;
    }

    private static void WriteRadix(Utf8JsonWriter writer, ReadOnlySpan<char> digits, int radix)
    {
        BigInteger integer = 0;
        foreach (var digit in digits)
        {
            var value = digit <= '9' ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10;
            integer = integer * radix + value;
        }
        if (integer >= long.MinValue && integer <= long.MaxValue)
        {
            writer.WriteNumberValue((long)integer);
        }
        else
        {
            writer.WriteRawValue(integer.ToString(CultureInfo.InvariantCulture), skipInputValidation: true);
        }
    }

    private static bool TryWriteYamlFloat(Utf8JsonWriter writer, string str)
    {
        if (str is ".nan" or ".NaN" or ".NAN"
            or ".inf" or ".Inf" or ".INF"
            or "+.inf" or "+.Inf" or "+.INF"
            or "-.inf" or "-.Inf" or "-.INF")
            throw new InvalidDataException("無限大や NaN などの非有限 YAML 数値は JSON として表現できません。");

        if (!FloatRegex().IsMatch(str))
            return false;

        if (decimal.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && (number != 0m || !NonZeroDigitRegex().IsMatch(str)))
        {
            writer.WriteNumberValue(number);
            return true;
        }
        if (double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var floating))
        {
            if (!double.IsFinite(floating))
                throw new InvalidDataException("無限大や NaN などの非有限 YAML 数値は JSON として表現できません。");
            writer.WriteNumberValue(floating);
            return true;
        }
        return false;
    }

    public static bool IsKnownModelFile(string relativePath) =>
        SchemaName(relativePath.Contains('\\') ? relativePath.Replace('\\', '/') : relativePath) is not null;

    private static string? SchemaName(string path)
    {
        if (path == "bizspec.yaml") return "manifest";
        if (path == "business/actors.yaml") return "actors";
        if (path == "business/objects.yaml") return "objects";
        if (path == "layouts/class-diagram.yaml") return "class-diagram";
        if (path == "layouts/bpmn.yaml") return "bpmn";
        if (path == "layouts/screens.yaml") return "screens-layout";
        var parts = path.Split('/');
        if (parts.Length == 3 && parts[0] == "business" && parts[1] == "bpmn" && IsYamlFileName(parts[2]))
            return "bpmn-model";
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
        var resourceNames = assembly.GetManifestResourceNames();
        string ReadWithVirtualId(string name)
        {
            var suffix = "." + name + ".schema.json";
            var resource = resourceNames.Single(n => n.EndsWith(suffix, StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var node = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
            node["$id"] = $"https://bizspec.local/schemas/0.1/{name}.schema.json";
            return node.ToJsonString();
        }
        var options = new BuildOptions { Dialect = Dialect.Draft202012, SchemaRegistry = new SchemaRegistry() };
        JsonSchema.FromText(ReadWithVirtualId("common"), options);
        return new[] { "manifest", "actors", "objects", "task", "business-use-case", "system", "ui", "screen", "system-use-case", "class-diagram", "bpmn", "bpmn-model", "screens-layout" }
            .ToDictionary(name => name, name => JsonSchema.FromText(ReadWithVirtualId(name), options), StringComparer.Ordinal);
    }

    private sealed class FlexibleScalarStringConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Number => reader.HasValueSequence
                    ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
                    : Encoding.UTF8.GetString(reader.ValueSpan),
                JsonTokenType.True => "true",
                JsonTokenType.False => "false",
                JsonTokenType.Null => null,
                _ => throw new JsonException($"文字列に変換できないトークンです: {reader.TokenType}"),
            };

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
