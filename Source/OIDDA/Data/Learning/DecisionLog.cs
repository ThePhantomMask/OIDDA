using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Fixed-size history of the DDA decisions. When it is full the oldest decision is dropped.
/// </summary>
public class DecisionLog
{
    public const int DefaultCapacity = 100;

    DecisionRecord[] _items;
    int _start, _count;

    public DecisionLog(int capacity = DefaultCapacity)
    {
        _items = new DecisionRecord[Math.Max(1, capacity)];
    }

    public int Capacity => _items.Length;

    public int Count => _count;

    /// <summary> Decision by age: 0 is the oldest still kept, <c>Count - 1</c> the newest. </summary>
    public DecisionRecord this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[(_start + index) % _items.Length];
        }
    }

    public void Add(in DecisionRecord record)
    {
        if (_count < _items.Length)
        {
            _items[(_start + _count) % _items.Length] = record;
            _count++;
            return;
        }

        _items[_start] = record;
        _start = (_start + 1) % _items.Length;
    }

    public void Clear()
    {
        Array.Clear(_items, 0, _items.Length);
        _start = _count = 0;
    }

    /// <summary>
    /// Changes the size, keeping the newest decisions if the new size is smaller than the count.
    /// </summary>
    public void Resize(int capacity)
    {
        capacity = Math.Max(1, capacity);
        if (capacity == _items.Length) return;

        var kept = Math.Min(_count, capacity);
        var items = new DecisionRecord[capacity];
        for (int i = 0; i < kept; i++)
            items[i] = this[_count - kept + i];

        _items = items;
        _start = 0;
        _count = kept;
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the decisions, oldest first.
    /// </summary>
    public void CopyTo(List<DecisionRecord> result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));

        result.Clear();
        for (int i = 0; i < _count; i++)
            result.Add(this[i]);
    }
}
