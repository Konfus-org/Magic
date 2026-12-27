using Magic.Gem;
using Magic.Samples.Code.Scripts;

namespace Magic.Samples.Code;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.Day, "Day")
            .Script<CameraController>()
            .Script<DayCycle>()
            .Script<Flicker>()
            .Script<Glide>()
            .Script<SlideCycle>()
            .Script<Spin>();
}
