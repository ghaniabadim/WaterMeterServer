using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Channels;
using WaterMeterServer.Domain.Entities;
using WaterMeterServer.Domain.Interfaces;

namespace WaterMeterServer.Infrastructure.Logging
{
    public class LogQueue : ICommunicationLogQueue
    {
        private const int Capacity = 10_000;
        private readonly Channel<CommunicationLog> _channel = Channel.CreateBounded<CommunicationLog>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleWriter = false,
                SingleReader = true
            });
        public ChannelWriter<CommunicationLog> Writer => _channel.Writer;
        public ChannelReader<CommunicationLog> Reader => _channel.Reader;

        public ValueTask WriteAsync(CommunicationLog log, CancellationToken cancellationToken = default)
            => _channel.Writer.WriteAsync(log, cancellationToken);
    }

}
