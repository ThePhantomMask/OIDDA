using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Hands to the game thread what arrives on another one. OIDDA has no locks: its state belongs to the game thread, and this is the only door.
/// The RPCs and the network events are expected on the game thread, so normally nothing passes through here. If the engine, a driver or the game calls them from elsewhere, it is safe too.
/// </summary>
internal sealed class OIDDAGameThreadQueue
{
    /// <summary> Most actions waiting. </summary>
    public const int Capacity = 1024;

    readonly object _gate = new();
    readonly OIDDAProviderGuard _guard = new("An action from another thread", "it was dropped");
    List<Action> _waiting = new(), _running = new();
    int _dropped;

    /// <summary> Actions refused because too many were waiting. </summary>
    public int Dropped { get { lock (_gate) return _dropped; } }

    /// <param name="action">What to do.</param>
    /// <param name="canDrop">For what can be lost (metrics, states): refused when the queue is half full, to leave room for the rest.</param>
    public bool Post(Action action, bool canDrop)
    {
        lock (_gate)
        {
            if (_waiting.Count >= (canDrop ? Capacity / 2 : Capacity))
            {
                _dropped++;
                return false;
            }

            _waiting.Add(action);
            return true;
        }
    }

    /// <summary> On the game thread: does what was waiting, in order. What is added meanwhile waits for the next call. </summary>
    public void Run()
    {
        lock (_gate)
        {
            if (_waiting.Count == 0) return;
            (_waiting, _running) = (_running, _waiting);
        }

        foreach (var action in _running)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                _guard.Report(e);
            }
        }
        _running.Clear();
    }

    public void Clear()
    {
        lock (_gate) _waiting.Clear();
    }
}
