using System.Linq;
using Magic.Graphics.Api;

namespace Magic.Testing;

/// <summary>
/// What a test asks of the passes that a render feature recorded.
/// </summary>
public static class PassExtensions
{
    extension(GpuPass pass)
    {
        /// <summary>
        /// The constants that the pass gives its shader first.
        /// </summary>
        public GpuConstants Constants => pass.Commands.Span[0].Constants;

        /// <summary>
        /// The command that dispatches or draws, which is the last one of a pass.
        /// </summary>
        public GpuCommand LastCommand => pass.Commands.Span[^1];

        /// <summary>
        /// Whether a shader of the pass reads <paramref name="resource"/>.
        /// </summary>
        public bool Reads(Resource resource) => pass.Has(resource, GpuAccess.ShaderRead);

        /// <summary>
        /// Whether a shader of the pass writes <paramref name="resource"/>.
        /// </summary>
        public bool Writes(Resource resource) => pass.Has(resource, GpuAccess.ShaderWrite);

        /// <summary>
        /// Whether the pass uses <paramref name="resource"/> as <paramref name="access"/>.
        /// </summary>
        public bool Has(Resource resource, GpuAccess access) =>
            pass
                .Uses.ToArray()
                .Any(use => use.Id == resource.Id && use.IsTexture == resource.IsTexture && use.Access == access);
    }

    /// <summary>
    /// The commands of the kind <paramref name="kind"/> of the passes, in the order that they run.
    /// </summary>
    public static GpuCommand[] GetCommands(this IEnumerable<GpuPass> passes, GpuCommandKind kind) =>
        [.. passes.SelectMany(static pass => pass.Commands.ToArray()).Where(command => command.Kind == kind)];

    /// <summary>
    /// The names of the compute and draw passes, in the order that they run.
    /// </summary>
    public static string[] GetNames(this IEnumerable<GpuPass> passes) =>
        [.. passes.Where(static pass => pass.Kind != GpuPassKind.Transfer).Select(static pass => pass.Name)];
}
