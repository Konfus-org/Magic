using Magic.Projects;
using Magic.Samples.Code.Scripts;

namespace Magic.Samples.Code;

/// <summary>
/// The samples' gem, which their code is: their scripts, and the day that the console holds, which the scripts take.
/// </summary>
public static class Gem
{
    public static void Register(GemBuilder gem)
    {
        gem.Json(SamplesJson.Default);
        gem.Settings<Day>(new("Day") { NotSaved = [nameof(Day.Hour)] });
        gem.Script<CameraController>();
        gem.Script<DayCycle>();
        gem.Script<Flicker>();
        gem.Script<Glide>();
        gem.Script<SlideCycle>();
        gem.Script<Spin>();
    }
}
