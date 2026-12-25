using System.Text;
using BizSpec.Core.Models;
using BizSpec.Core.Validation;

namespace BizSpec.Document;

public sealed partial class SingleFileHtmlBuilder
{
    private static string ScreenRoute(SystemDefinition sys, UserInterface ui, string screenId) =>
        $"/systems/{sys.Id}/ui/{ui.Id}/screens/{screenId}";

    private static string ScreenLink(SystemDefinition sys, UserInterface ui, Screen screen) =>
        $"<a href=\"#{SvgHelper.Esc(ScreenRoute(sys, ui, screen.Id))}\">{SvgHelper.Esc(screen.Name)}</a>";

    private static string RenderScreenSpecPage(
        HtmlRenderContext ctx,
        SystemDefinition sys,
        UserInterface ui,
        Screen screen,
        UiPageIndex uiIndex)
    {
        var isDevMode = ctx.IsDevMode;
        uiIndex.SpecsById.TryGetValue(screen.Id, out var spec);
        var screensById = uiIndex.ScreensById;
        var uiGraph = ctx.Analysis.GetUiGraph(ui);
        var uiRoute = $"/systems/{sys.Id}/ui/{ui.Id}";

        var sb = new StringBuilder();
        sb.Append("<header class=\"hero\">");
        sb.Append($"<div class=\"eyebrow\"><a href=\"#/systems\">システム</a> / <a href=\"#/systems/{SvgHelper.Esc(sys.Id)}\">{SvgHelper.Esc(sys.Name)}</a> / <a href=\"#{SvgHelper.Esc(uiRoute)}\">{SvgHelper.Esc(ui.Name)}</a> / 画面仕様</div>");
        sb.Append($"<h1>{Editable(screen.Name, ui.SourceFile, ["screens", $"id={screen.Id}", "name"], isDevMode)}</h1>");
        if (!string.IsNullOrWhiteSpace(screen.Description) || isDevMode)
        {
            sb.Append($"<p class=\"lead\">{Editable(screen.Description, ui.SourceFile, ["screens", $"id={screen.Id}", "description"], isDevMode)}</p>");
        }
        sb.Append("</header>");

        sb.Append("<section class=\"section\">");
        if (spec is null)
        {
            sb.Append("<p class=\"note\">この画面の画面仕様は未記述です。</p>");
        }
        else
        {
            var itemsById = ModelValidator.FlattenItems(spec.Items).ToFirstById(item => item.Id);
            var screenRoute = ScreenRoute(sys, ui, screen.Id);
            sb.Append("<div class=\"screen-inspector\">");
            if (spec.ImageData is { } image)
            {
                sb.Append("<div><h2>画面イメージ</h2>");
                sb.Append("<figure class=\"screen-image\"><div class=\"screen-frame\">");
                sb.Append($"<div class=\"screen-frame-bar\" aria-hidden=\"true\"><span class=\"screen-frame-dots\"><i></i><i></i><i></i></span><span class=\"screen-frame-title\">{SvgHelper.Esc(screen.Name)}</span></div>");
                // ADR-44（単一 HTML はデータ URI 埋め込み）・ADR-55（開発モードはローカルサーバー配信）・ADR-119（Web は別ファイル）
                var imgSrc = isDevMode
                    ? $"/api/images/{Uri.EscapeDataString(sys.Id)}/{Uri.EscapeDataString(ui.Id)}/{Uri.EscapeDataString(spec.Image!)}?v={image.ContentHash}"
                    : ctx.SaveMedia?.Invoke(image.MediaType, image.Content) ?? image.ToDataUri();
                sb.Append($"<div class=\"screen-image-map\"><img src=\"{SvgHelper.Esc(imgSrc)}\" loading=\"lazy\" alt=\"{SvgHelper.Esc(screen.Name)}の画面イメージ\">");
                if (ctx.Analysis.Model.ScreenLayout is { } layout)
                {
                    foreach (var position in layout.Items.Where(p => p.System == sys.Id && p.Ui == ui.Id && p.Screen == screen.Id))
                    {
                        var item = itemsById[position.Item];
                        var point = FormattableString.Invariant($"left:{position.X}%;top:{position.Y}%");
                        sb.Append($"<a class=\"screen-item-marker\" href=\"#{SvgHelper.Esc(screenRoute)}?anchor=item-{SvgHelper.Esc(item.Id)}\" data-screen-item=\"item-{SvgHelper.Esc(item.Id)}\" style=\"{point}\" aria-label=\"{SvgHelper.Esc(item.Name)}\" title=\"{SvgHelper.Esc(item.Name)}\"></a>");
                    }
                }
                sb.Append("</div></div></figure></div>");
            }

            RenderScreenItemDetails(sb, sys, ui, screen, spec, itemsById.Values, uiIndex, uiGraph);
            sb.Append("</div>");
            sb.Append("<h2>画面項目</h2>");
            var rows = new List<(string? Anchor, string[] Cells)>();
            var confirmations = uiIndex.ConfirmationsByScreen.TryGetValue(screen.Id, out var conf)
                ? conf
                : [];
            var messagesById = uiGraph.SpecIndexByScreenId.TryGetValue(screen.Id, out var specIndex)
                ? specIndex.MessagesById
                : spec.Messages.ToFirstById(m => m.Id);
            AppendScreenItemRows(rows, spec.Items, [], "", spec, messagesById, confirmations,
                ctx.Analysis.ObjectsById, screenRoute, isDevMode);
            sb.Append(RenderAnchoredTable(
                ["No.", "項目名", "区分", "コントロール", "ビジネスオブジェクト・属性", "型", "桁", "必須", "初期値", "入力チェック", "説明"],
                rows));
        }

        IReadOnlyDictionary<string, List<ScreenItem>> actionItemsByTransition =
            uiGraph.SpecIndexByScreenId.TryGetValue(screen.Id, out var sIdx)
                ? sIdx.OperationsByTransitionId
                : new Dictionary<string, List<ScreenItem>>(StringComparer.Ordinal);
        var operations = ui.Transitions
            .Where(t => string.Equals(t.From, screen.Id, StringComparison.Ordinal)
                        || (t.From == "*" && actionItemsByTransition.ContainsKey(t.Id)))
            .ToList();
        sb.Append("<h2>操作</h2>");
        if (operations.Count == 0)
        {
            sb.Append("<p class=\"note\">この画面から出る画面遷移はありません。</p>");
        }
        else
        {
            var passing = uiIndex.PassingByScreen.TryGetValue(screen.Id, out var p)
                ? p
                : [];
            sb.Append(RenderAnchoredTable(
                ["アクターの操作・イベント", "画面項目", "システムの振る舞い", "遷移先", "通るシナリオ"],
                operations.Select(t =>
                {
                    string itemCell;
                    if (actionItemsByTransition.TryGetValue(t.Id, out var items))
                    {
                        itemCell = SvgHelper.Esc(string.Join("、", items.Select(i => i.Name)));
                    }
                    else if (!string.IsNullOrWhiteSpace(t.NoOperationItem))
                    {
                        itemCell = $"<span class=\"note-inline\">画面項目なし（{Editable(t.NoOperationItem, ui.SourceFile, ["transitions", $"id={t.Id}", "no_operation_item"], isDevMode)}）</span>";
                    }
                    else if (spec is not null)
                    {
                        itemCell = "<span class=\"badge-warn\">未設定</span>";
                    }
                    else
                    {
                        itemCell = "—";
                    }

                    return ((string?)$"op-{t.Id}", new[]
                    {
                        Editable(t.Event, ui.SourceFile, ["transitions", $"id={t.Id}", "event"], isDevMode),
                        itemCell,
                        string.IsNullOrWhiteSpace(t.Effect) && !isDevMode ? "—" : Editable(t.Effect ?? "", ui.SourceFile, ["transitions", $"id={t.Id}", "effect"], isDevMode),
                        t.To == "*" || string.Equals(t.To, screen.Id, StringComparison.Ordinal)
                            ? "現在画面を維持"
                            : screensById.TryGetValue(t.To, out var dest) ? ScreenLink(sys, ui, dest) : SvgHelper.Esc(t.To),
                        passing.TryGetValue(t.Id, out var links) ? string.Join("<br>", links) : "—",
                    });
                }),
                firstColName: true));
        }

        var incoming = ui.Transitions
            .Where(t => string.Equals(t.To, screen.Id, StringComparison.Ordinal) && !string.Equals(t.From, screen.Id, StringComparison.Ordinal))
            .ToList();
        if (incoming.Count > 0)
        {
            sb.Append("<h2>この画面へ入る画面遷移</h2>");
            sb.Append(RenderTable(
                ["遷移元", "アクターの操作・イベント", "システムの振る舞い"],
                incoming.Select(t => new[]
                {
                    t.From == "*" ? "任意の画面" : screensById.TryGetValue(t.From, out var src) ? ScreenLink(sys, ui, src) : SvgHelper.Esc(t.From),
                    SvgHelper.Esc(t.Event),
                    string.IsNullOrWhiteSpace(t.Effect) ? "—" : SvgHelper.Esc(t.Effect),
                }),
                firstColName: true));
        }

        if (spec is not null && spec.Messages.Count > 0)
        {
            sb.Append("<h2>メッセージ</h2>");
            sb.Append(RenderTable(
                ["メッセージ", "表示条件"],
                spec.Messages.Select(m => new[]
                {
                    Editable(m.Text, spec.SourceFile, ["messages", $"id={m.Id}", "text"], isDevMode),
                    string.IsNullOrWhiteSpace(m.Condition) && !isDevMode ? "—" : Editable(m.Condition ?? "", spec.SourceFile, ["messages", $"id={m.Id}", "condition"], isDevMode),
                })));
        }

        var screenTransitionIds = ui.Transitions
            .Where(t => string.Equals(t.From, screen.Id, StringComparison.Ordinal) || string.Equals(t.To, screen.Id, StringComparison.Ordinal))
            .Select(t => t.Id)
            .ToHashSet(StringComparer.Ordinal);
        var useCases = sys.SystemUseCases
            .Where(u => u.Kind == "user" && string.Equals(u.Ui, ui.Id, StringComparison.Ordinal) && u.Scope.Any(screenTransitionIds.Contains))
            .OrderBy(u => u.Id, StringComparer.Ordinal)
            .ToList();
        if (useCases.Count > 0)
        {
            sb.Append("<h2>この画面を使うユーザーユースケース</h2>");
            sb.Append(RenderTable(
                ["ユーザーユースケース", "概要"],
                useCases.Select(u => new[]
                {
                    $"<a href=\"#/systems/{SvgHelper.Esc(sys.Id)}/use-cases/{SvgHelper.Esc(u.Id)}\">{SvgHelper.Esc(u.Name)}</a>",
                    SvgHelper.Esc(u.Summary),
                }),
                firstColName: true));
        }
        sb.Append("</section>");
        return sb.ToString();
    }

