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
    private static readonly Lazy<IReadOnlyDictionary<string, JsonSchema>> Schemas = new(LoadSchemas);

    public static IReadOnlyList<Diagnostic> Validate(string relativeFile, string text,
        DiagnosticSeverity severity = DiagnosticSeverity.Error)
    {
        var name = SchemaName(relativeFile.Replace('\\', '/'));
        if (name is null)
            return [new Diagnostic(severity, relativeFile, "", "No schema is defined for this model file.")];
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text));
            if (yaml.Documents.Count != 1)
                return [new Diagnostic(severity, relativeFile, "", "Exactly one YAML document is required.")];
            var value = ConvertNode(yaml.Documents[0].RootNode, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance));
            var result = Schemas.Value[name].Evaluate(JsonSerializer.SerializeToElement(value),
                new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
            return Errors(result).SelectMany(r => r.Errors!.Select(error =>
                new Diagnostic(severity, relativeFile, r.InstanceLocation.ToString(),
                    FormatSchemaError(error.Key, error.Value, r.EvaluationPath.ToString())))).Distinct().ToList();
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
            "exclusiveMinimum" => $"スキーマ違反 (exclusiveMinimum): 下限を超過する値が必要です（{detail}）",
            "" => $"スキーマ違反 (false): この種別では指定できない項目です（{detail}）",
            _ => $"スキーマ違反 ({keyword}): {detail}",
        };
    }

    private static IEnumerable<EvaluationResults> Errors(EvaluationResults result)
    {
        if (result.IsValid) yield break;
        if (result.Errors is not null && result.Errors.ContainsKey("anyOf"))
        {
            yield return result;
            yield break;
        }
        var emittedChild = false;
        if (result.Details is not null)
        {
            foreach (var child in result.Details)
            {
                foreach (var error in Errors(child))
                {
                    emittedChild = true;
                    yield return error;
                }
            }
        }
        if (!emittedChild && result.Errors is { Count: > 0 })
            yield return result;
    }

    private static JsonNode? ConvertNode(YamlNode node, HashSet<YamlNode> ancestors)
    {
        if (!ancestors.Add(node)) throw new InvalidDataException("Recursive YAML aliases cannot be represented as JSON.");
        try { return ConvertValue(node, ancestors); }
        finally { ancestors.Remove(node); }
    }

    private static JsonNode? ConvertValue(YamlNode node, HashSet<YamlNode> ancestors)
    {
        if (node is YamlMappingNode map)
        {
            var obj = new JsonObject();
            foreach (var (key, value) in map.Children)
            {
                if (key is not YamlScalarNode scalar || scalar.Value is null)
                    throw new InvalidDataException("YAML マッピングのキーは文字列である必要があります。");
                if (obj.ContainsKey(scalar.Value))
                    throw new InvalidDataException($"YAML マッピングのキー '{scalar.Value}' が重複しています。");
                obj.Add(scalar.Value, ConvertNode(value, ancestors));
            }
            return obj;
        }
        if (node is YamlSequenceNode sequence)
            return new JsonArray(sequence.Children.Select(n => ConvertNode(n, ancestors)).ToArray());
        var item = (YamlScalarNode)node;
        var str = item.Value;
        var tag = item.Tag.IsEmpty ? null : item.Tag.Value;
        if (tag == "tag:yaml.org,2002:str") return JsonValue.Create(str ?? "");
        if (tag is not null && tag is not ("tag:yaml.org,2002:int" or "tag:yaml.org,2002:float" or "tag:yaml.org,2002:bool" or "tag:yaml.org,2002:null"))
            throw new InvalidDataException($"Unsupported YAML scalar tag: {tag}");
        if (tag == "tag:yaml.org,2002:bool")
        {
            if (!bool.TryParse(str, out var taggedBoolean)) throw new InvalidDataException("Invalid YAML boolean.");
            return JsonValue.Create(taggedBoolean);
        }
        if (tag == "tag:yaml.org,2002:null")
        {
            if (str is not (null or "" or "~" or "null" or "Null" or "NULL"))
                throw new InvalidDataException("Invalid YAML null.");
            return null;
        }
        if (tag == "tag:yaml.org,2002:int")
        {
            if (str is null || !TryParseYamlInt(str, out var taggedInt))
                throw new InvalidDataException("Invalid YAML integer.");
            return taggedInt;
        }
        if (tag == "tag:yaml.org,2002:float")
        {
            if (str is null || !TryParseYamlFloat(str, out var taggedFloat))
                throw new InvalidDataException("Invalid YAML float.");
            return taggedFloat;
        }
        if (item.Style is ScalarStyle.Plain or ScalarStyle.Any)
        {
            if (str is null or "" or "~" or "null" or "Null" or "NULL") return null;
            if (bool.TryParse(str, out var boolean)) return JsonValue.Create(boolean);
            if (TryParseYamlInt(str, out var intNode)) return intNode;
            if (TryParseYamlFloat(str, out var floatNode)) return floatNode;
        }
        return JsonValue.Create(str ?? "");
    }

    private static bool TryParseYamlInt(string str, out JsonNode? node)
    {
        if (Regex.IsMatch(str, @"^[+-]?0[xo][0-9a-fA-F]+$"))
        {
            var negative = str.StartsWith('-');
            var digits = str.TrimStart('+', '-');
            var radix = digits[1] == 'x' ? 16 : 8;
            BigInteger integer = 0;
            foreach (var digit in digits[2..])
            {
                var value = digit <= '9' ? digit - '0' : char.ToLowerInvariant(digit) - 'a' + 10;
                if (value >= radix) throw new InvalidDataException("Invalid YAML integer.");
                integer = integer * radix + value;
            }
            node = JsonNode.Parse((negative ? -integer : integer).ToString(CultureInfo.InvariantCulture));
            return true;
        }
        if (Regex.IsMatch(str, @"^[+-]?[0-9]+$"))
        {
            node = JsonNode.Parse(BigInteger.Parse(str, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
            return true;
        }
        node = null;
        return false;
    }

    private static bool TryParseYamlFloat(string str, out JsonNode? node)
    {
        if (str.Equals(".nan", StringComparison.OrdinalIgnoreCase) ||
            str.TrimStart('+', '-').Equals(".inf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Non-finite YAML numbers cannot be represented as JSON.");
        if (decimal.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            node = JsonValue.Create(number);
            return true;
        }
        if (double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out var floating))
        {
            if (!double.IsFinite(floating))
                throw new InvalidDataException("Non-finite YAML numbers cannot be represented as JSON.");
            node = JsonValue.Create(floating);
            return true;
        }
        node = null;
        return false;
    }

    private static string? SchemaName(string path)
    {
        var parts = path.Split('/');
        if (path == "bizspec.yaml") return "manifest";
        if (path == "business/actors.yaml") return "actors";
        if (path == "business/objects.yaml") return "objects";
        if (path == "layouts/class-diagram.yaml") return "class-diagram";
        if (parts.Length == 3 && parts[0] == "business")
            return parts[1] switch { "tasks" => "task", "use-cases" => "business-use-case", _ => null };
        if (parts.Length == 3 && parts[0] == "systems" && parts[2] == "system.yaml") return "system";
        if (parts.Length == 4 && parts[0] == "systems")
            return parts[2] switch { "ui" => "ui", "use-cases" => "system-use-case", _ => null };
        return null;
    }

    private static IReadOnlyDictionary<string, JsonSchema> LoadSchemas()
    {
        var assembly = typeof(YamlSchemaValidator).Assembly;
        string Read(string name)
        {
            var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name + ".schema.json", StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        var options = new BuildOptions { Dialect = Dialect.Draft202012, SchemaRegistry = new SchemaRegistry() };
        JsonSchema.FromText(Read("common"), options);
        return new[] { "manifest", "actors", "objects", "task", "business-use-case", "system", "ui", "system-use-case", "class-diagram" }
            .ToDictionary(name => name, name => JsonSchema.FromText(Read(name), options));
    }
}
