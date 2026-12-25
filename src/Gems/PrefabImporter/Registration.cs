using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Projects;

namespace Magic.PrefabImporter;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Json(Contracts.Default)
            .Provides(static services => new Importer(
                services.Get<Assets>(),
                services.Get<JsonDialect>(),
                services.Get<ComponentDefinitions>(),
                services.Get<TagNames>(),
                services.Get<Log>()
            ))
            .Provides(static services => new Exporter(
                services.Get<Assets>(),
                services.Get<JsonDialect>(),
                services.Get<TagNames>()
            ));
}
