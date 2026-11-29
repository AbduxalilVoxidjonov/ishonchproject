using System.Collections.Concurrent;

namespace IshonchMac;

/// <summary>
/// Xizmat oqimi: barcha buyruqlar (1C ulanishlari lug'ati va h.k.) bitta oqimda, o'z SynchronizationContext i bilan bajariladi —
/// Windows dagi UI oqimi kabi (await dan keyin ham shu oqimga qaytadi).
/// </summary>
sealed class ServiceThread : SynchronizationContext, IDisposable
{
    readonly BlockingCollection<(SendOrPostCallback, object?)> queue = new();
    readonly Thread thread;

    public ServiceThread()
    {
        thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (cb, state) in queue.GetConsumingEnumerable())
            {
                try { cb(state); }
                catch (Exception e) { IshonchDesktop.Models.Log.Error("Xizmat oqimi", e); }
            }
        }) { IsBackground = true, Name = "ishonch-service" };
        thread.Start();
    }

    public bool IsCurrent => Thread.CurrentThread == thread;

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (!queue.IsAddingCompleted) queue.Add((d, state));
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (IsCurrent) { d(state); return; }
        using var done = new ManualResetEventSlim();
        Post(s => { try { d(s); } finally { done.Set(); } }, state);
        done.Wait();
    }

    public override SynchronizationContext CreateCopy() => this;

    public void Dispose() => queue.CompleteAdding();
}
