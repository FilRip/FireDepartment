using System.Text;

namespace OpenFD.Multiplayer;

/// <summary>Écriture et lecture des messages (un message = son type puis ses champs).</summary>
public static class NetMessage
{
    public static byte[] Build(MessageType type, Action<BinaryWriter>? body = null)
    {
        using MemoryStream ms = new();
        using (BinaryWriter w = new(ms, Encoding.UTF8, true))
        {
            w.Write((byte)type);
            body?.Invoke(w);
        }
        return ms.ToArray();
    }

    public static BinaryReader Reader(byte[] payload, out MessageType type)
    {
        BinaryReader r = new(new MemoryStream(payload), Encoding.UTF8);
        type = (MessageType)r.ReadByte();
        return r;
    }
}
