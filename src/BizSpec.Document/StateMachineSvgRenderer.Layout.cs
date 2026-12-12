using BizSpec.Core.Models;
using BizSpec.Uml;

namespace BizSpec.Document;

public sealed partial class StateMachineSvgRenderer
{
    internal sealed class PreparedLayout
    {
        public required UserInterface Ui { get; init; }
        public required UmlStateMachine Diagram { get; init; }
        internal required UmlStateMachineRenderer.PreparedLayout Prepared { get; init; }
        public bool IsScoped { get; init; }
        public string? EntryTransitionId { get; init; }
    }
}
