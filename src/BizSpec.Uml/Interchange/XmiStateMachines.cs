using System.Xml.Linq;
using static BizSpec.Uml.UmlXmi;

namespace BizSpec.Uml;

internal sealed partial class XmiWriter
{
    private readonly Dictionary<string, UmlEvent> _events = new(StringComparer.Ordinal);

    private XElement StateMachine(UmlStateMachine machine)
    {
        var behavior = PackageElement("StateMachine", null, machine.Name);
        Comment(behavior, machine.Description);
        foreach (var p in machine.ConnectionPoints) behavior.Add(Point(p, "connectionPoint"));
        foreach (var region in machine.Regions) behavior.Add(Region(region));
        return behavior;
    }

    private XElement Point(UmlPseudostate p, string property)
    {
        var vertex = Element(property, "Pseudostate", p.Id, p.Name);
        vertex.SetAttributeValue("kind", Literal(p.Kind));
        return vertex;
    }

    private void Behavior(XElement owner, string property, UmlEffect? effect)
    {
        if (effect is null) return;
        var action = Element(property, "OpaqueBehavior", effect.Id);
        action.Add(new XElement("body", effect.Body));
        owner.Add(action);
    }

    private XElement Region(UmlRegion region)
    {
        var result = Element("region", "Region", region.Id, region.Name);
        foreach (var state in region.States)
        {
            var item = Element("subvertex", "State", state.Id, state.Name);
            Comment(item, state.Description);
            Behavior(item, "entry", state.Entry);
            Behavior(item, "doActivity", state.DoActivity);
            Behavior(item, "exit", state.Exit);
            foreach (var p in state.ConnectionPoints) item.Add(Point(p, "connectionPoint"));
            foreach (var sub in state.Regions) item.Add(Region(sub));
            result.Add(item);
        }
        foreach (var p in region.Pseudostates) result.Add(Point(p, "subvertex"));
        foreach (var final in region.FinalStates) result.Add(Element("subvertex", "FinalState", final.Id, final.Name));

        foreach (var t in region.Transitions.Concat(region.States.SelectMany(s => s.InternalTransitions))
                     .OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            var transition = Element("transition", "Transition", t.Id);
            transition.SetAttributeValue("source", Id(t.SourceId));
            transition.SetAttributeValue("target", Id(t.TargetId));
            transition.SetAttributeValue("kind", Literal(t.Kind));
            foreach (var ev in t.Triggers)
            {
                if (_events.TryAdd(ev.Id, ev)) Event(ev);
                else if (_events[ev.Id] != ev) throw new InvalidDataException($"イベント '{ev.Id}' の定義が一致しません。");
                var trigger = Element("trigger", "Trigger");
                trigger.SetAttributeValue("event", Id(ev.Id));
                transition.Add(trigger);
            }
            if (t.Guard is { } guard) transition.Add(Constraint("guard", guard.Expression, guard.Id));
            Behavior(transition, "effect", t.Effect);
            result.Add(transition);
        }
        return result;
    }

    private void Event(UmlEvent ev)
    {
        switch (ev.Kind)
        {
            case UmlEventKind.Signal:
                var signal = PackageElement("Signal", null, ev.Name);
                PackageElement("SignalEvent", ev.Id, ev.Name).SetAttributeValue("signal", Required(signal, Xmi + "id"));
                break;
            case UmlEventKind.Any:
                PackageElement("AnyReceiveEvent", ev.Id, ev.Name);
                break;
            case UmlEventKind.Change:
                PackageElement("ChangeEvent", ev.Id, ev.Name).Add(Expression("changeExpression", ev.Name));
                break;
            case UmlEventKind.Time:
                var time = Element("when", "TimeExpression");
                time.Add(Expression("expr", ev.Name));
                var timeEvent = PackageElement("TimeEvent", ev.Id, ev.Name);
                if (ev.IsRelative) timeEvent.SetAttributeValue("isRelative", true);
                timeEvent.Add(time);
                break;
            case UmlEventKind.Call:
                var op = Element("ownedOperation", "Operation", name: ev.Name);
                PackageElement("Interface", null, ev.Name).Add(op);
                PackageElement("CallEvent", ev.Id, ev.Name).SetAttributeValue("operation", Required(op, Xmi + "id"));
                break;
            default: throw new InvalidDataException($"イベントの種類 '{ev.Kind}' が不正です。");
        }
    }
}

