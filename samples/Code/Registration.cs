using Magic.Projects;
using Magic.Samples.Code.Scripts;

namespace Magic.Samples.Code;

/// <summary>
/// The samples' gem, which their code is: their scripts, and the day that the console holds, which the scripts take.
/// </summary>
public static class Registration
{
    public static void Register(GemDescription gem) =>
        gem.Settings(Contracts.Default.Day, "Day")
            .Script<CameraController>()
            .Script<DayCycle>()
            .Script<Flicker>()
            .Script<Glide>()
            .Script<SlideCycle>()
            .Script<Spin>();
}
