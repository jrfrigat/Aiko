using System.Text.Json;
using System.Text.Json.Serialization;
using Aiko.Application.Contracts;

namespace Aiko.Infrastructure.Execution;

/// <summary>
/// Source-generated JSON for the execution-log event payload, so the daemon stays trimming-safe.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ExecutionLogLine))]
internal sealed partial class ExecutionLogJsonContext : JsonSerializerContext;
