using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace BioFacePoc
{
    class RabbitMqCommandConsumer
    {
        readonly Commands commands;
        readonly RabbitSettings rabbit;
        readonly int maxRetries;
        readonly ManualResetEvent stopSignal;

        public RabbitMqCommandConsumer(Commands commands, RabbitSettings rabbit, int maxRetries, ManualResetEvent stopSignal)
        {
            this.commands = commands;
            this.rabbit = rabbit;
            this.maxRetries = maxRetries;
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

        string DeadLetterQueue
        {
            get { return rabbit.Queue + ".dead"; }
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
                        channel.QueueDeclare(DeadLetterQueue, true, false, false, null);
                        channel.BasicQos(0, 1, false);

                        EventingBasicConsumer consumer = new EventingBasicConsumer(channel);
                        consumer.Received += delegate(object sender, BasicDeliverEventArgs args)
                        {
                            DeviceCommand command;
                            try
                            {
                                string body = Encoding.UTF8.GetString(args.Body);
                                command = ParseJson<DeviceCommand>(body);
                            }
                            catch (Exception ex)
                            {
                                string result = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}";
                                DeadLetterMessage(channel, args, result);
                                LogResult("RabbitMQ command dead-lettered:", result);
                                return;
                            }

                            string commandResult;
                            try
                            {
                                commandResult = commands.Execute(command);
                            }
                            catch (Exception ex)
                            {
                                commandResult = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}";
                            }

                            if (CommandSucceeded(commandResult))
                            {
                                channel.BasicAck(args.DeliveryTag, false);
                                LogResult("RabbitMQ command acked:", commandResult);
                            }
                            else
                            {
                                RetryOrDeadLetter(channel, args, commandResult);
                            }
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

        void RetryOrDeadLetter(IModel channel, BasicDeliverEventArgs args, string result)
        {
            int retryCount = GetRetryCount(args.BasicProperties) + 1;
            if (retryCount <= maxRetries)
            {
                IBasicProperties properties = CreateRetryProperties(channel, args.BasicProperties, retryCount);
                channel.BasicPublish("", rabbit.Queue, properties, args.Body);
                channel.BasicAck(args.DeliveryTag, false);
                LogResult("RabbitMQ command requeued (" + retryCount + "/" + maxRetries + "):", result);
                return;
            }

            DeadLetterMessage(channel, args, result);
            LogResult("RabbitMQ command dead-lettered after " + maxRetries + " retries:", result);
        }

        void DeadLetterMessage(IModel channel, BasicDeliverEventArgs args, string error)
        {
            IBasicProperties properties = CreateRetryProperties(channel, args.BasicProperties, GetRetryCount(args.BasicProperties));
            properties.Headers["x-dead-letter-reason"] = error;
            properties.Headers["x-original-queue"] = rabbit.Queue;
            channel.BasicPublish("", DeadLetterQueue, properties, args.Body);
            channel.BasicAck(args.DeliveryTag, false);
        }

        static IBasicProperties CreateRetryProperties(IModel channel, IBasicProperties source, int retryCount)
        {
            IBasicProperties properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = source != null ? source.ContentType : null;
            properties.CorrelationId = source != null ? source.CorrelationId : null;
            properties.ReplyTo = source != null ? source.ReplyTo : null;
            properties.Headers = CopyHeaders(source);
            properties.Headers["x-retry-count"] = retryCount;
            return properties;
        }

        static Dictionary<string, object> CopyHeaders(IBasicProperties source)
        {
            Dictionary<string, object> headers = new Dictionary<string, object>();
            if (source == null || source.Headers == null)
            {
                return headers;
            }

            foreach (KeyValuePair<string, object> header in source.Headers)
            {
                if (header.Key == "x-retry-count") continue;
                headers[header.Key] = header.Value;
            }

            return headers;
        }

        static int GetRetryCount(IBasicProperties properties)
        {
            if (properties == null || properties.Headers == null || !properties.Headers.ContainsKey("x-retry-count"))
            {
                return 0;
            }

            object value = properties.Headers["x-retry-count"];
            if (value is int) return (int)value;
            if (value is long) return (int)(long)value;
            if (value is byte) return (byte)value;
            if (value is byte[])
            {
                int parsed;
                if (int.TryParse(Encoding.UTF8.GetString((byte[])value), out parsed))
                {
                    return parsed;
                }
            }

            return 0;
        }

        static T ParseJson<T>(string json)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
            {
                return (T)serializer.ReadObject(stream);
            }
        }

        static bool CommandSucceeded(string result)
        {
            try
            {
                CommandExecutionResult parsed = ParseJson<CommandExecutionResult>(result);
                return parsed != null && parsed.Ok;
            }
            catch
            {
                return false;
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

        static void LogResult(string prefix, string jsonResult)
        {
            Console.WriteLine(prefix);
            Console.WriteLine(PrettyPrintJson(jsonResult));
            Console.WriteLine("\n============================================================\n");
        }

        static string PrettyPrintJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            var sb = new StringBuilder();
            int indent = 0;
            bool inQuotes = false;
            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (inQuotes)
                {
                    sb.Append(ch);
                    if (ch == '\\' && i + 1 < json.Length)
                    {
                        sb.Append(json[++i]);
                    }
                    else if (ch == '"')
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    switch (ch)
                    {
                        case '"':
                            inQuotes = true;
                            sb.Append(ch);
                            break;
                        case '{':
                        case '[':
                            sb.Append(ch);
                            sb.AppendLine();
                            sb.Append(new string(' ', ++indent * 4));
                            break;
                        case '}':
                        case ']':
                            sb.AppendLine();
                            sb.Append(new string(' ', --indent * 4));
                            sb.Append(ch);
                            break;
                        case ',':
                            sb.Append(ch);
                            sb.AppendLine();
                            sb.Append(new string(' ', indent * 4));
                            break;
                        case ':':
                            sb.Append(ch);
                            sb.Append(" ");
                            break;
                        default:
                            if (!char.IsWhiteSpace(ch)) sb.Append(ch);
                            break;
                    }
                }
            }
            return sb.ToString();
        }
    }

    class RabbitSettings
    {
        public Uri ConnectionUri;
        public string Queue;
    }

    [DataContract]
    class CommandExecutionResult
    {
        [DataMember(Name = "ok")]
        public bool Ok;
    }

}
