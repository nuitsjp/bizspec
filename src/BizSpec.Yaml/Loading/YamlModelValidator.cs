using BizSpec.Core.Validation;

namespace BizSpec.Yaml.Loading;

public static class YamlModelValidator
{
    public static ValidationResult LoadAndValidate(
        string rootDir,
        IReadOnlyDictionary<string, string>? overrides = null,
        bool rethrowIoErrors = false,
        bool loadImages = true)
    {
        var (model, diagnostics) = new ModelLoader().Load(rootDir, overrides, rethrowIoErrors, loadImages);
        return new ModelValidator().Validate(model, diagnostics);
    }
}
