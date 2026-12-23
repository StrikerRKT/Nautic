using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Nautic.Dolphin.Gecko;

public abstract record GeckoMessage
{
    private GeckoMessage()
    {
    }

    public sealed record Hello(byte[] Payload) : GeckoMessage;

    public sealed record Launch(int Index) : GeckoMessage;

    public sealed record Debug(string Text) : GeckoMessage;

    public sealed record Ready(int GameCount) : GeckoMessage;

    public sealed record Unknown(byte Command, byte[] Payload) : GeckoMessage;

    public sealed record Malformed(byte Command, string Reason) : GeckoMessage;
}

public sealed class GeckoFrameReader
{
    public const byte CmdHello = 0x10;
    public const byte CmdLaunch = 0x13;
    public const byte CmdDebug = 0xDB;
    private const int HeaderBytes = 3;
    private const string ReadyPrefix = "READY:";

    private readonly List<byte> _buffer = [];

    public IReadOnlyList<GeckoMessage> Append(ReadOnlySpan<byte> data)
    {
        _buffer.AddRange(data);
        var messages = new List<GeckoMessage>();
        while (_buffer.Count >= HeaderBytes)
        {
            int length = (_buffer[1] << 8) | _buffer[2];
            if (_buffer.Count < HeaderBytes + length)
            {
                break;
            }

            byte command = _buffer[0];
            byte[] payload = _buffer.GetRange(HeaderBytes, length).ToArray();
            _buffer.RemoveRange(0, HeaderBytes + length);
            messages.Add(Decode(command, payload));
        }

        return messages;
    }

    public static GeckoMessage Decode(byte command, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        switch (command)
        {
            case CmdHello:
                return new GeckoMessage.Hello(payload);
            case CmdLaunch:
                return payload.Length >= 2
                    ? new GeckoMessage.Launch(BinaryPrimitives.ReadUInt16BigEndian(payload))
                    : new GeckoMessage.Malformed(command, $"LAUNCH payload has {payload.Length} bytes, needs 2.");
            case CmdDebug:
                string text = Encoding.UTF8.GetString(payload).TrimEnd('\0', '\r', '\n', ' ');
                if (text.StartsWith(ReadyPrefix, StringComparison.Ordinal))
                {
                    return int.TryParse(text.AsSpan(ReadyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                        ? new GeckoMessage.Ready(count)
                        : new GeckoMessage.Malformed(command, "READY without a valid count.");
                }

                return new GeckoMessage.Debug(text);
            default:
                return new GeckoMessage.Unknown(command, payload);
        }
    }
}
