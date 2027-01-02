using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Hands to the game thread what arrives on another one. OIDDA has no locks: its state belongs to the game thread, and this is the only door.
/// The RPCs and the network events are expected on the game thread, so normally nothing passes through here. If the engine, a driver or the game calls them from elsewhere, it is safe too.
/// </summary>
/// <remarks>
/// It is bounded in everything a client can send: how much waits in all, how much of each client, and how many bytes. When it is full the new one is refused, what was waiting stays, and the log
/// says it at the next <see cref="Run"/>. Nothing is done after <see cref="Close"/>.
/// </remarks>
internal sealed class OIDDAGameThreadQueue
{
    /// <summary> Most actions waiting. What can be lost has half of it, and the changes of the network have <see cref="ControlRoom"/> more. </summary>
    public const int Capacity = 1024, ControlRoom = 64;

    /// <summary> Most actions that can be lost waiting for one client, so that one cannot take the room of the others. </summary>
    public const int MaxPerSender = 64;

    /// <summary> Most bytes waiting in what can be lost. </summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    const double SecondsBetweenLogs = 60.0;

    sealed class Item
    {
        public Action Action;
        public OIDDAQueueLane Lane;
        public uint? Sender;
        public int Bytes;
    }

    readonly object _gate = new();
    readonly OIDDAProviderGuard _guard = new("An action from another thread", "it was dropped");
    readonly Queue<Item> _waiting = new();
    readonly Dictionary<uint, int> _perSender = new();   // droppable ones
    readonly Dictionary<uint, Item> _latest = new();     // important ones
    int _bytes, _dropped, _lost;
    int _reportedDropped, _reportedLost;
    double _nextLog = double.NegativeInfinity;
    bool _closed;

    /// <summary> Actions refused because too many were waiting. </summary>
    public int Dropped { get { lock (_gate) return _dropped; } }

    /// <summary> Those of them that were not meant to be lost. </summary>
    public int Lost { get { lock (_gate) return _lost; } }

    public int Count { get { lock (_gate) return _waiting.Count; } }

    public bool Post(Action action, bool canDrop) => Post(action, canDrop ? OIDDAQueueLane.Droppable : OIDDAQueueLane.Important);

    /// <param name="action">What to do.</param>
    /// <param name="lane">Whether it can be lost.</param>
    /// <param name="sender">The client it comes from. An important one takes the place of the one of the same client that is still waiting: only the latest counts.</param>
    /// <param name="bytes">How much memory it holds.</param>
    /// <returns> False if it was refused. </returns>
    public bool Post(Action action, OIDDAQueueLane lane, uint? sender = null, int bytes = 0)
    {
        lock (_gate)
        {
            if (_closed) return false;

            int mine = 0;
            switch (lane)
            {
                case OIDDAQueueLane.Droppable:
                    if (sender != null) _perSender.TryGetValue(sender.Value, out mine);
                    if (_waiting.Count >= Capacity / 2 || mine >= MaxPerSender || bytes > MaxBytes - _bytes)
                    {
                        _dropped++;
                        return false;
                    }

                    if (sender != null) _perSender[sender.Value] = mine + 1;
                    _bytes += bytes;
                    break;

                case OIDDAQueueLane.Important when sender != null && _latest.TryGetValue(sender.Value, out var same):
                    same.Action = action;
                    return true;

                default:
                    if (_waiting.Count >= Capacity + (lane == OIDDAQueueLane.Control ? ControlRoom : 0))
                    {
                        _dropped++;
                        _lost++;
                        return false;
                    }
                    break;
            }

            var item = new Item { Action = action, Lane = lane, Sender = sender, Bytes = bytes };
            _waiting.Enqueue(item);
            if (lane == OIDDAQueueLane.Important && sender != null) _latest[sender.Value] = item;
            return true;
        }
    }

    /// <summary>
    /// On the game thread: does what was waiting, in order, each thing once. What is added meanwhile waits for the next call. One of the actions may call this, or <see cref="Close"/>.
    /// </summary>
    public void Run()
    {
        int count;
        lock (_gate) count = _waiting.Count;

        for (; count > 0; count--)
        {
            Action action;
            lock (_gate)
            {
                if (_waiting.Count == 0) break; // an action did the others, or closed the queue
                action = Take().Action;
            }

            try
            {
                action();
            }
            catch (Exception e)
            {
                _guard.Report(e);
            }
        }

        Report();
    }

    // Under the lock.
    Item Take()
    {
        var item = _waiting.Dequeue();
        if (item.Sender is { } sender)
        {
            if (item.Lane == OIDDAQueueLane.Important) _latest.Remove(sender);
            else if (item.Lane == OIDDAQueueLane.Droppable && --_perSender[sender] == 0) _perSender.Remove(sender);
        }
        _bytes -= item.Lane == OIDDAQueueLane.Droppable ? item.Bytes : 0;
        return item;
    }

    // On the game thread, and not at every update. What was not meant to be lost is an error.
    void Report()
    {
        int dropped, lost;
        lock (_gate)
        {
            dropped = _dropped - _reportedDropped;
            lost = _lost - _reportedLost;
            if (dropped == 0) return;

            var now = OIDDAProviderGuard.Clock();
            if (now < _nextLog) return;
            _nextLog = now + SecondsBetweenLogs;
            _reportedDropped = _dropped;
            _reportedLost = _lost;
        }

        if (lost > 0) Debug.LogError($"[OIDDA Network] Too much arrived on another thread between two updates: {lost} keys, credentials or changes of the network were lost, and {dropped - lost} states or metrics.");
        else Debug.LogWarning($"[OIDDA Network] Too much arrived on another thread between two updates: {dropped} states or metrics were dropped.");
    }

    /// <summary> Forgets what is waiting: it belongs to a run that is over. With <paramref name="keepControl"/> the changes of the network stay, in their order. </summary>
    public void Clear(bool keepControl = false)
    {
        lock (_gate)
        {
            for (int n = _waiting.Count; n > 0; n--)
            {
                var item = Take();
                if (keepControl && item.Lane == OIDDAQueueLane.Control) _waiting.Enqueue(item);
            }
        }
    }

    /// <summary> Forgets what is waiting and takes nothing more, until <see cref="Open"/>: the script it works for is off. </summary>
    public void Close()
    {
        lock (_gate) _closed = true;
        Clear();
    }

    public void Open()
    {
        Clear();
        lock (_gate) _closed = false;
    }
}
