using BizSpec.Uml;

namespace BizSpec.Uml.Tests;

public sealed class ClassModelTests
{
    [Fact]
    public void ClassDiagramKeepsSemanticElementsIndependentFromRenderingOptions()
    {
        var diagram = new UmlClassDiagram("classes", "Sample クラス図")
        {
            Packages = [new UmlPackage("package:domain", "Domain")],
            Classes =
            [
                new UmlClass("class:account", "Account")
                {
                    PackageId = "package:domain",
                    IsAbstract = true,
                    Attributes =
                    [
                        new UmlAttribute("class:account:balance", "balance")
                        {
                            Type = "Money",
                            Visibility = UmlVisibility.Private,
                            Multiplicity = "1",
                        },
                    ],
                    Operations =
                    [
                        new UmlOperation("class:account:close", "close")
                        {
                            Visibility = UmlVisibility.Public,
                            ReturnType = "void",
                        },
                    ],
                },
            ],
        };

        Assert.Equal("classes", diagram.Id);
        Assert.Equal("Account", diagram.Classes[0].Name);
        Assert.Equal("Money", diagram.Classes[0].Attributes[0].Type);
        Assert.Equal("void", diagram.Classes[0].Operations[0].ReturnType);
    }
}