    private static string SystemTestCaseLink(SystemDefinition system, SystemUseCase useCase, SystemScenario scenario) =>
        $"<a href=\"#/tests/systems/{SvgHelper.Esc(system.Id)}/{SvgHelper.Esc(useCase.Id)}?case={SvgHelper.Esc(scenario.Id)}\">{SvgHelper.Esc(scenario.Name)}</a>";

    private static void RenderScreenItemDetails(StringBuilder sb, SystemDefinition system, UserInterface ui,
        Screen screen, ScreenSpec spec, IEnumerable<ScreenItem> items, UiPageIndex index, UiFlowGraph graph)
    {
        if (spec.Items.Count == 0) return;

        var messages = spec.Messages.ToFirstById(message => message.Id);
        var route = ScreenRoute(system, ui, screen.Id);

        sb.Append("<div class=\"screen-item-details\"><h2>項目の詳細</h2>");
        sb.Append("<p class=\"note\" data-screen-item-placeholder>画像または表から項目を選択してください。</p>");
        foreach (var item in items)
        {
            sb.Append($"<section hidden data-screen-item-detail=\"item-{SvgHelper.Esc(item.Id)}\"><h3>{SvgHelper.Esc(item.Name)}</h3>");
            if (!string.IsNullOrWhiteSpace(item.Description))
                sb.Append($"<p>{SvgHelper.Esc(item.Description)}</p>");

            if (item.Kind == "action")
            {
                sb.Append("<h4>操作・画面遷移</h4>");
                if (item.Transitions.Count == 0)
                    sb.Append($"<p>{SvgHelper.Esc(item.NoTransition ?? "")}</p>");
                else
                {
                    sb.Append("<ul>");
                    foreach (var id in item.Transitions)
                    {
                        if (!graph.TransitionsById.TryGetValue(id, out var transition)) continue;
                        var destination = transition.To == "*" || transition.To == screen.Id ? "現在画面を維持"
                            : index.ScreensById.TryGetValue(transition.To, out var next) ? ScreenLink(system, ui, next) : "";
                        sb.Append($"<li><a href=\"#{SvgHelper.Esc(route)}?anchor=op-{SvgHelper.Esc(id)}\">{SvgHelper.Esc(transition.Event)}</a> → {destination}");
                        if (!string.IsNullOrWhiteSpace(transition.Effect))
                            sb.Append($"<br>{SvgHelper.Esc(transition.Effect)}");
                        sb.Append("</li>");
                    }
                    sb.Append("</ul>");
                }
            }

            if (item.Validations.Count > 0)
            {
                sb.Append("<h4>入力チェック・メッセージ</h4><ul>");
                foreach (var validation in item.Validations)
                {
                    sb.Append($"<li>{SvgHelper.Esc(validation.Rule)}");
                    if (validation.Message is { } id && messages.TryGetValue(id, out var message))
                        sb.Append($"<br>メッセージ「{SvgHelper.Esc(message.Text)}」");
                    sb.Append("</li>");
                }
                sb.Append("</ul>");
            }

            if (index.TestCasesByItem.TryGetValue((screen.Id, item.Id), out var tests))
                sb.Append($"<h4>関連テストケース</h4><ul>{string.Concat(tests.Select(test => $"<li>{test}</li>"))}</ul>");
            sb.Append("</section>");
        }
        sb.Append("</div>");
    }

