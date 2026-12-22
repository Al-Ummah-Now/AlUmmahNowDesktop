using AlUmmahNow.Studio.Linux;
using AlUmmahNow.Studio.Live;

List<LiveFragment> fragments = [];
if (args.Length > 0)
{
    using var parser = new FragmentStream(fragments.Add);
    using var file = File.OpenRead(args[0]);
    var chunk = new byte[997];
    while (file.Read(chunk) is > 0 and var length) parser.Write(chunk, 0, length);
    parser.Complete();
}
else
{
    Gst.Module.Initialize();
    string[]? options = [];
    Gst.Functions.Init(ref options);
    var source = new GstLiveSource();
    try
    {
        await source.StartPipelineAsync("missingelement", "audiotestsrc", false, 2500000, fragments.Add);
        throw new InvalidDataException();
    }
    catch (LiveException e) when (e.Reason == LiveFailure.MissingElement && e.Element == "missingelement") { }

    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int frames = 0;
    double peak = 0;
    source.PreviewJpeg += _ => frames++;
    source.MicrophonePeak += level => peak = Math.Max(peak, level);
    try
    {
        await source.StartPipelineAsync("videotestsrc is-live=true pattern=ball", "audiotestsrc is-live=true",
            false, 2500000, fragment =>
            {
                fragments.Add(fragment);
                if (fragments.Count == 10) ready.TrySetResult();
            });
        await await Task.WhenAny(ready.Task, source.Completion).WaitAsync(TimeSpan.FromSeconds(45));
    }
    finally { await source.StopAsync(); }
    if (frames == 0 || peak == 0) throw new InvalidDataException();
}

if (fragments.Count < 10) throw new InvalidDataException($"Got {fragments.Count} fragments");
using var movie = File.Create("synthetic.mp4");
movie.Write(fragments[0].Init);
foreach (var f in fragments.Take(10))
{
    if (Math.Abs(f.Seconds - 2) > .1) throw new InvalidDataException($"Duration {f.Seconds}");
    movie.Write(f.Media);
}
