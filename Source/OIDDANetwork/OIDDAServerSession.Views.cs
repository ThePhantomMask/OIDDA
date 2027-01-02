using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

// What each client may see, when it is not every group.
public sealed partial class OIDDAServerSession
{
    // The clients that see the same groups get the same message. Kept from one call to the next, so nothing is allocated while the clients stay the same.
    sealed class View
    {
        public readonly List<uint> Groups = new();
        public readonly List<uint> Clients = new();
        public uint OwnGroup;

        // A client that may not see its own group still gets its own state: the message is only for it.
        public bool IsAlone;
        public uint[] Targets = Array.Empty<uint>();
    }

    const float AuthorizerRetry = 5f;

    readonly List<View> _views = new();
    int _viewCount;
    readonly List<uint> _knownGroups = new();
    readonly List<uint> _seenGroups = new();
    readonly List<KeyValuePair<uint, OIDDAStateSnapshot>> _seenStates = new();
    readonly Dictionary<uint, float> _authorizerRetryAt = new();
    readonly OIDDAProviderGuard _authorizerGuard = new("The group authorizer", "the client it was asked about sees no group for 5 seconds");
    bool _warnedNoAuthorizer;
    float _now;

    /// <summary> Which groups each client is told about. It can change at any time. </summary>
    public OIDDAGroupVisibility GroupVisibility { get; set; } = OIDDAGroupVisibility.AllGroups;

    // One message for each set of groups that some client may see. The states and the players of the other groups are never written in it.
    List<OutgoingState> BuildMessagesPerView(bool replicateToAll, bool includeHostPlayer, bool allowUnreliable, bool onlyOwnGroup)
    {
        CollectEntries(includeHostPlayer && replicateToAll);

        _knownGroups.Clear();
        for (int i = 0; i < _groupStates.Count; i++) _knownGroups.Add(_groupStates[i].Key);
        for (int i = 0; i < _entries.Count; i++)
            if (!_knownGroups.Contains(_entries[i].GroupId)) _knownGroups.Add(_entries[i].GroupId);

        _viewCount = 0;
        for (int i = 0; i < _memberships.Count; i++)
        {
            var (id, ownGroup) = _memberships[i];
            _seenGroups.Clear();
            for (int g = 0; g < _knownGroups.Count; g++)
                if (MaySee(id, ownGroup, _knownGroups[g])) _seenGroups.Add(_knownGroups[g]);

            if (_players.Contains(id)) ViewFor(ownGroup, !replicateToAll || !_seenGroups.Contains(ownGroup), onlyOwnGroup).Clients.Add(id);
        }

        for (int v = 0; v < _viewCount; v++)
        {
            var view = _views[v];

            _groupEntries.Clear();
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                bool own = view.IsAlone && entry.Id == view.Clients[0];
                bool other = replicateToAll && (!onlyOwnGroup || entry.GroupId == view.OwnGroup) && view.Groups.Contains(entry.GroupId);
                if (own || other) _groupEntries.Add(entry);
            }

            _seenStates.Clear();
            for (int i = 0; i < _groupStates.Count; i++)
                if (view.Groups.Contains(_groupStates[i].Key)) _seenStates.Add(_groupStates[i]);

            if (!SameIds(view.Targets, view.Clients)) view.Targets = view.Clients.ToArray();
            AddMessage(view.Targets, _groupEntries, _seenStates, allowUnreliable);
        }
        return _messages;
    }

    // The view with the groups in _seenGroups: one that is there already, or a new one.
    View ViewFor(uint ownGroup, bool alone, bool onlyOwnGroup)
    {
        for (int v = 0; v < _viewCount && !alone; v++)
        {
            var view = _views[v];
            if (!view.IsAlone && (!onlyOwnGroup || view.OwnGroup == ownGroup) && SameGroups(view.Groups)) return view;
        }

        if (_viewCount == _views.Count) _views.Add(new View());
        var added = _views[_viewCount++];
        added.Groups.Clear();
        added.Groups.AddRange(_seenGroups);
        added.Clients.Clear();
        added.OwnGroup = ownGroup;
        added.IsAlone = alone;
        return added;
    }

    bool SameGroups(List<uint> groups)
    {
        if (groups.Count != _seenGroups.Count) return false;

        for (int i = 0; i < groups.Count; i++)
            if (groups[i] != _seenGroups[i]) return false;
        return true;
    }

    static bool SameIds(uint[] a, List<uint> b)
    {
        if (a.Length != b.Count) return false;

        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    // In doubt the answer is no.
    bool MaySee(uint clientId, uint ownGroup, uint groupId)
    {
        switch (GroupVisibility)
        {
            case OIDDAGroupVisibility.AllGroups: return true;
            case OIDDAGroupVisibility.OwnGroup: return groupId == ownGroup;
            case OIDDAGroupVisibility.AuthorizedGroups: break;
            default: return false;
        }

        var authorizer = OIDDAGroupAccess.Authorizer;
        if (authorizer == null)
        {
            if (!_warnedNoAuthorizer)
            {
                _warnedNoAuthorizer = true;
                Debug.LogWarning("[OIDDA Network] Group Visibility is Authorized Groups, but OIDDAGroupAccess.Authorizer is not set: no client gets the state of any group.");
            }
            return false;
        }

        if (_authorizerRetryAt.TryGetValue(clientId, out var retryAt) && _now < retryAt) return false;

        try
        {
            return authorizer(clientId, groupId);
        }
        catch (Exception e)
        {
            _authorizerGuard.Report(e);
            _authorizerRetryAt[clientId] = _now + AuthorizerRetry;
            return false;
        }
    }
}
