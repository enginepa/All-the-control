using System.Security.Cryptography;
using System.Text;

namespace ATC.Core.Security;

/// <summary>
/// Windows named Mutex ensuring single portable instance per workspace or global bus lock.
/// </summary>
public sealed class SingleInstanceMutex : IDisposable
{
    private Mutex? _mutex;
    private bool _ownsMutex;

    public string MutexName { get; }
    public bool Acquired => _ownsMutex;

    private SingleInstanceMutex(Mutex? mutex, bool ownsMutex, string mutexName)
    {
        _mutex = mutex;
        _ownsMutex = ownsMutex;
        MutexName = mutexName;
    }

    public static SingleInstanceMutex TryAcquire(string key, TimeSpan? timeout = null)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        var globalName = $"Global\\ATC_{hash}";
        var localName = $"Local\\ATC_{hash}";

        Mutex? mutex = null;
        string usedName = globalName;
        try
        {
            mutex = new Mutex(initiallyOwned: false, globalName);
        }
        catch (UnauthorizedAccessException)
        {
            usedName = localName;
            mutex = new Mutex(initiallyOwned: false, localName);
        }

        bool acquired = false;
        try
        {
            acquired = mutex.WaitOne(timeout ?? TimeSpan.Zero, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }

        if (!acquired)
        {
            mutex.Dispose();
            return new SingleInstanceMutex(null, false, usedName);
        }

        return new SingleInstanceMutex(mutex, true, usedName);
    }

    public void Dispose()
    {
        if (_mutex is null)
        {
            return;
        }
        try
        {
            if (_ownsMutex)
            {
                _mutex.ReleaseMutex();
            }
        }
        catch
        {
            // Ignore release errors on teardown.
        }
        finally
        {
            _ownsMutex = false;
            _mutex.Dispose();
            _mutex = null;
        }
    }
}
