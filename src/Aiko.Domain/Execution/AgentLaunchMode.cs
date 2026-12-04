using System.Text.Json.Serialization;

namespace Aiko.Domain.Execution;

/// <summary>
/// How a stage run is started: by the person alone, after their confirmation, or by Aiko at once.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentLaunchMode>))]
public enum AgentLaunchMode
{
    /// <summary>
    /// Aiko records the run and starts nothing; the agent is started by the person or takes the work from
    /// the command queue. This is the default, so a project that states nothing keeps the behaviour it had.
    /// </summary>
    Manual,

    /// <summary>
    /// Aiko starts the chosen agent, but only after the person confirms the launch on the card.
    /// </summary>
    ManualConfirm,

    /// <summary>
    /// Aiko starts the chosen agent as soon as the run is started.
    /// </summary>
    Automatic
}
