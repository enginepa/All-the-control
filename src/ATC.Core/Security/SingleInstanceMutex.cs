using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ATC.Core.Security;

/// <summary>
/// Windows named Mutex + AutoReset EventWaitHandle ensuring a single portable instance
/// per workspace and allowing secondary launches to immediately wake and focus the primary window.
/// </summary>
public sealed class SingleInstanceMutex : IDisposable
{
    private const uint AsfwAny = unchecked((uint)-1);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private RegisteredWaitHandle? _wakeRegistration;
    private bool _ownsMutex;

    public string MutexName { get; }
    public string WakeEventName { get; }
    public bool Acquired => _ownsMutex;

    private SingleInstanceMutex(Mutex? mutex, bool ownsMutex, string mutexName, string wakeEventName)
    {
        _mutex = mutex;
        _ownsMutex = ownsMutex;
        MutexName = mutexName;
        WakeEventName = wakeEventName;
    }

    public static SingleInstanceMutex TryAcquire(string key, TimeSpan? timeout = null)
    {
        var normalizedKey = NormalizeKey(key);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedKey)))[..24];
        var globalName = $"Global\\ATC_{hash}";
        var localName = $"Local\\ATC_{hash}";
        var globalWake = $"Global\\ATC_Wake_{hash}";
        var localWake = $"Local\\ATC_Wake_{hash}";

        Mutex? mutex = null;
        string usedName = globalName;
        string usedWake = globalWake;
        try
        {
            mutex = new Mutex(initiallyOwned: false, globalName);
        }
        catch (UnauthorizedAccessException)
        {
            usedName = localName;
            usedWake = localWake;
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
            return new SingleInstanceMutex(null, false, usedName, usedWake);
        }

        return new SingleInstanceMutex(mutex, true, usedName, usedWake);
    }

    /// <summary>
    /// Starts a zero-polling ThreadPool wait on the named wake event so secondary launches
    /// immediately bring the running primary window to the foreground.
    /// </summary>
    public void StartWakeListener(Action onWakeRequested)
    {
        if (!_ownsMutex || _wakeEvent is not null)
        {
            return;
        }

        try
        {
            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        }
        catch (UnauthorizedAccessException)
        {
            var localName = WakeEventName.StartsWith("Global\\", StringComparison.OrdinalIgnoreCase)
                ? "Local\\" + WakeEventName["Global\\".Length..]
                : WakeEventName;
            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, localName);
        }

        _wakeRegistration = ThreadPool.RegisterWaitForSingleObject(
            _wakeEvent,
            (_, timedOut) =>
            {
                if (!timedOut)
                {
                    onWakeRequested();
                }
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>
    /// Signals the already-running primary instance to restore and focus its main window.
    /// </summary>
    public bool SignalExistingInstance()
    {
        if (OperatingSystem.IsWindows())
        {
            try { AllowSetForegroundWindow(AsfwAny); } catch { }
        }

        var candidates = new List<string> { WakeEventName };
        if (WakeEventName.StartsWith("Global\\", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add("Local\\" + WakeEventName["Global\\".Length..]);
        }

        foreach (var name in candidates)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(name, out var existing))
                {
                    using (existing)
                    {
                        return existing.Set();
                    }
                }
            }
            catch
            {
                // Try next namespace candidate.
            }
        }
        return false;
    }

    private static string NormalizeKey(string key)
    {
        var trimmed = key.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_wakeRegistration is not null)
        {
            try { _wakeRegistration.Unregister(null); } catch { }
            _wakeRegistration = null;
        }
        if (_wakeEvent is not null)
        {
            try { _wakeEvent.Dispose(); } catch { }
            _wakeEvent = null;
        }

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
