using FlaxEngine;
using System;

namespace OIDDA.Network;

/// <summary>
/// Looks after the calls to code of the game (a provider): an exception never reaches the game loop, what went wrong is logged, and a provider that
/// keeps failing is left alone for a while.
/// The log has the type of an exception and never its message, which could carry a key, a token or a connection string.
/// </summary>
internal sealed class OIDDAProviderGuard
{
    const int FailuresBeforePause = 3;
    const double FirstPause = 5.0, LongestPause = 60.0, SecondsBetweenLogs = 60.0;

    /// <summary> Seconds, from a clock that only moves forward. Replaced in the tests. </summary>
    internal static Func<double> Clock = DefaultClock;

    internal static double DefaultClock() => Environment.TickCount64 / 1000.0;

    readonly string _name, _fallback;
    int _failures;
    double _pause, _pausedUntil = double.NegativeInfinity, _nextLog = double.NegativeInfinity;

    /// <param name="name">What the provider is, for the log.</param>
    /// <param name="fallback">What OIDDA does without it, for the log.</param>
    public OIDDAProviderGuard(string name, string fallback)
    {
        _name = name;
        _fallback = fallback;
    }

    /// <summary> False while the provider is left alone after repeated failures. </summary>
    public bool CanCall => Clock() >= _pausedUntil;

    public void Succeeded()
    {
        if (_failures >= FailuresBeforePause)
        {
            Debug.Log($"[OIDDA Network] {_name} works again.");
            _nextLog = double.NegativeInfinity;
        }
        _failures = 0;
        _pause = 0.0;
        _pausedUntil = double.NegativeInfinity;
    }

    /// <summary> The provider failed. After a few times in a row it is paused, each time for longer. </summary>
    public void Failed(Exception e = null)
    {
        _failures++;
        if (_failures < FailuresBeforePause)
        {
            Report(e);
            return;
        }

        _pause = _pause <= 0.0 ? FirstPause : Math.Min(_pause * 2.0, LongestPause);
        _pausedUntil = Clock() + _pause;
        Report(e, $" It failed {_failures} times in a row: it is not called for {_pause:F0} seconds.");
    }

    /// <summary>
    /// Only logs the failure. For a provider that works on what a client sends: if it were paused, one client could turn it off for everybody.
    /// </summary>
    public void Report(Exception e, string more = "")
    {
        var now = Clock();
        if (now < _nextLog && more == "") return;

        _nextLog = now + SecondsBetweenLogs;
        Debug.LogError($"[OIDDA Network] {_name} failed ({(e != null ? e.GetType().Name : "it said it could not answer")}): {_fallback}.{more}");
    }
}
