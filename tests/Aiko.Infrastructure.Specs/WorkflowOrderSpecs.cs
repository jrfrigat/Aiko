using Aiko.Domain.Cards;
using Aiko.Domain.Workflow;
using Aiko.Infrastructure.Projects;
using Xunit;

namespace Aiko.Infrastructure.Specs;

/// <summary>
/// The board reads a project's workflows in the project's own order: an explicit board order first, then
/// the workflow documents' own order. The translated title is a label, never a sort key.
/// </summary>
public sealed class WorkflowOrderSpecs
{
    [Fact]
    public async Task Board_sections_follow_order_then_document_order_never_the_title()
    {
        await InfrastructureSpecs.WithInitializedProjectAsync(async context =>
        {
            var definitions = new FileProjectDefinitionStore(context.Catalog);

            // One explicit order ahead of the built-in 10/20/30, and two with no order whose ids and titles
            // would sort in opposite directions: document order must win for those, not Title.
            await definitions.CreateWorkflowAsync(
                context.Project.Id,
                Workflow("early", "Omega", 5),
                CancellationToken.None);
            await definitions.CreateWorkflowAsync(
                context.Project.Id,
                Workflow("aaa", "Zeta", null),
                CancellationToken.None);
            await definitions.CreateWorkflowAsync(
                context.Project.Id,
                Workflow("bbb", "Alpha", null),
                CancellationToken.None);

            var read = await definitions.ReadAsync(context.Project.Id, CancellationToken.None);
            Assert.Equal(
                ["early", "epic", "story", "task", "aaa", "bbb"],
                read.Workflows.Select(workflow => workflow.Id).ToArray());
        });
    }

    private static WorkflowDefinition Workflow(string id, string title, int? order)
    {
        var kind = CardKind.FromWorkflowId(id);
        var policies = new Dictionary<string, ActionPolicy>(StringComparer.Ordinal);
        return new WorkflowDefinition(
            id,
            title,
            [
                new StageDefinition("backlog", "Backlog", 10, "Clarify.", [kind], null, [], policies),
                new StageDefinition("done", "Done", 20, "Record.", [kind], null, [], policies)
            ],
            1,
            Order: order);
    }
}
