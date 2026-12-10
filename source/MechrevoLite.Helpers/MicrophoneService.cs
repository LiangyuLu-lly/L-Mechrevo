using System;
using System.Threading;

namespace MechrevoLite.Helpers;

internal static class MicrophoneService
{
    private const int PollIntervalMs = 300;
    private const int HotkeyDebounceMs = 600;
    private static readonly object Gate = new();
    private static Timer? _monitor;
    private static int _polling;
    private static bool? _lastMuted;
    private static long? _lastHotkeyTick;

    // Subscribers enqueue their display update. Notifications are serialized with reads and writes.
    internal static event Action<bool>? MutedChanged;

    internal static bool Available => TryGetMuted(out _);
    internal static bool IsMuted => TryGetMuted(out bool muted) && muted;

    private static bool TryGetMuted(out bool muted)
    {
        lock (Gate)
        {
            return AudioEndpointMic.TryGetMute(out muted);
        }
    }

    internal static void StartMonitoring()
    {
        lock (Gate)
        {
            _monitor ??= new Timer(_ => Poll(), null, PollIntervalMs, PollIntervalMs);
        }
    }

    internal static void StopMonitoring()
    {
        lock (Gate)
        {
            _monitor?.Dispose();
            _monitor = null;
            _lastMuted = null;
            _lastHotkeyTick = null;
        }
    }

    internal static bool SetMuted(bool muted)
    {
        lock (Gate)
        {
            return SetMutedCore(muted, "command");
        }
    }

    internal static void ToggleFromHotkey()
    {
        lock (Gate)
        {
            if (_monitor == null)
            {
                return;
            }
            long now = Environment.TickCount64;
            if (_lastHotkeyTick is long last && now - last < HotkeyDebounceMs)
            {
                return;
            }
            _lastHotkeyTick = now;
            if (AudioEndpointMic.TryGetMute(out bool muted))
            {
                SetMutedCore(!muted, "hotkey");
            }
            else
            {
                Logger.WriteLine("[mic] hotkey skipped: 默认录音端点不可用");
            }
        }
    }

    private static bool SetMutedCore(bool muted, string source)
    {
        bool confirmed = AudioEndpointMic.TrySetMute(muted, out string note);
        Logger.WriteLine($"[mic] SetMute({muted}) confirmed={confirmed} · {source} · {note}");
        if (confirmed && _monitor != null)
        {
            Observe(muted, notifyInitial: true);
        }
        return confirmed;
    }

    private static void Poll()
    {
        if (Interlocked.Exchange(ref _polling, 1) != 0)
        {
            return;
        }
        try
        {
            lock (Gate)
            {
                if (_monitor != null && AudioEndpointMic.TryGetMute(out bool muted))
                {
                    Observe(muted, notifyInitial: false);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private static void Observe(bool muted, bool notifyInitial)
    {
        bool changed = _lastMuted != muted && (_lastMuted.HasValue || notifyInitial);
        _lastMuted = muted;
        if (!changed)
        {
            return;
        }
        try
        {
            MutedChanged?.Invoke(muted);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[mic] 状态通知失败 · " + ex.GetType().Name);
        }
    }
}
