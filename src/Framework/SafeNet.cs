using System;
using Mirror;

namespace ItemPack;

/// <summary>
/// Registers the pack's network message handlers so a bug in one only logs. Mirror disconnects a connection whenever a
/// handler throws (exceptionsDisconnect), so an exception on a client kicked that player out of the match, and one on the
/// host kicked whoever sent the message: to the players that looks like the game crashing.
/// </summary>
internal static class SafeNet
{
    public static void Client<T>(Action<T> handler) where T : struct, NetworkMessage =>
        NetworkClient.ReplaceHandler<T>(msg =>
        {
            try
            {
                handler(msg);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Handling {typeof(T).Name} failed (ignored): {e}");
            }
        });

    public static void Server<T>(Action<NetworkConnectionToClient, T> handler) where T : struct, NetworkMessage =>
        NetworkServer.RegisterHandler<T>((conn, msg) =>
        {
            try
            {
                handler(conn, msg);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Handling {typeof(T).Name} from {conn} failed (ignored): {e}");
            }
        });
}
