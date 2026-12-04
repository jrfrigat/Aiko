using Aiko.Application.Agents;
using Aiko.Application.Contracts;
using Aiko.Infrastructure.Agents;
using Aiko.Server.Contracts;
using Aiko.Server.Security;

namespace Aiko.Server.Endpoints;

/// <summary>
/// Agent endpoints: adapter discovery and planning/applying installations.
/// </summary>
internal static class AgentEndpoints
{
    /// <summary>
    /// Maps /api/v1/agents and the installation/uninstallation routes.
    /// </summary>
    public static void MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(
            "/api/v1/agents",
            async (IUnifiedAgentInstaller installer, CancellationToken cancellationToken) =>
                TypedResults.Ok(await installer.DiscoverAsync(cancellationToken)));
        // The native launch runs the Claude Code CLI itself, so the settings screen asks whether it is
        // there before a person saves the mode. A probe that fails is an answer, not an HTTP failure.
        app.MapGet(
            "/api/v1/agents/claude-code/launch-probe",
            async (IClaudeCodeAction action, CancellationToken cancellationToken) =>
            {
                var availability = await action.ProbeAsync(
                    AgentAcpLaunch.NativeExecutable,
                    cancellationToken);
                return TypedResults.Ok(new AgentLaunchProbe(
                    availability.Executable,
                    availability.Available,
                    availability.Version,
                    availability.Error));
            });
        // Daemon-level (user-scope) connection: the global /aiko-* skills and commands Aiko writes into the
        // user's home. Project-scoped connection stays under /api/v1/projects/{projectId}/installation,
        // because there the MCP entry is per project.
        app.MapPost(
            "/api/v1/agents/{adapterId}/installation",
            async Task<IResult> (
                string adapterId,
                IUnifiedAgentInstaller installer,
                CancellationToken cancellationToken) =>
            {
                var result = await installer.ApplyUserInstallAsync(adapterId, cancellationToken);
                return result is null
                    ? TypedResults.NotFound()
                    : TypedResults.Ok(await DescribeAsync(installer, adapterId, result, cancellationToken));
            });
        app.MapDelete(
            "/api/v1/agents/{adapterId}/installation",
            async Task<IResult> (
                string adapterId,
                IUnifiedAgentInstaller installer,
                CancellationToken cancellationToken) =>
            {
                var result = await installer.UninstallUserAsync(adapterId, cancellationToken);
                return result is null
                    ? TypedResults.NotFound()
                    : TypedResults.Ok(await DescribeAsync(installer, adapterId, result, cancellationToken));
            });
        // The project-scoped half of the agent list. The machine-wide Connect below does not answer whether a
        // given project has anything for an agent, and a screen about one project needs exactly that.
        app.MapGet(
            "/api/v1/projects/{projectId}/installation",
            async Task<IResult> (
                string projectId,
                IProjectCatalog catalog,
                IUnifiedAgentInstaller installer,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(
                    await installer.ReadProjectConnectionsAsync(project.Id, cancellationToken));
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/installation-plan",
            async Task<IResult> (
                string projectId,
                PlanAgentInstallationRequest request,
                HttpRequest httpRequest,
                IUnifiedAgentInstaller installer,
                IProjectCatalog catalog,
                DaemonAccessToken accessToken,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(await installer.PlanAsync(
                    project.Id,
                    ProjectMcpEndpoint.For($"{httpRequest.Scheme}://{httpRequest.Host}", project),
                    accessToken.Value,
                    request.SelectedAdapterIds,
                    cancellationToken));
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/installation",
            async Task<IResult> (
                string projectId,
                PlanAgentInstallationRequest request,
                HttpRequest httpRequest,
                IUnifiedAgentInstaller installer,
                IProjectCatalog catalog,
                DaemonAccessToken accessToken,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(await installer.ApplyAsync(
                    project.Id,
                    ProjectMcpEndpoint.For($"{httpRequest.Scheme}://{httpRequest.Host}", project),
                    accessToken.Value,
                    request.SelectedAdapterIds,
                    cancellationToken));
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/uninstallation-plan",
            async (
                string projectId,
                PlanAgentInstallationRequest request,
                IUnifiedAgentInstaller installer,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await installer.PlanUninstallAsync(
                    projectId,
                    request.SelectedAdapterIds,
                    cancellationToken)));
        app.MapPost(
            "/api/v1/projects/{projectId}/uninstallation",
            async (
                string projectId,
                PlanAgentInstallationRequest request,
                IUnifiedAgentInstaller installer,
                CancellationToken cancellationToken) =>
                TypedResults.Ok(await installer.UninstallAsync(
                    projectId,
                    request.SelectedAdapterIds,
                    cancellationToken)));
        app.MapGet(
            "/api/v1/agent-configs",
            async (IAgentConfigService configs, CancellationToken cancellationToken) =>
                TypedResults.Ok(AgentSecretMasking.Mask(
                    await configs.ListEffectiveAsync(null, cancellationToken))));
        app.MapPut(
            "/api/v1/agent-configs/{instanceId}",
            async (
                string instanceId,
                AgentConfig config,
                IAgentConfigStore store,
                IAgentConfigService configs,
                CancellationToken cancellationToken) =>
            {
                await configs.SaveUserAsync(
                    AgentSecretMasking.KeepStoredValues(
                        await store.ReadUserAsync(instanceId, cancellationToken),
                        config with { Id = instanceId }),
                    cancellationToken);
                return TypedResults.Ok(AgentSecretMasking.Mask(
                    await configs.GetEffectiveAsync(null, instanceId, cancellationToken)));
            });
        // Removing the layer is how an instance returns to what is below it: an adapter default for a
        // default instance, the user layer for a project override. A missing layer is a 404 rather than a
        // silent success, so a caller can tell "already inherited" from "nothing was there to remove".
        app.MapDelete(
            "/api/v1/agent-configs/{instanceId}",
            async Task<IResult> (
                string instanceId,
                IAgentConfigService configs,
                CancellationToken cancellationToken) =>
                await configs.DeleteUserAsync(instanceId, cancellationToken)
                    ? TypedResults.NoContent()
                    : TypedResults.NotFound());
        app.MapGet(
            "/api/v1/projects/{projectId}/agent-configs",
            async Task<IResult> (
                string projectId,
                IProjectCatalog catalog,
                IAgentConfigService configs,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(AgentSecretMasking.Mask(
                    await configs.ListEffectiveAsync(project.Id, cancellationToken)));
            });
        app.MapPut(
            "/api/v1/projects/{projectId}/agent-configs/{instanceId}",
            async Task<IResult> (
                string projectId,
                string instanceId,
                AgentConfig config,
                IProjectCatalog catalog,
                IAgentConfigStore store,
                IAgentConfigService configs,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                await configs.SaveProjectAsync(
                    project.Id,
                    AgentSecretMasking.KeepStoredValues(
                        await store.ReadProjectAsync(project.Id, instanceId, cancellationToken),
                        config with { Id = instanceId }),
                    cancellationToken);
                return TypedResults.Ok(AgentSecretMasking.Mask(
                    await configs.GetEffectiveAsync(
                        project.Id,
                        instanceId,
                        cancellationToken)));
            });
        app.MapDelete(
            "/api/v1/projects/{projectId}/agent-configs/{instanceId}",
            async Task<IResult> (
                string projectId,
                string instanceId,
                IProjectCatalog catalog,
                IAgentConfigService configs,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return await configs.DeleteProjectAsync(project.Id, instanceId, cancellationToken)
                    ? TypedResults.NoContent()
                    : TypedResults.NotFound();
            });
        app.MapPost(
            "/api/v1/projects/{projectId}/agent-route",
            async Task<IResult> (
                string projectId,
                AgentCommandRequest request,
                IProjectCatalog catalog,
                IAgentRegistry registry,
                CancellationToken cancellationToken) =>
            {
                if (await catalog.FindAsync(projectId, cancellationToken) is not { } project)
                {
                    return TypedResults.NotFound();
                }

                return TypedResults.Ok(
                    await registry.ResolveAsync(project.Id, request, cancellationToken));
            });
    }

    /// <summary>
    /// Re-reads the adapter after a connect or disconnect, so the answer carries both what the operation
    /// did and where the adapter stands now.
    /// </summary>
    private static async ValueTask<AgentConnectionResponse> DescribeAsync(
        IUnifiedAgentInstaller installer,
        string adapterId,
        AgentInstallationResult result,
        CancellationToken cancellationToken)
    {
        var adapter = (await installer.DiscoverAsync(cancellationToken))
            .First(item => StringComparer.Ordinal.Equals(item.Id, adapterId));
        return new AgentConnectionResponse(adapter, result);
    }
}
