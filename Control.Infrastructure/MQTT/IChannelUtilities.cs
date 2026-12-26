using System.Threading.Channels;

namespace Control.Infrastructure.MQTT;

public static class IChannelUtilities
{
    public static int Count<T>(this ChannelReader<T> reader) => 
        reader is { CanCount: true } ? reader.Count : -1;
}