    private static string ScenarioLink(InputValidationEntry e, SystemUseCase suc, SystemScenario sc) =>
        $"<a href=\"#/systems/{SvgHelper.Esc(e.System.Id)}/use-cases/{SvgHelper.Esc(suc.Id)}/scenarios/{SvgHelper.Esc(sc.Id)}\">{SvgHelper.Esc(sc.Name)}</a>";

    // ユーザーインターフェースの入力チェックを、確認シナリオまたは対象外理由とともに一覧する（ADR-47、ADR-49）
    private static string RenderInputValidationCoverage(List<InputValidationEntry> entries, UserInterface ui)
    {
        if (entries.Count == 0) return "";
        var uiReport = new InputValidationCoverageReport(entries);
        var sb = new StringBuilder();
        sb.Append($"<details class=\"ref-fold\"><summary>入力チェックの確認状況（確認済み {uiReport.Covered}/{uiReport.EffectiveTotal}・対象外 {uiReport.Excluded}）</summary>");
        sb.Append(RenderTable(
            ["画面", "画面項目", "入力チェック", "状態", "確認シナリオ・対象外理由"],
            entries
                .OrderBy(e => e.Status switch
                {
                    PairCoverageStatus.Uncovered => 0,
                    PairCoverageStatus.Excluded => 1,
                    _ => 2,
                })
                .Select(e => new[]
                {
                    ScreenLink(e.System, ui, e.Screen),
                    SvgHelper.Esc(e.Item.Name),
                    SvgHelper.Esc(e.Validation.Rule),
                    e.Status switch
                    {
                        PairCoverageStatus.Covered => "<span class=\"cov-badge cov-ok\">確認済み</span>",
                        PairCoverageStatus.Excluded => "<span class=\"cov-badge cov-muted\">対象外</span>",
                        _ => "<span class=\"cov-badge cov-warn\">未確認</span>",
                    },
                    e.Status switch
                    {
                        PairCoverageStatus.Covered => string.Join("<br>", e.ConfirmedBy.Select(x => ScenarioLink(e, x.UseCase, x.Scenario))),
                        PairCoverageStatus.Excluded => SvgHelper.Esc(e.Validation.Excluded ?? ""),
                        _ => "<span class=\"step-empty\">確認シナリオの追加または理由付きの対象外宣言が必要</span>",
                    },
                }),
            firstColName: true));
        sb.Append("</details>");
        return sb.ToString();
    }

