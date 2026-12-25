using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Magic.Files;

namespace Magic.Projects;

/// <summary>
/// The JSON contexts of a run, Core's first and then each gem's, from which Core makes the <see cref="JsonDialect"/> of
/// the run.
/// </summary>
/// <remarks>
/// It is a service of its own, which the run adds when it knows each gem. So a part that asks for the dialect before
/// that fails, and does not get a dialect that lacks the types of a gem.
/// </remarks>
internal sealed record JsonContexts(ImmutableArray<JsonSerializerContext> All);
