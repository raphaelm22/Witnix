using System.Diagnostics;
using Witnix.Core.IO;
using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class MissingMetadataTests
{
    [Fact]
    public void A_tolerant_read_of_a_held_file_gives_up_at_once()
    {
        var dir = Directory.CreateTempSubdirectory("tt-held-").FullName;
        try
        {
            var path = Path.Combine(dir, RecordingFolder.MetadataFile);
            File.WriteAllText(path, "{}");
            using var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var watch = Stopwatch.StartNew();

            Assert.Null(JsonFile.TryRead(path));

            Assert.InRange(watch.ElapsedMilliseconds, 0, 99); // the UI thread reads this way
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("no such folder")]
    public void A_missing_file_is_no_metadata_at_once(string sub)
    {
        var dir = Directory.CreateTempSubdirectory("tt-missing-").FullName;
        try
        {
            var rec = new RecordingFolder(Path.Combine(dir, sub));
            var watch = Stopwatch.StartNew();

            Assert.Null(rec.LoadMetadata());

            // only a held file is tried again (for about a second)
            Assert.InRange(watch.ElapsedMilliseconds, 0, 500);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
