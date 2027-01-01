// Minimal stand-in for the networking API of FlaxEngine used by OIDDANetwork. A test sets the mode, the state and the clients, and the messages go
// through the test seams of OIDDANetworkSync: nothing is sent.
using System;

namespace FlaxEngine
{
    [AttributeUsage(AttributeTargets.Class)] public class PluginLoadOrderAttribute : Attribute { public Type InitializeAfter; }
}

namespace FlaxEngine.Networking
{
    public enum NetworkManagerMode { Offline, Server, Client, Host }
    public enum NetworkConnectionState { Offline, Connecting, Connected, Disconnecting, Disconnected }
    public enum NetworkChannelType { None, Unreliable, UnreliableOrdered, Reliable, ReliableOrdered }
    public class NetworkClient { public uint ClientId; public NetworkConnectionState State = NetworkConnectionState.Connected; }
    public struct NetworkRpcParams { public uint SenderId; public uint[] TargetIds; }
    [AttributeUsage(AttributeTargets.Method)] public class NetworkRpcAttribute : Attribute { public bool Server, Client; public NetworkChannelType Channel; }
    public static class NetworkReplicator { public static void AddObject(Object o) { } public static void RemoveObject(Object o) { } }
    public static class NetworkManager
    {
        public const uint ServerClientId = 0;
        public static NetworkManagerMode Mode; public static NetworkConnectionState State; public static uint LocalClientId;
        public static NetworkClient[] Clients = Array.Empty<NetworkClient>();
        public static bool IsOffline => State is NetworkConnectionState.Offline or NetworkConnectionState.Disconnected;
        public static event Action<NetworkClient> ClientConnected, ClientDisconnected;
        public static event Action StateChanged;
        public static void Set(NetworkManagerMode mode, NetworkConnectionState state) { Mode = mode; State = state; StateChanged?.Invoke(); }
    }
}