    private static BusinessObject? FindAttributeOwner(string objectId, string attribute,
        IReadOnlyDictionary<string, BusinessObject> objectsById)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (string? id = objectId; id is not null && visited.Add(id) && objectsById.TryGetValue(id, out var obj);
             id = obj.Extends)
            if (obj.Attributes.Any(candidate => string.Equals(candidate.Name, attribute, StringComparison.Ordinal)))
                return obj;

        return null;
    }

    private static void AppendScreenItemRows(
        List<(string? Anchor, string[] Cells)> rows,
        IReadOnlyList<ScreenItem> items,
        string[] parentPath,
        string parentNumber,
        ScreenSpec spec,
        Dictionary<string, ScreenMessage> messagesById,
        Dictionary<(string Item, string Validation), List<string>> confirmations,
        Dictionary<string, BusinessObject> objectsById,
        string screenRoute,
        bool isDevMode)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var number = parentNumber.Length == 0 ? (i + 1).ToString() : $"{parentNumber}-{i + 1}";
            string[] path = [.. parentPath, "items", $"id={item.Id}"];
            string Field(string? value, string key) =>
                string.IsNullOrWhiteSpace(value) && !isDevMode ? "—" : Editable(value ?? "", spec.SourceFile, [.. path, key], isDevMode);

            var objectCell = string.IsNullOrEmpty(item.Object) ? "—" : ObjectLink(item.Object, objectsById);
            if (!string.IsNullOrEmpty(item.Object) && !string.IsNullOrEmpty(item.Attribute))
            {
                var attribute = SvgHelper.Esc(item.Attribute);
                var owner = FindAttributeOwner(item.Object, item.Attribute, objectsById);
                objectCell += owner is null ? $" / {attribute}"
                    : $" / <a href=\"#/business/objects/{SvgHelper.Esc(owner.Id)}?anchor={Uri.EscapeDataString("attribute-" + item.Attribute)}\">{attribute}</a>";
            }
            var validationCell = item.Validations.Count == 0
                ? "—"
                : "<ul class=\"plain\">" + string.Concat(item.Validations.Select((v, vi) =>
                {
                    var rule = Editable(v.Rule, spec.SourceFile, [.. path, "validations", vi.ToString(), "rule"], isDevMode);
                    var message = !string.IsNullOrEmpty(v.Message) && messagesById.TryGetValue(v.Message, out var m)
                        ? $"<br><span class=\"note-inline\">メッセージ「{SvgHelper.Esc(m.Text)}」</span>"
                        : "";
                    var confirmed = confirmations.TryGetValue((item.Id, v.Id), out var links)
                        ? $"<br><span class=\"note-inline\">確認シナリオ：{string.Join("、", links)}</span>"
                        : v.Excluded is not null
                            ? $"<br><span class=\"note-inline\">対象外：{Editable(v.Excluded, spec.SourceFile, [.. path, "validations", vi.ToString(), "excluded"], isDevMode)}</span>"
                            : "<br><span class=\"note-inline\">確認シナリオなし</span>";
                    return $"<li>{rule}{message}{confirmed}</li>";
                })) + "</ul>";
            var descCell = Field(item.Description, "description");
            if (item.Kind == "action")
            {
                if (item.Submits is { } submits)
                {
                    var note = submits ? "必須入力を確認する操作" : "必須入力を確認しない操作";
                    descCell = descCell == "—" ? note : $"{descCell}<br>{note}";
                }
                if (!string.IsNullOrWhiteSpace(item.NoTransition))
                {
                    var note = $"<span class=\"note-inline\">画面遷移なし：{Editable(item.NoTransition, spec.SourceFile, [.. path, "no_transition"], isDevMode)}</span>";
                    descCell = descCell == "—" ? note : $"{descCell}<br>{note}";
                }
                else if (item.Transitions.Count == 0)
                {
                    var badge = "<span class=\"badge-warn\">画面遷移未設定</span>";
                    descCell = descCell == "—" ? badge : $"{descCell}<br>{badge}";
                }
            }
            var indent = parentPath.Length == 0 ? "" : $" style=\"padding-left:{parentPath.Length / 2 * 16}px\"";
            var anchor = $"item-{item.Id}";
            var itemName = Editable(item.Name, spec.SourceFile, [.. path, "name"], isDevMode);
            var selection = $"<a href=\"#{SvgHelper.Esc(screenRoute)}?anchor={SvgHelper.Esc(anchor)}\" class=\"screen-item-row-link\" data-screen-item=\"{SvgHelper.Esc(anchor)}\">{(isDevMode ? "詳細" : itemName)}</a>";
            rows.Add((anchor,
            [
                $"<span class=\"nowrap\">{number}</span>",
                $"<span class=\"item-name\"{indent}>{(isDevMode ? $"{itemName} {selection}" : selection)}</span>",
                $"<span class=\"nowrap\">{FormatItemKind(item.Kind)}</span>",
                "<span class=\"item-short\">" + Field(item.Control, "control") + "</span>",
                objectCell,
                "<span class=\"item-short\">" + Field(item.Type, "type") + "</span>",
                Field(item.Length, "length"),
                item.Required is null ? "—" : item.Required.Value ? "必須" : "任意",
                Field(item.Initial, "initial"),
                validationCell,
                descCell,
            ]));
            if (item.Items.Count > 0)
            {
                AppendScreenItemRows(rows, item.Items, path, number, spec, messagesById, confirmations, objectsById, screenRoute, isDevMode);
            }
        }
    }

    private static string FormatItemKind(string kind) => kind switch
    {
        "input" => "入力",
        "display" => "表示",
        "action" => "操作",
        _ => kind,
    };
}
