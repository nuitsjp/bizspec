using System.Globalization;
using System.Xml.Linq;
using BizSpec.Core.Generation;
using BizSpec.Core.Models;

namespace BizSpec.Tests;

public sealed class ActivityLabelPlacementTests
{
    [Fact]
    public void CreditCheck_GuardLabelsAvoidNodesAndEachOtherDeterministically()
    {
        var model = new BizSpecModel
        {
            Manifest = new Manifest { Name = "order-management" },
            Actors = [],
            Objects = [],
            Tasks =
            [
                new BusinessTask
                {
                    Id = "credit-check",
                    Name = "与信確認",
                    Kind = "service",
                    Outcomes =
                    [
                        new TaskOutcome { Id = "approved", Name = "自動承認" },
                        new TaskOutcome { Id = "needs-approval", Name = "上長承認" },
                        new TaskOutcome { Id = "rejected", Name = "与信不可" },
                    ],
                },
            ],
            BusinessUseCases = [],
            Systems = [],
        };
        var useCase = new SystemUseCase
        {
            Id = "credit-check",
            Kind = "service",
            Refines = "credit-check",
            Name = "与信確認サービス",
            Nodes =
            [
                new ServiceNode { Id = "start", Kind = "start" },
                new ServiceNode { Id = "load-info", Kind = "action", Name = "顧客情報と注文金額を取得する" },
                new ServiceNode { Id = "check-customer", Kind = "decision", Name = "顧客種別を判定する" },
                new ServiceNode { Id = "check-existing-amount", Kind = "decision", Name = "既存顧客の注文金額を判定する" },
                new ServiceNode { Id = "check-new-amount", Kind = "decision", Name = "新規顧客の注文金額を判定する" },
                new ServiceNode { Id = "end-approved", Kind = "end", Outcome = "approved" },
                new ServiceNode { Id = "end-needs-approval", Kind = "end", Outcome = "needs-approval" },
                new ServiceNode { Id = "end-rejected", Kind = "end", Outcome = "rejected" },
            ],
            Transitions =
            [
                new ServiceTransition { Id = "t-start", From = "start", To = "load-info" },
                new ServiceTransition { Id = "t-to-customer", From = "load-info", To = "check-customer" },
                new ServiceTransition { Id = "t-existing", From = "check-customer", To = "check-existing-amount", Guard = "既存顧客" },
                new ServiceTransition { Id = "t-new", From = "check-customer", To = "check-new-amount", Guard = "新規顧客" },
                new ServiceTransition { Id = "t-existing-approved", From = "check-existing-amount", To = "end-approved", Guard = "100万円未満" },
                new ServiceTransition { Id = "t-existing-approval", From = "check-existing-amount", To = "end-needs-approval", Guard = "100万円以上" },
                new ServiceTransition { Id = "t-new-approved", From = "check-new-amount", To = "end-approved", Guard = "10万円未満" },
                new ServiceTransition { Id = "t-new-approval", From = "check-new-amount", To = "end-needs-approval", Guard = "10万円以上100万円未満" },
                new ServiceTransition { Id = "t-new-rejected", From = "check-new-amount", To = "end-rejected", Guard = "100万円以上" },
            ],
        };

        var renderer = new ActivitySvgRenderer();
        var svg = renderer.Render(model, useCase);
        var secondRender = renderer.Render(model, useCase);

        Assert.Equal(svg, secondRender);

        var document = XElement.Parse(svg);
        var guardPills = document
            .Descendants("g")
            .Where(element => element.Attribute("class")?.Value == "pill")
            .Select(element =>
            (
                Text: element.Element("text")?.Value ?? "",
                Rect: ReadRect(element.Element("rect")!)
            ))
            .ToList();

        Assert.Equal(7, guardPills.Count);
        for (var i = 0; i < guardPills.Count; i++)
        {
            for (var j = i + 1; j < guardPills.Count; j++)
            {
                Assert.False(
                    Overlaps(guardPills[i].Rect, guardPills[j].Rect),
                    $"Guard labels overlap: {guardPills[i].Text} / {guardPills[j].Text}");
            }
        }

        var nodeRects = document
            .Descendants("rect")
            .Where(element => (element.Attribute("class")?.Value ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("fb", StringComparer.Ordinal))
            .Select(ReadRect)
            .ToList();
        Assert.NotEmpty(nodeRects);
        foreach (var guard in guardPills)
        {
            Assert.DoesNotContain(nodeRects, node => Overlaps(guard.Rect, node));
        }
    }

    private static (double X1, double Y1, double X2, double Y2) ReadRect(XElement element)
    {
        static double Number(XElement source, string name) =>
            double.Parse(source.Attribute(name)!.Value, CultureInfo.InvariantCulture);

        var x = Number(element, "x");
        var y = Number(element, "y");
        return (x, y, x + Number(element, "width"), y + Number(element, "height"));
    }

    private static bool Overlaps(
        (double X1, double Y1, double X2, double Y2) a,
        (double X1, double Y1, double X2, double Y2) b) =>
        a.X1 < b.X2 && b.X1 < a.X2 && a.Y1 < b.Y2 && b.Y1 < a.Y2;
}