internal sealed partial class XmiReader
{
    private UmlStateMachine StateMachine(XElement machine, string id, string name) =>
        new(id, name)
        {
            Description = Description(machine),
            Regions = machine.Elements("region").Select(Region).ToArray(),
            ConnectionPoints = machine.Elements("connectionPoint").Select(Point).ToArray()
        };

    private UmlPseudostate Point(XElement p) =>
        new(Local(p), EnumValue(p, "kind", UmlPseudostateKind.Initial), Name(p));

    private UmlEffect? Action(XElement owner, string property)
    {
        if (owner.Element(property) is not { } behavior) return null;
        if (TypeOf(behavior) != "OpaqueBehavior") throw Error(behavior, "OpaqueBehavior を指定してください。");
        return new(Local(behavior), Body(behavior) ?? throw Error(behavior, "振る舞いの本文がありません。"));
    }

    private UmlRegion Region(XElement r)
    {
        var transitions = r.Elements("transition").Select(Transition).ToArray();
        var vertices = r.Elements("subvertex").ToList();
        foreach (var t in transitions.Where(t => t.Kind == UmlTransitionKind.Internal))
            if (!vertices.Any(v => TypeOf(v) == "State" && Local(v) == t.SourceId))
                throw Error(r, $"内部遷移 '{t.Id}' の状態がありません。");
        foreach (var v in vertices)
            if (TypeOf(v) is not ("State" or "Pseudostate" or "FinalState"))
                throw Error(v, $"この頂点は読み込めません。'{TypeOf(v)}'");
        return new(Local(r), Name(r))
        {
            States = vertices.Where(v => TypeOf(v) == "State").Select(v =>
            {
                if (v.Attribute("submachine") is not null) throw Error(v, "別のステートマシンを参照する状態は読み込めません。");
                return new UmlState(Local(v), Name(v))
                {
                    Description = Description(v),
                    Entry = Action(v, "entry"),
                    DoActivity = Action(v, "doActivity"),
                    Exit = Action(v, "exit"),
                    ConnectionPoints = v.Elements("connectionPoint").Select(Point).ToArray(),
                    Regions = v.Elements("region").Select(Region).ToArray(),
                    InternalTransitions = transitions.Where(t => t.Kind == UmlTransitionKind.Internal && t.SourceId == Local(v)).ToArray()
                };
            }).ToList(),
            Pseudostates = vertices.Where(v => TypeOf(v) == "Pseudostate")
                .Select(Point).ToArray(),
            FinalStates = vertices.Where(v => TypeOf(v) == "FinalState").Select(v => new UmlFinalState(Local(v), Name(v))).ToArray(),
            Transitions = transitions.Where(t => t.Kind != UmlTransitionKind.Internal).ToList()
        };
    }

    private UmlTransition Transition(XElement t)
    {
        var guard = t.Element("guard");
        return new(Local(t), Ref(t, "source"), Ref(t, "target"))
        {
            Kind = EnumValue(t, "kind", UmlTransitionKind.External),
            Triggers = t.Elements("trigger").Select(trigger => Event(Reference(trigger, Required(trigger, "event")))).ToList(),
            Guard = guard is null ? null : new(Local(guard), Body(guard.Element("specification")) ??
                throw Error(guard, "ガード条件の式がありません。")),
            Effect = Action(t, "effect")
        };
    }

    private UmlEvent Event(XElement e)
    {
        string EventSource(string attribute, string type)
        {
            var target = Reference(e, Required(e, attribute));
            if (TypeOf(target) != type && !(type == "Operation" && target.Name == "ownedOperation"))
                throw Error(e, $"イベントの '{attribute}' は {type} を参照してください。");
            return Name(target);
        }

        var (kind, value) = TypeOf(e) switch
        {
            "SignalEvent" => (UmlEventKind.Signal, EventSource("signal", "Signal")),
            "CallEvent" => (UmlEventKind.Call, EventSource("operation", "Operation")),
            "ChangeEvent" => (UmlEventKind.Change, Body(e.Element("changeExpression"))),
            "TimeEvent" => (UmlEventKind.Time, Body(e.Element("when")?.Element("expr"))),
            "AnyReceiveEvent" => (UmlEventKind.Any, Name(e)),
            _ => throw Error(e, $"このイベントは読み込めません。'{TypeOf(e)}'")
        };
        return new(Local(e), value ?? throw Error(e, "イベントの条件がありません。"), kind) { IsRelative = Flag(e, "isRelative") };
    }
}
