using System;

namespace OIDDA.Network;

/// <summary> Decides the groups of <see cref="OIDDAGroupVisibility.AuthorizedGroups"/>. </summary>
public static class OIDDAGroupAccess
{
    /// <summary>
    /// Server side: true if a client (first argument) may see a group (second one). Asked on the game thread, for every client and group at every state update, so it must
    /// answer at once; a change takes effect with the next message. An exception is a no.
    /// </summary>
    public static Func<uint, uint, bool> Authorizer { get; set; }
}
