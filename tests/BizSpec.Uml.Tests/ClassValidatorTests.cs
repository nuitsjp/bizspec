using BizSpec.Uml;

namespace BizSpec.Uml.Tests;

public sealed class ClassValidatorTests
{
    [Fact]
    public void ValidClassDiagramHasNoDiagnostics()
    {
        var diagram = new UmlClassDiagram("classes", "Sample")
        {
            Classes =
            [
                new UmlClass("class:a", "A")
                {
                    Attributes = [new UmlAttribute("id", "id")],
                },
                new UmlClass("class:b", "B")
                {
                    IsInterface = true,
                    Attributes = [new UmlAttribute("id", "id")],
                },
            ],
            Relationships =
            [new UmlClassRelationship("rel:realizes", UmlRelationshipKind.Realization, "class:a", "class:b")],
        };

        Assert.Empty(UmlValidator.Validate(diagram));
    }

    [Fact]
    public void ValidatorReportsDuplicateAndMissingRelationshipReferences()
    {
        var diagram = new UmlClassDiagram("classes", "Sample")
        {
            Classes = [new UmlClass("class:a", "A"), new UmlClass("class:a", "Duplicate")],
            Relationships = [new UmlClassRelationship("rel:missing", UmlRelationshipKind.Dependency, "class:a", "class:nope")],
        };

        var diagnostics = UmlValidator.Validate(diagram);
        Assert.Contains(diagnostics, d => d.Code == "duplicate_id");
        Assert.Contains(diagnostics, d => d.Code == "missing_target");
    }

    [Fact]
    public void ValidatorReportsGeneralizationCycle()
    {
        var diagram = new UmlClassDiagram("classes", "Sample")
        {
            Classes = [new UmlClass("class:a", "A"), new UmlClass("class:b", "B")],
            Relationships =
            [
                new UmlClassRelationship("rel:ab", UmlRelationshipKind.Generalization, "class:a", "class:b"),
                new UmlClassRelationship("rel:ba", UmlRelationshipKind.Generalization, "class:b", "class:a"),
            ],
        };

        Assert.Contains(UmlValidator.Validate(diagram), d => d.Code == "generalization_cycle");
    }

    [Fact]
    public void ValidatorInterpretsAssociationEndsByClassifierAndChecksMultiplicity()
    {
        var valid = new UmlClassDiagram("classes", "Sample")
        {
            Classes = [new UmlClass("class:a", "A"), new UmlClass("class:b", "B")],
            Relationships =
            [
                new UmlClassRelationship("rel:ab", UmlRelationshipKind.Association, "class:a", "class:b")
                {
                    Ends =
                    [
                        new UmlAssociationEnd("end:b", "class:b") { Multiplicity = "0..*" },
                        new UmlAssociationEnd("end:a", "class:a") { Multiplicity = "1" },
                    ],
                },
            ],
        };

        Assert.Empty(UmlValidator.Validate(valid));

        var invalid = valid with
        {
            Relationships =
            [
                valid.Relationships[0] with
                {
                    Ends =
                    [
                        new UmlAssociationEnd("end:b", "class:b") { Multiplicity = "2..1" },
                        new UmlAssociationEnd("end:a", "class:a") { Multiplicity = "1" },
                    ],
                },
            ],
        };
        Assert.Contains(UmlValidator.Validate(invalid), diagnostic => diagnostic.Code == "invalid_multiplicity");
    }

    [Fact]
    public void ValidatorRejectsTwoOperationReturnRepresentationsWithJapaneseMessage()
    {
        var diagram = new UmlClassDiagram("classes", "Sample")
        {
            Classes =
            [
                new UmlClass("class:a", "A")
                {
                    Operations =
                    [
                        new UmlOperation("op:a", "run")
                        {
                            ReturnType = "Result",
                            Parameters =
                            [
                                new UmlParameter("result", "result")
                                {
                                    Direction = UmlParameterDirection.Return,
                                    Type = "Result",
                                },
                            ],
                        },
                    ],
                },
            ],
        };

        var diagnostic = Assert.Single(UmlValidator.Validate(diagram), item => item.Code == "duplicate_return_value");
        Assert.Contains("戻り値", diagnostic.Message);
    }
}
