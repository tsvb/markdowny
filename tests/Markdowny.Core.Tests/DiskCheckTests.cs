using Markdowny.Core.Documents;

namespace Markdowny.Core.Tests;

public class DiskCheckTests
{
    private static readonly byte[] Saved = DiskCheck.Hash("saved"u8);
    private static readonly byte[] Pending = DiskCheck.Hash("pending"u8);
    private static readonly byte[] Other = DiskCheck.Hash("other"u8);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileThatIsGoneIsReportedAsDeleted(bool isDirty) =>
        Assert.Equal(DiskResponse.ShowDeleted, DiskCheck.AfterChange(false, null, Saved, null, isDirty));

    [Fact]
    public void AFileThatCouldntBeReadIsLeftAlone() =>
        Assert.Equal(DiskResponse.None, DiskCheck.AfterChange(true, null, Saved, null, isDirty: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSameBytesArentAChange(bool isDirty)
    {
        Assert.Equal(DiskResponse.None, DiskCheck.AfterChange(true, DiskCheck.Hash("saved"u8), Saved, null, isDirty));
        // Our own save, still being written.
        Assert.Equal(DiskResponse.None, DiskCheck.AfterChange(true, DiskCheck.Hash("pending"u8), Saved, Pending, isDirty));
    }

    [Fact]
    public void AChangeReloadsWhenNothingIsUnsaved()
    {
        Assert.Equal(DiskResponse.Reload, DiskCheck.AfterChange(true, Other, Saved, Pending, isDirty: false));
        // A document that has never been compared yet.
        Assert.Equal(DiskResponse.Reload, DiskCheck.AfterChange(true, Other, null, null, isDirty: false));
    }

    [Fact]
    public void AChangeAsksWhenThereAreUnsavedEdits() =>
        Assert.Equal(DiskResponse.ShowChanged, DiskCheck.AfterChange(true, Other, Saved, Pending, isDirty: true));

    [Fact]
    public void AutoSaveMayWriteOnlyOverWhatItLastSaw()
    {
        Assert.True(DiskCheck.MatchesSaved(DiskCheck.Hash("saved"u8), Saved));
        Assert.True(DiskCheck.MatchesSaved(null, Saved)); // Gone: saving creates it again.
        Assert.True(DiskCheck.MatchesSaved(Other, null)); // Never loaded or saved here.
        Assert.False(DiskCheck.MatchesSaved(Other, Saved));
    }

    public static TheoryData<Exception?, DiskResponse> AutomaticReloadFailures => new()
    {
        { null, DiskResponse.None },
        { new UndecodableTextException("Not text.", new InvalidDataException()), DiskResponse.ShowChanged },
        { new IOException("In use."), DiskResponse.CheckAgain },
        { new FileNotFoundException(), DiskResponse.None },
        { new DirectoryNotFoundException(), DiskResponse.None },
        { new UnauthorizedAccessException(), DiskResponse.None },
    };

    [Theory]
    [MemberData(nameof(AutomaticReloadFailures))]
    public void AFailedAutomaticReloadIsRetriedOnlyWhenTheFileIsBusy(Exception? error, DiskResponse expected) =>
        Assert.Equal(expected, DiskCheck.AfterReloadFailed(error));

    public static TheoryData<Exception?, DiskResponse> ReloadButtonFailures => new()
    {
        { null, DiskResponse.None },
        { new FileNotFoundException(), DiskResponse.ShowDeleted },
        { new DirectoryNotFoundException(), DiskResponse.ShowDeleted },
        { new IOException("In use."), DiskResponse.ShowChanged },
        { new UndecodableTextException("Not text.", new InvalidDataException()), DiskResponse.ShowChanged },
        { new UnauthorizedAccessException(), DiskResponse.ShowChanged },
    };

    [Theory]
    [MemberData(nameof(ReloadButtonFailures))]
    public void AFailedReloadByHandSaysWhy(Exception? error, DiskResponse expected) =>
        Assert.Equal(expected, DiskCheck.AfterReloadClicked(error));

    [Fact]
    public async Task FilesAreHashedAsTheyAreRead()
    {
        var path = Path.Combine(Path.GetTempPath(), $"markdowny-hash-{Guid.NewGuid():N}.md");
        Assert.Null(await DiskCheck.HashFileAsync(path));
        try
        {
            var bytes = new byte[300_000];
            new Random(7).NextBytes(bytes);
            await File.WriteAllBytesAsync(path, bytes);
            Assert.Equal(DiskCheck.Hash(bytes), await DiskCheck.HashFileAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
