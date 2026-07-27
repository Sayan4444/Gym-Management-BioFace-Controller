using RabbitMQ.Client;
using System;

namespace BioFacePoc
{
    // Owns the single TCP connection used by both AMQP directions. Consumers
    // and publishers use separate channels because IModel is not thread-safe.
    class RabbitMqConnection : IDisposable
    {
        readonly RabbitSettings settings;
        readonly object connectionLock = new object();
        IConnection connection;

        public RabbitMqConnection(RabbitSettings settings)
        {
            this.settings = settings;
        }

        public string CommandQueue
        {
            get { return settings.Queue; }
        }

        public string CommandResultQueue
        {
            get { return settings.ResultQueue; }
        }

        public string Endpoint
        {
            get
            {
                Uri uri = settings.ConnectionUri;
                return uri.Port > 0 ? uri.Host + ":" + uri.Port : uri.Host;
            }
        }

        public bool IsOpen
        {
            get
            {
                lock (connectionLock)
                {
                    return connection != null && connection.IsOpen;
                }
            }
        }

        public IModel CreateChannel()
        {
            lock (connectionLock)
            {
                EnsureConnection();
                return connection.CreateModel();
            }
        }

        public void Open()
        {
            lock (connectionLock)
            {
                EnsureConnection();
            }
        }

        void EnsureConnection()
        {
            if (connection != null && connection.IsOpen) return;
            if (connection != null)
            {
                connection.Dispose();
                connection = null;
            }

            ConnectionFactory factory = new ConnectionFactory();
            factory.Uri = settings.ConnectionUri;
            factory.AutomaticRecoveryEnabled = true;
            factory.TopologyRecoveryEnabled = true;
            if (settings.ConnectionUri.Scheme.Equals("amqps", StringComparison.OrdinalIgnoreCase))
            {
                factory.Ssl.Version = System.Security.Authentication.SslProtocols.Tls12;
            }
            connection = factory.CreateConnection();
        }

        public void Dispose()
        {
            lock (connectionLock)
            {
                if (connection != null)
                {
                    connection.Dispose();
                    connection = null;
                }
            }
        }
    }
}
