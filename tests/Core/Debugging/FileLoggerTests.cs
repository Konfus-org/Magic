using System.Globalization;
using System.Linq;
using System.Text;
using Magic.Testing;
using Xunit;
using FileLogger = Magic.Debugging.FileLogger;
using Log = Magic.Debugging.Log;
using LogFileSettings = Magic.Debugging.LogFileSettings;

namespace Magic.Tests.Debugging;

/// <summary>
/// The file that holds the log of the process, in a file system in memory.
/// </summary>
public sealed class FileLoggerTests
{
    private const string FilePath = "Logs/2026-05-01.log";

    [Fact]
    public void ALineIsInTheFileWhenItsWriteReturns()
    {
        using TestRun run = new();
        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        file.Write(Lines.CreateLine("first"));

        Assert.Equal($"{Lines.CreateLine("first")}\n", Read(run.Files));
    }

    [Fact]
    public void AMessageOfMoreLinesHasOneKindOfLineEnd()
    {
        using TestRun run = new();
        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        file.Write(Lines.CreateLine("first\r\nsecond"));

        Assert.Equal($"{Lines.CreateLine("first\nsecond")}\n", Read(run.Files));
    }

    [Fact]
    public void ANewFileLeavesTheTwentyNewest()
    {
        using TestRun run = new();
        WriteOldFiles(run.Files, 21);

        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        string[] left = run.Files.EnumerateFiles("Logs", "*.log", recursive: false).Value ?? [];
        Assert.Equal([.. Enumerable.Range(3, 19).Select(GetOldPath), FilePath], left.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ALaterRunOfTheProcessWritesOnInItsFile()
    {
        using TestRun run = new();
        using (FileLogger before = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>()))
            before.Write(Lines.CreateLine("first"));
        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        file.Write(Lines.CreateLine("second"));

        Assert.Equal($"{Lines.CreateLine("first")}\n{Lines.CreateLine("second")}\n", Read(run.Files));
    }

    [Fact]
    public void ALaterRunOfTheProcessDeletesNoFile()
    {
        using TestRun run = new();
        run.Files.WriteText(FilePath, string.Empty);
        WriteOldFiles(run.Files, 21);

        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        Assert.True(run.Files.FileExists(GetOldPath(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileThatCannotBeMadeHasNoPath(bool hasFolder)
    {
        using TestRun run = CreateRunWithFullDisk(hasFolder);

        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        Assert.Null(file.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileThatCannotBeMadeWarnsWithTheReason(bool hasFolder)
    {
        using TestRun run = CreateRunWithFullDisk(hasFolder);

        using FileLogger file = new(new LogFileSettings(), run.Files, FilePath, run.Get<Log>());

        Assert.Contains(
            run.Logged.Messages,
            static line => line.Contains("the disk is full", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void QueryLogGivesThePathOfTheFile()
    {
        using CliRun cli = new();

        cli.Enter("query log");

        Assert.Equal(cli.Run.Get<FileLogger>().Path, (string?)cli.LastResult?["path"]);
    }

    [Fact]
    public void QueryLogCountsTheWarnings()
    {
        using CliRun cli = new();
        int before = cli.Run.Get<Log>().WarningCount;
        cli.Run.Get<Log>().Warn("The first.");
        cli.Run.Get<Log>().Warn("The second.");

        cli.Enter("query log");

        Assert.Equal(before + 2, (int?)cli.LastResult?["warnings"]);
    }

    [Fact]
    public void QueryLogCountsTheErrors()
    {
        using CliRun cli = new();
        int before = cli.Run.Get<Log>().ErrorCount;
        cli.Run.Get<Log>().Error("The first.");
        cli.Run.Get<Log>().Error("The second.");

        cli.Enter("query log");

        Assert.Equal(before + 2, (int?)cli.LastResult?["errors"]);
    }

    // A run whose disk takes no new file, with or without the folder of the log.
    private static TestRun CreateRunWithFullDisk(bool hasFolder)
    {
        TestRun run = new();
        if (hasFolder)
            run.Files.CreateDirectory("Logs");
        run.Files.IsFull = true;

        return run;
    }

    // Writes the log files of count processes from before this one, the first one the oldest.
    private static void WriteOldFiles(MemoryFileSystem files, int count)
    {
        for (int day = 1; day <= count; day++)
        {
            files.WriteText(GetOldPath(day), string.Empty);
        }
    }

    private static string GetOldPath(int day) =>
        string.Create(CultureInfo.InvariantCulture, $"Logs/2026-04-{day:00}.log");

    private static string Read(MemoryFileSystem files) =>
        Encoding.UTF8.GetString(files.ReadBytes(FilePath).Value ?? []);
}
