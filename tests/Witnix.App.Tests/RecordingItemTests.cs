using Witnix.App.ViewModels;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

public class RecordingItemTests
{
    [Fact]
    public Task A_recording_whose_metadata_is_held_stays_in_the_list() => UiSession.Instance.Dispatch(() =>
    {
        var dir = Directory.CreateTempSubdirectory("recording_").FullName;
        try
        {
            var rec = new RecordingFolder(dir);
            var meta = RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0));
            meta.Name = "Weekly sync";
            rec.WriteMetadata(meta);
            var item = RecordingItem.Read(dir)!;

            using (new FileStream(rec.PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Assert.True(item.Refresh()); // false would take it off the list as deleted
                Assert.InRange(watch.ElapsedMilliseconds, 0, 500); // on the UI thread: no retries
            }
            Assert.Equal("Weekly sync", item.Title);

            File.Delete(rec.PathOf(RecordingFolder.MetadataFile));
            Assert.False(item.Refresh());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }, TestContext.Current.CancellationToken);
}
