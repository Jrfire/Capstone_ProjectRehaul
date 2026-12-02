using System;
using System.Collections;
using System.Collections.Generic;
using Mirror;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// Direct-UDP loopback (no Unity Relay allocation): checks connect, chunked large reliable messages, unreliable
// messages and disconnects of RelayTransport itself without Unity Services.
public sealed class RelayTransportTests
{
    private const ushort TestPort = 47811;

    private RelayTransport server;
    private RelayTransport client;

    [SetUp]
    public void SetUp()
    {
        server = new GameObject("Relay Server").AddComponent<RelayTransport>();
        client = new GameObject("Relay Client").AddComponent<RelayTransport>();
        server.Port = TestPort;
        client.Port = TestPort;
    }

    [TearDown]
    public void TearDown()
    {
        client.Shutdown();
        server.Shutdown();
        UnityEngine.Object.Destroy(client.gameObject);
        UnityEngine.Object.Destroy(server.gameObject);
    }

    private void Pump()
    {
        server.ServerEarlyUpdate();
        client.ClientEarlyUpdate();
        server.ServerLateUpdate();
        client.ClientLateUpdate();
    }

    private IEnumerator PumpUntil(Func<bool> condition, float seconds, string message)
    {
        float end = Time.realtimeSinceStartup + seconds;
        while (!condition())
        {
            if (Time.realtimeSinceStartup > end)
                Assert.Fail(message);
            Pump();
            yield return null;
        }
    }

    private static byte[] Pattern(int length, int seed)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
            data[i] = (byte)((i * 31 + seed) & 0xFF);
        return data;
    }

    [UnityTest]
    public IEnumerator DirectLoopbackDeliversLargeReliableAndUnreliableMessages()
    {
        int serverConnection = -1;
        var serverReceived = new List<(byte[] data, int channel)>();
        var clientReceived = new List<(byte[] data, int channel)>();
        bool serverSawDisconnect = false;

        server.OnServerConnectedWithAddress = (id, address) => serverConnection = id;
        server.OnServerDataReceived = (id, segment, channel) => serverReceived.Add((segment.ToArray(), channel));
        server.OnServerDisconnected = id => serverSawDisconnect = true;
        server.OnServerError = (id, error, reason) => { };
        client.OnClientConnected = () => { };
        client.OnClientDataReceived = (segment, channel) => clientReceived.Add((segment.ToArray(), channel));
        client.OnClientDisconnected = () => { };
        client.OnClientError = (error, reason) => { };

        server.ServerStart();
        Assert.That(server.ServerActive(), Is.True);
        client.ClientConnect("localhost");
        yield return PumpUntil(() => client.ClientConnected() && serverConnection > 0, 10f, "The client connects over loopback.");

        byte[] large = Pattern(200 * 1024, 7);
        byte[] small = Pattern(300, 3);
        byte[] unreliable = Pattern(900, 11);
        client.ClientSend(new ArraySegment<byte>(large), Channels.Reliable);
        client.ClientSend(new ArraySegment<byte>(small), Channels.Reliable);
        server.ServerSend(serverConnection, new ArraySegment<byte>(large), Channels.Reliable);
        yield return PumpUntil(() => serverReceived.Count >= 2 && clientReceived.Count >= 1, 15f, "Reliable messages arrive.");

        Assert.That(serverReceived[0].data, Is.EqualTo(large), "Chunked reliable messages reassemble intact.");
        Assert.That(serverReceived[1].data, Is.EqualTo(small), "Reliable messages keep their order.");
        Assert.That(serverReceived[0].channel, Is.EqualTo(Channels.Reliable));
        Assert.That(clientReceived[0].data, Is.EqualTo(large));

        // Unreliable delivery is best effort; loopback should deliver at least one of several sends.
        int before = serverReceived.Count;
        for (int i = 0; i < 5; i++)
            client.ClientSend(new ArraySegment<byte>(unreliable), Channels.Unreliable);
        yield return PumpUntil(() => serverReceived.Count > before, 5f, "Unreliable messages arrive.");
        Assert.That(serverReceived[before].data, Is.EqualTo(unreliable));
        Assert.That(serverReceived[before].channel, Is.EqualTo(Channels.Unreliable));

        client.ClientDisconnect();
        Assert.That(client.ClientConnected(), Is.False);
        yield return PumpUntil(() => serverSawDisconnect, 10f, "The server notices the client leaving.");
        server.ServerStop();
        Assert.That(server.ServerActive(), Is.False);
    }
}
