// Minimal stand-in for the networking API of FlaxEngine used by OIDDANetwork, with the signatures of 1.13. A test sets the mode, the state and the clients, and the messages go
// through the test seams of OIDDANetworkSync: nothing is sent. The driver of the TLS tests is the real one, over real sockets, and the test calls it in place of the engine.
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
    public enum NetworkEventType { Undefined, Connected, Disconnected, Timeout, Message }
    public struct NetworkConnection { public uint ConnectionId; }
    public class NetworkClient { public uint ClientId; public NetworkConnection Connection; public NetworkConnectionState State = NetworkConnectionState.Connected; }
    public struct NetworkRpcParams { public uint SenderId; public uint[] TargetIds; }
    [AttributeUsage(AttributeTargets.Method)] public class NetworkRpcAttribute : Attribute { public bool Server, Client; public NetworkChannelType Channel; }
    public static class NetworkReplicator { public static void AddObject(Object o) { } public static void RemoveObject(Object o) { } }
    public struct NetworkMessage
    {
        public byte[] Data; public uint BufferSize, Position, MessageId;
        public void WriteBytes(byte[] bytes, int length) { Array.Copy(bytes, 0, Data, (int)Position, length); Position += (uint)length; }
        public void ReadBytes(byte[] bytes, int length) { Array.Copy(Data, (int)Position, bytes, 0, length); Position += (uint)length; }
    }
    public struct NetworkEvent { public NetworkEventType EventType; public NetworkMessage Message; public NetworkConnection Sender; }
    public struct NetworkConfig { public Object NetworkDriver; public ushort ConnectionsLimit; public string Address; public ushort Port, MessageSize, MessagePoolSize; }
    public struct NetworkDriverStats { public float RTT; public uint TotalDataSent, TotalDataReceived; }
    public struct NetworkClientConnectionData { public NetworkClient Client; public int Result; public byte[] PayloadData; }
    public class NetworkPeer : Object { public INetworkDriver NetworkDriver; public int MessageSize = 1500; public NetworkMessage CreateMessage() => new() { Data = new byte[MessageSize], BufferSize = (uint)MessageSize }; }
    // True is a failure for Initialize, and a success for Listen and Connect.
    public interface INetworkDriver
    {
        string DriverName(); bool Initialize(NetworkPeer host, NetworkConfig config); void Dispose(); bool Listen(); bool Connect(); void Disconnect(); void Disconnect(NetworkConnection connection); bool PopEvent(out NetworkEvent eventPtr);
        void SendMessage(NetworkChannelType channelType, NetworkMessage message); void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection target); void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection[] targets);
        NetworkDriverStats GetStats(); NetworkDriverStats GetStats(NetworkConnection target);
    }
    // Only its type: nothing in the tests uses it.
    public class ENetDriver : Object, INetworkDriver
    {
        static Exception No => new NotSupportedException();
        public string DriverName() => "ENet"; public bool Initialize(NetworkPeer host, NetworkConfig config) => throw No; public void Dispose() { } public bool Listen() => throw No; public bool Connect() => throw No; public void Disconnect() { } public void Disconnect(NetworkConnection connection) { }
        public bool PopEvent(out NetworkEvent eventPtr) => throw No; public void SendMessage(NetworkChannelType channelType, NetworkMessage message) => throw No; public void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection target) => throw No;
        public void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection[] targets) => throw No; public NetworkDriverStats GetStats() => default; public NetworkDriverStats GetStats(NetworkConnection target) => default;
    }
    public static class NetworkManager
    {
        public static NetworkPeer Peer;
        public static NetworkClient GetClient(uint id) => Array.Find(Clients, c => c.ClientId == id);
        public delegate void ClientConnectingDelegate(ref NetworkClientConnectionData data);
        public static event ClientConnectingDelegate ClientConnecting;
        public static int Connecting(NetworkClient client) { var data = new NetworkClientConnectionData { Client = client }; ClientConnecting?.Invoke(ref data); return data.Result; }
        public const uint ServerClientId = 0;
        public static NetworkManagerMode Mode; public static NetworkConnectionState State; public static uint LocalClientId;
        public static NetworkClient[] Clients = Array.Empty<NetworkClient>();
        public static bool IsOffline => State is NetworkConnectionState.Offline or NetworkConnectionState.Disconnected;
        public static event Action<NetworkClient> ClientConnected, ClientDisconnected;
        public static event Action StateChanged;
        public static void Stop() => Set(Mode, NetworkConnectionState.Offline);
        public static void Set(NetworkManagerMode mode, NetworkConnectionState state) { Mode = mode; State = state; StateChanged?.Invoke(); }
    }
}
