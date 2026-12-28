using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Magic.CLI;
using Magic.Development;
using Magic.Files;
using Magic.Gem;
using Magic.Projects;
using Magic.Setting;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests.Development;

/// <summary>
/// The code of the gems of one run: what each registration gives, and what the next run gets after a build.
/// </summary>
/// <remarks>
/// Each gem is compiled in memory and written where Magic finds gems, in a file system in memory. A gem says what code
/// it runs by the text of its part.
/// </remarks>
public sealed class GemRegistryTests
{
    private const string GardenPath = "Magic/Projects/Garden/Garden.dll";

    // A borrower's part gives the text of the part of the gem Lender.
    private static readonly GemSource _borrower = new("Borrower") { PartText = "new Lender.Part().ToString()" };

    [Fact]
    public void AGemGivesWhatItsRegistrationProvides()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { PartText = "\"bright\"" });

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Equal("bright", GetPartText(gems, "Lamp"));
    }

    [Fact]
    public void AGemThatDidNotLoadInOneRunLoadsInTheNext()
    {
        Disk disk = new();
        disk.WriteHalf(new GemSource("Lamp"));
        disk.Load(["Lamp"]);
        disk.Write(new GemSource("Lamp") { PartText = "\"repaired\"" });

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Equal("repaired", GetPartText(gems, "Lamp"));
    }

    [Fact]
    public void AGemWhoseRegistrationThrewInOneRunLoadsInTheNext()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { Register = "throw new System.FormatException();" });
        disk.Load(["Lamp"]);
        disk.Write(new GemSource("Lamp") { PartText = "\"repaired\"" });

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Equal("repaired", GetPartText(gems, "Lamp"));
    }

    [Fact]
    public void AGemUsesTheNewCodeOfAnotherGemInTheNextRun()
    {
        Disk disk = new();
        byte[] lender = disk.Write(new GemSource("Lender") { PartText = "\"old\"" });
        disk.Write(_borrower, lender);
        GetPartText(disk.Load(["Borrower", "Lender"]), "Borrower");
        disk.Write(new GemSource("Lender") { PartText = "\"new\"" });

        List<RegisteredGem> gems = disk.Load(["Borrower", "Lender"]);

        Assert.Equal("new", GetPartText(gems, "Borrower"));
    }

    [Fact]
    public void AGemAndTheGemThatItReferencesShareTheTypesOfThatGem()
    {
        Disk disk = new();
        byte[] lender = disk.Write(new GemSource("Lender"));
        disk.Write(
            new GemSource("Borrower")
            {
                Register = "gem.Provides(static services => (object)services.Get<Lender.Part>());",
            },
            lender
        );
        List<RegisteredGem> gems = disk.Load(["Borrower", "Lender"]);
        Services services = new();
        object lent = GetPart(gems, "Lender").Create(services);
        services.Add(GetPart(gems, "Lender").Type, "Lender", _ => lent);

        object borrowed = GetPart(gems, "Borrower").Create(services);

        Assert.Same(lent, borrowed);
    }

    [Fact]
    public void NothingOfARunHoldsTheCodeOfItsGemsAfterItEnds()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp"));

        WeakReference code = PlayThenUnload(disk);

        Assert.True(Collected.IsGone(code));
    }

    [Fact]
    public void AGemThatTheCodeOfAListedGemReferencesLoadsBeforeIt()
    {
        Disk disk = new();
        byte[] lender = disk.Write(new GemSource("Lender"));
        disk.Write(_borrower, lender);

        List<RegisteredGem> gems = disk.Load(["Borrower"]);

        Assert.Equal(["Lender", "Borrower"], GetNames(gems));
    }

    [Fact]
    public void AGemThatTheEntryOfAListedGemNeedsLoadsBeforeIt()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { Needs = ["Power"] });
        disk.Write(new GemSource("Power"));

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Equal(["Power", "Lamp"], GetNames(gems));
    }

    [Fact]
    public void AHalfWrittenGemLeavesTheOthers()
    {
        Disk disk = new();
        disk.WriteHalf(new GemSource("Lamp"));
        disk.Write(new GemSource("Power"));

        List<RegisteredGem> gems = disk.Load(["Lamp", "Power"]);

        Assert.Equal(["Power"], GetNames(gems));
    }

    [Fact]
    public void AHalfWrittenGemIsAnErrorWithItsName()
    {
        Disk disk = new();
        disk.WriteHalf(new GemSource("Lamp"));

        disk.Load(["Lamp"]);

        Assert.Contains("Lamp", Assert.Single(disk.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void AGemWithAHalfWrittenDependencyFileLeavesTheOthers()
    {
        Disk disk = new() { HalfDependencies = "Lamp" };
        disk.Write(new GemSource("Lamp"));
        disk.Write(new GemSource("Power"));

        List<RegisteredGem> gems = disk.Load(["Lamp", "Power"]);

        Assert.Equal(["Power"], GetNames(gems));
    }

    [Fact]
    public void AGemWithAHalfWrittenDependencyFileIsAnErrorWithTheReason()
    {
        Disk disk = new() { HalfDependencies = "Lamp" };
        disk.Write(new GemSource("Lamp"));

        disk.Load(["Lamp"]);

        Assert.Matches("Lamp.*half a file", Assert.Single(disk.Errors));
    }

    [Fact]
    public void AGemWhoseRegistrationThrowsIsAnErrorWithTheReason()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { Register = "throw new System.FormatException(\"no bulb\");" });

        disk.Load(["Lamp"]);

        Assert.Matches("Lamp.*no bulb", Assert.Single(disk.Errors));
    }

    [Fact]
    public void AGemWithNoEntryIsLeftOut()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { HasEntry = false });

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Empty(gems);
    }

    [Fact]
    public void AGemWhoseNeedIsNotBesideMagicIsAnErrorWithTheNeed()
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { Needs = ["Power"] });

        disk.Load(["Lamp"]);

        Assert.Matches("Lamp.*Power", Assert.Single(disk.Errors));
    }

    [Theory]
    [InlineData("", "Magic/Gems/Lamp/Resources")]
    [InlineData("Sources/Lamp/Resources", "Sources/Lamp/Resources")]
    public void TheAssetsOfAGemAreBesideItUnlessItsEntryNamesTheirFolder(string named, string folder)
    {
        Disk disk = new();
        disk.Write(new GemSource("Lamp") { Resources = named });
        disk.Files.CreateDirectory("Magic/Gems/Lamp/Resources");
        disk.Files.CreateDirectory("Sources/Lamp/Resources");

        List<RegisteredGem> gems = disk.Load(["Lamp"]);

        Assert.Equal(folder, Assert.Single(gems).Resources);
    }

    [Fact]
    public void TheNextRunGetsTheChangedCodeOfTheProject()
    {
        Disk disk = new();
        disk.Files.WriteBytes(GardenPath, new GemSource("Garden") { PartText = "\"old\"" }.Compile());
        disk.Load([], GardenPath);
        disk.Files.WriteBytes(GardenPath, new GemSource("Garden") { PartText = "\"new\"" }.Compile());

        List<RegisteredGem> gems = disk.Load([], GardenPath);

        Assert.Equal("new", GetPartText(gems, "Garden"));
    }

    [Fact]
    public void TheCodeOfAProjectNeedsNoEntry()
    {
        Disk disk = new();
        disk.Files.WriteBytes(GardenPath, new GemSource("Garden") { HasEntry = false }.Compile());

        List<RegisteredGem> gems = disk.Load([], GardenPath);

        Assert.Equal(["Garden"], GetNames(gems));
    }

    private static List<string> GetNames(List<RegisteredGem> gems) => gems.ConvertAll(static gem => gem.Name);

    private static ProvidedPart GetPart(List<RegisteredGem> gems, string name) =>
        gems.Single(gem => gem.Name == name).Given.Parts.Single();

    private static string? GetPartText(List<RegisteredGem> gems, string name) =>
        GetPart(gems, name).Create(new Services()).ToString();

    // A whole run with the gem Lamp, as the host plays it with no frame: it makes the gems, ends them and unloads their
    // code. In a method of its own, so that the test holds nothing of the code after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PlayThenUnload(Disk disk)
    {
        FakeTime time = new();
        Log log = new(time);
        Folders folders = TestFolders.Create();
        using App app = new(time, static _ => { }, log)
        {
            Project = new Project
            {
                Name = "Tests",
                Gems = ["Lamp"],
                Path = "Tests/Tests.magic",
            },
        };
        app.Start();
        Services services = new();
        services.Add(log);
        services.Add(app);
        services.Add(new Settings(app, disk.Files, folders, JsonDialect.CreateCore(), canRestart: true, log));
        services.Add<IFileSystem>(disk.Files);
        services.Add(folders);
        services.Add<TimeProvider>(time);
        services.Add<ITerminal>(new FakeTerminal());
        (List<RegisteredGem> registered, Dictionary<string, CodeLoadContext> code) = disk.LoadCode(["Lamp"], null, log);
        using (new Gems(registered, services)) { }

        WeakReference loaded = new(code["Lamp"].LoadCode().Value);
        code["Lamp"].Unload();

        return loaded;
    }

    // The gems beside Magic, which each run loads again.
    private sealed class Disk
    {
        private readonly Lines _lines = new();

        public MemoryFileSystem Files { get; } = new();

        // The gem whose dependency file a build is still writing.
        public string? HalfDependencies { get; init; }

        public IReadOnlyList<string> Errors => _lines.Errors;

        // Gives the compiled code, for a gem that references it.
        public byte[] Write(GemSource gem, params ReadOnlySpan<byte[]> references)
        {
            byte[] code = gem.Compile(references);
            Files.WriteBytes(GetPath(gem), code);

            return code;
        }

        public void WriteHalf(GemSource gem)
        {
            byte[] code = gem.Compile();
            Files.WriteBytes(GetPath(gem), code[..(code.Length / 2)]);
        }

        // As one run does.
        public List<RegisteredGem> Load(ImmutableArray<string> listed, string? projectCode = null)
        {
            Log log = new(new FakeTime());
            using Subscription logged = log.Register(_lines);

            return LoadCode(listed, projectCode, log).Gems;
        }

        public (List<RegisteredGem> Gems, Dictionary<string, CodeLoadContext> Code) LoadCode(
            ImmutableArray<string> listed,
            string? projectCode,
            Log log
        ) =>
            GemRegistry.Load(
                Files,
                TestFolders.Create(),
                new NativeLibraries(),
                new NativePlatform("linux-x64", ".so"),
                ReadDependencies,
                listed,
                projectCode,
                log
            );

        private static string GetPath(GemSource gem) => $"Magic/Gems/{gem.Name}/{gem.Name}.dll";

        // .NET throws for a dependency file that does not read.
        private CodeDependencies ReadDependencies(string path) =>
            path == $"Magic/Gems/{HalfDependencies}/{HalfDependencies}.dll"
                ? throw new InvalidOperationException("it is half a file.")
                : GemSource.NoDependencies;
    }
}
