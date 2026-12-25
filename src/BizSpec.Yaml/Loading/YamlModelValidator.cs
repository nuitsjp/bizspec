using BizSpec.Core.Validation;

namespace BizSpec.Yaml.Loading;

public static class YamlModelValidator
{
    public static ValidationResult LoadAndValidate(
        string rootDir,
        bool rethrowIoErrors = false,
        bool loadImages = true) =>
        LoadAndValidate(rootDir, null, rethrowIoErrors, loadImages);

    internal static ValidationResult LoadAndValidate(
        string rootDir,
        PendingYaml? edit,
        bool rethrowIoErrors = false,
        bool loadImages = true,
        Dictionary<string, ValidatedYaml>? cache = null)
    {
        var (model, diagnostics) = new ModelLoader { Edit = edit, Cache = cache }.Load(rootDir, rethrowIoErrors, loadImages);
        return new ModelValidator().Validate(model, diagnostics);
    }
}
