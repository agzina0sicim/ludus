using System.Collections.Concurrent;

namespace Ludus.Infrastructure.Imports;

public sealed class ImportGate : IDisposable
{
    private readonly ConcurrentDictionary<long, SemaphoreSlim> roots = [];
    private readonly SemaphoreSlim entrance = new(1, 1);
    private readonly SemaphoreSlim maintenance = new(1, 1);
    private readonly object counterLock = new();
    private int active;

    public async Task<IDisposable> ForRootAsync(long rootId, CancellationToken cancellationToken)
    {
        var root = roots.GetOrAdd(rootId, _ => new SemaphoreSlim(1, 1));
        await root.WaitAsync(cancellationToken);
        try
        {
            await entrance.WaitAsync(cancellationToken);
            try
            {
                lock (counterLock)
                {
                    if (active == 0 && !maintenance.Wait(0)) throw new InvalidOperationException("Maintenance lock is held.");
                    active++;
                }
            }
            finally { entrance.Release(); }
        }
        catch
        {
            root.Release();
            throw;
        }
        return new Lease(() =>
        {
            lock (counterLock)
            {
                if (--active == 0) maintenance.Release();
            }
            root.Release();
        });
    }

    public async Task<IDisposable> ForAllRootsAsync(CancellationToken cancellationToken)
    {
        await entrance.WaitAsync(cancellationToken);
        try { await maintenance.WaitAsync(cancellationToken); }
        catch { entrance.Release(); throw; }
        return new Lease(() => { maintenance.Release(); entrance.Release(); });
    }

    public void Dispose()
    {
        foreach (var root in roots.Values) root.Dispose();
        entrance.Dispose();
        maintenance.Dispose();
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? releaseOnce = release;
        public void Dispose() => Interlocked.Exchange(ref releaseOnce, null)?.Invoke();
    }
}
