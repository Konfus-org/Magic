using Magic.Gem;
using Magic.Input;
using Magic.Samples.Code.Scripts;

namespace Magic.Samples.Code;

public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(JsonTypes.Default.Day, "Day")
            .Script(static services => new CameraController(services.Find<IInput>()))
            .Script(static services => new DayCycle(services.Get<Day>()))
            .Script<Flicker>()
            .Script<Glide>()
            .Script<SlideCycle>()
            .Script<Spin>();
}
