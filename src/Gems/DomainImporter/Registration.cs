using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Gem;
using Magic.Media;

namespace Magic.DomainImporter;

public static class Registration
{
    public static void Register(GemRegistration gem) =>
        gem.Json(JsonTypes.Default)
            .Provides(static services => new Importer(
                services.Get<Assets>(),
                services.Get<JsonFormat>(),
                services.Get<ComponentTypes>(),
                services.Get<TagNames>(),
                services.Get<Log>()
            ));
}
