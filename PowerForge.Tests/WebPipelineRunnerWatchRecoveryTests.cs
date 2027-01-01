using System.Threading.Channels;
using PowerForge.Web;
using PowerForge.Web.Cli;

namespace PowerForge.Tests;

public sealed class WebPipelineRunnerWatchRecoveryTests
{
    [Fact]
    public async Task WatchPipeline_DoesNotRebuildBecauseOfItsOwnProfileAndCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-watch-own-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "content"));
        var pipeline = Path.Combine(root, "pipeline.json");
        var page = Path.Combine(root, "content", "index.md");
        File.WriteAllText(pipeline,
            """{"cache":true,"cachePath":"cache.json","profilePath":"profile.json","steps":[{"task":"build","config":"site.json","out":"_site"}]}""");
        File.WriteAllText(Path.Combine(root, "site.json"), """{"collections":[{"name":"pages","input":"content","output":"/"}]}""");
        File.WriteAllText(page, "---\ntitle: Home\nslug: index\n---\nFirst");
        var runs = Channel.CreateUnbounded<WebPipelineResult>();
        using var cancellation = new CancellationTokenSource();
        var watcher = Task.Factory.StartNew(() => WebPipelineRunner.WatchPipelineLoop(pipeline, new WebConsoleLogger(),
            cancellation.Token, true, false, null, null, null, result => runs.Writer.TryWrite(result)),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True((await runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1))).Success);
            Assert.True(File.Exists(Path.Combine(root, "profile.json")));
            Assert.True(File.Exists(Path.Combine(root, "cache.json")));
            // Windows can report the folders created above late, which starts one more build. Its own files would start another after every build.
            var extraBuilds = 0;
            while (await HasBuiltAgainAsync(TimeSpan.FromSeconds(3)))
                Assert.True(++extraBuilds < 3, "The website is built again and again without a change.");

            File.WriteAllText(page, "---\ntitle: Home\nslug: index\n---\nSecond");
            Assert.True(await HasBuiltAgainAsync(TimeSpan.FromMinutes(1)));
        }
        finally
        {
            cancellation.Cancel();
            await watcher.WaitAsync(TimeSpan.FromMinutes(1));
            Directory.Delete(root, recursive: true);
        }

        async Task<bool> HasBuiltAgainAsync(TimeSpan timeout)
        {
            using var limit = new CancellationTokenSource(timeout);
            try
            {
                await runs.Reader.ReadAsync(limit.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    public async Task WatchPipeline_RecoversAfterInvalidConfigurationSave(bool invalidOutput, bool inherited = false)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-web-watch-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "content"));
        var pipeline = Path.Combine(root, "pipeline.json");
        var editedConfig = inherited ? Path.Combine(root, "config", "base.json") : pipeline;
        Directory.CreateDirectory(Path.GetDirectoryName(editedConfig)!);
        if (inherited) File.WriteAllText(pipeline, "{\"extends\":\"config/base.json\"}");
        File.WriteAllText(editedConfig, invalidOutput
            ? """{"steps":[{"task":"build","config":"site.json","out":"_site"}]}"""
            : "{ incomplete json");
        File.WriteAllText(Path.Combine(root, "site.json"), """{"collections":[{"name":"pages","input":"content","output":"/"}]}""");
        File.WriteAllText(Path.Combine(root, "content", "index.md"), "---\ntitle: Home\nslug: index\n---\nRecovered content");
        var runs = Channel.CreateUnbounded<WebPipelineResult>();
        using var cancellation = new CancellationTokenSource();
        var watcher = Task.Factory.StartNew(() => WebPipelineRunner.WatchPipelineLoop(pipeline, new WebConsoleLogger(),
            cancellation.Token, false, false, null, null, null, result => runs.Writer.TryWrite(result)),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var failed = await runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1));
            if (invalidOutput)
            {
                Assert.True(failed.Success);
                File.WriteAllText(editedConfig, inherited
                    ? """{"steps":[{"task":"build","config":"site.json","out":"config","clean":true}]}"""
                    : """{"steps":[{"task":"build","config":"site.json","out":"."}]}""");
                do
                {
                    failed = await runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1));
                } while (failed.Success);
            }
            Assert.False(failed.Success);
            Assert.False(watcher.IsCompleted);
            File.WriteAllText(editedConfig, """{"steps":[{"task":"build","config":"site.json","out":"_site"}]}""");
            WebPipelineResult recovered;
            do
            {
                recovered = await runs.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromMinutes(1));
            } while (!recovered.Success);
            Assert.Contains("Recovered content", File.ReadAllText(Path.Combine(root, "_site", "index.html")));
            Assert.False(watcher.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
            await watcher.WaitAsync(TimeSpan.FromMinutes(1));
            Directory.Delete(root, recursive: true);
        }
    }
}
