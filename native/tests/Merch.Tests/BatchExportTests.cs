using Merch.Core;
using Xunit;

namespace Merch.Tests;

public sealed class BatchExportTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("merch-batch-");
    private string FilePath(string name) => Path.Combine(_folder.FullName, name);
    private void NoStagingFiles() => Assert.Empty(_folder.GetFiles(".tf-export-*"));
    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void AllPathsCheckedBeforeFirstEncoder()
    {
        var first = FilePath("first.png");
        int calls = 0;
        void Write(Stream s) { calls++; s.WriteByte(1); }
        Assert.Throws<DirectoryNotFoundException>(() => PairedExportWriter.WriteBatch([
            (first, Write), (FilePath("missing/out.psd"), Write)]));
        Assert.Throws<ArgumentException>(() => PairedExportWriter.WriteBatch([
            (first, Write), (FilePath("./first.png"), Write)]));
        Assert.Throws<IOException>(() => PairedExportWriter.WriteBatch([
            (first, Write), (FilePath("other.png "), Write)]));
        Assert.Equal(0, calls);
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData("write")]
    [InlineData("flush")]
    [InlineData("empty")]
    public void FailedOutputKeepsExistingJsonAndPublishesNothing(string failure)
    {
        var path = FilePath("config.json");
        var first = FilePath("new.png");
        File.WriteAllBytes(path, "{\"demo\":1}"u8.ToArray());
        var before = File.ReadAllBytes(path);
        void Fail(Stream stream)
        {
            if (failure == "empty") return;
            stream.WriteByte(123);
            if (failure == "write") throw new IOException("encoder failed");
            stream.Dispose(); // Force the writer's final Flush(true) to fail.
        }
        var error = Record.Exception(() => PairedExportWriter.WriteBatch([(first, s => s.WriteByte(42)), (path, Fail)]));
        if (failure == "flush") Assert.IsType<ObjectDisposedException>(error);
        else Assert.IsType<IOException>(error);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(first));
        NoStagingFiles();
    }

    [Fact]
    public void LateConflictRestoresOverwritesAndRemovesNewOutputsOnly()
    {
        var existing = FilePath("previous.png");
        var created = FilePath("new.psd");
        var other = FilePath("third.png");
        File.WriteAllText(existing, "original");
        Assert.Throws<IOException>(() => PairedExportWriter.WriteBatch([
            (existing, s => s.WriteByte(1)), (created, s => s.WriteByte(2)),
            (other, s => { s.WriteByte(3); File.WriteAllText(other, "foreign"); })]));
        Assert.Equal("original", File.ReadAllText(existing));
        Assert.False(File.Exists(created));
        Assert.Equal("foreign", File.ReadAllText(other));
        NoStagingFiles();
    }

    [Fact]
    public void ChangedJsonIsNeverOverwritten()
    {
        var path = FilePath("config.json");
        File.WriteAllText(path, "{}");
        Assert.Throws<IOException>(() => PairedExportWriter.WriteBatch([
            (path, s => { s.Write("{}"u8); File.WriteAllText(path, "[1]"); })]));
        Assert.Equal("[1]", File.ReadAllText(path));
        NoStagingFiles();
    }

    [Fact]
    public void LockedLaterTargetKeepsBothFiles()
    {
        var png = FilePath("a.png");
        var psd = FilePath("b.psd");
        File.WriteAllText(png, "png");
        File.WriteAllText(psd, "psd");
        using (File.Open(psd, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => PairedExportWriter.WriteBatch([
                (png, s => s.WriteByte(1)), (psd, s => s.WriteByte(2))]));
        Assert.Equal("png", File.ReadAllText(png));
        Assert.Equal("psd", File.ReadAllText(psd));
        NoStagingFiles();
    }

    [Fact]
    public void PublishesAllFilesAfterLastEncoderFinishes()
    {
        var png = FilePath("a.png");
        var psd = FilePath("b.psd");
        File.WriteAllText(png, "old");
        PairedExportWriter.WriteBatch([(png, s => s.Write("png"u8)), (psd, s =>
        {
            Assert.Equal("old", File.ReadAllText(png));
            Assert.False(File.Exists(psd));
            s.Write("psd"u8);
        })]);
        Assert.Equal("png", File.ReadAllText(png));
        Assert.Equal("psd", File.ReadAllText(psd));
        NoStagingFiles();
    }
}
