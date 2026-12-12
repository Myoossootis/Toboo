namespace Toboo.Desktop.Services;

internal sealed class CameraReleaseTimeoutException(Task worker)
    : IOException("相机驱动仍阻塞读取，请等待摄像头释放或重启应用。")
{
    // The native worker still owns the camera. Observe any late failure even after the window closes.
    internal Task Released { get; } = ObserveAsync(worker);
    private static async Task ObserveAsync(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
}

internal static class CameraCaptureWorker
{
    private static readonly HashSet<int> Owners = [];

    internal static Task Start(int device, Action capture) => Task.Run(() =>
    {
        lock (Owners)
            if (!Owners.Add(device)) throw new IOException("上次采集尚未释放此摄像头，请稍后重试。");
        try { capture(); }
        finally { lock (Owners) Owners.Remove(device); }
    });

    internal static async Task WaitForReleaseAsync(Task worker, TimeSpan? timeout = null)
    {
        try { await worker.WaitAsync(timeout ?? TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (TimeoutException) { throw new CameraReleaseTimeoutException(worker); }
    }
}
