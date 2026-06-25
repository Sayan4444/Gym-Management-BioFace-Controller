using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace BioFacePoc
{
    class RabbitMqCommandConsumer
    {
        readonly Commands commands;
        readonly RabbitSettings rabbit;
        readonly ManualResetEvent stopSignal;

        public RabbitMqCommandConsumer(Commands commands, RabbitSettings rabbit, ManualResetEvent stopSignal)
        {
            this.commands = commands;
            this.rabbit = rabbit;
            this.stopSignal = stopSignal;
        }

        public string Queue
        {
            get { return rabbit.Queue; }
        }

        public string Endpoint
        {
            get { return FormatRabbitEndpoint(rabbit.ConnectionUri); }
        }

        public void Start()
        {
            Thread thread = new Thread(RabbitConsumerLoop);
            thread.IsBackground = true;
            thread.Start();
        }

        void RabbitConsumerLoop()
        {
            while (!stopSignal.WaitOne(0))
            {
                try
                {
                    ConnectionFactory factory = new ConnectionFactory();
                    factory.Uri = rabbit.ConnectionUri;
                    factory.AutomaticRecoveryEnabled = true;

                    using (IConnection connection = factory.CreateConnection())
                    using (IModel channel = connection.CreateModel())
                    {
                        channel.QueueDeclare(rabbit.Queue, true, false, false, null);
                        channel.BasicQos(0, 1, false);

                        EventingBasicConsumer consumer = new EventingBasicConsumer(channel);
                        consumer.Received += delegate(object sender, BasicDeliverEventArgs args)
                        {
                            string result;
                            try
                            {
                                string body = Encoding.UTF8.GetString(args.Body);
                                DeviceCommand command = ParseJson<DeviceCommand>(body);
                                result = commands.Execute(command);
                                channel.BasicAck(args.DeliveryTag, false);
                            }
                            catch (Exception ex)
                            {
                                result = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}";
                                channel.BasicNack(args.DeliveryTag, false, false);
                            }

                            Console.WriteLine("RabbitMQ command result: " + result);
                        };

                        channel.BasicConsume(rabbit.Queue, false, consumer);
                        Console.WriteLine("RabbitMQ consumer connected.");

                        while (connection.IsOpen && !stopSignal.WaitOne(1000))
                        {
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("RabbitMQ consumer waiting: " + ex.Message);
                    stopSignal.WaitOne(5000);
                }
            }
        }

        static string FormatRabbitEndpoint(Uri uri)
        {
            return uri.Port > 0 ? uri.Host + ":" + uri.Port : uri.Host;
        }

        static T ParseJson<T>(string json)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
            {
                return (T)serializer.ReadObject(stream);
            }
        }

        static string JsonString(string value)
        {
            if (value == null) return "null";
            return "\"" + JsonEscape(value) + "\"";
        }

        static string JsonEscape(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t");
        }
    }

    class RabbitSettings
    {
        public Uri ConnectionUri;
        public string Queue;
    }

}
