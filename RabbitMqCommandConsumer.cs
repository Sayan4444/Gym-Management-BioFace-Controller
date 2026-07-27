using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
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
        readonly RabbitMqConnection rabbit;
        readonly HashSet<string> allowedResultQueues;
        readonly int maxRetries;
        readonly ManualResetEvent stopSignal;

        public RabbitMqCommandConsumer(
            Commands commands,
            RabbitMqConnection rabbit,
            HashSet<string> allowedResultQueues,
            int maxRetries,
            ManualResetEvent stopSignal)
        {
            this.commands = commands;
            this.rabbit = rabbit;
            this.allowedResultQueues = allowedResultQueues;
            this.maxRetries = maxRetries;
            this.stopSignal = stopSignal;
        }

        public string Queue
        {
            get { return rabbit.CommandQueue; }
        }

        public string Endpoint
        {
            get { return rabbit.Endpoint; }
        }

        public string ResultQueue
        {
            get { return rabbit.CommandResultQueue; }
        }

        string DeadLetterQueue
        {
            get { return rabbit.CommandQueue + ".dead"; }
        }

        public void Start()
        {
            Thread thread = new Thread(RabbitConsumerLoop);
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        void RabbitConsumerLoop()
        {
            string deviceConnectionError;
            if (commands.TryConnect(out deviceConnectionError))
            {
                Console.WriteLine("BioFace device is connected.");
            }
            else
            {
                Console.Error.WriteLine("BioFace device is not connected: " + deviceConnectionError);
            }

            while (!stopSignal.WaitOne(0))
            {
                try
                {
                    using (IModel channel = rabbit.CreateChannel())
                    using (IModel publishChannel = rabbit.CreateChannel())
                    using (BlockingCollection<BasicDeliverEventArgs> deliveries = new BlockingCollection<BasicDeliverEventArgs>())
                    {
                        channel.QueueDeclare(rabbit.CommandQueue, true, false, false, null);
                        channel.QueueDeclare(DeadLetterQueue, true, false, false, null);
                        foreach (string resultQueue in allowedResultQueues)
                        {
                            publishChannel.QueueDeclare(resultQueue, true, false, false, null);
                        }
                        channel.BasicQos(0, 1, false);
                        publishChannel.ConfirmSelect();

                        EventingBasicConsumer consumer = new EventingBasicConsumer(channel);
                        consumer.Received += delegate(object sender, BasicDeliverEventArgs args)
                        {
                            // Return from RabbitMQ's dispatch callback immediately.
                            // Waiting for publisher confirms from inside this callback
                            // can block connection dispatch in older client runtimes.
                            try
                            {
                                deliveries.Add(args);
                            }
                            catch (InvalidOperationException)
                            {
                                // The consumer loop is shutting down.
                            }
                        };

                        channel.BasicConsume(rabbit.CommandQueue, false, consumer);

                        while (rabbit.IsOpen && channel.IsOpen && publishChannel.IsOpen && !stopSignal.WaitOne(0))
                        {
                            BasicDeliverEventArgs args;
                            if (!deliveries.TryTake(out args, 1000)) continue;

                            try
                            {
                                HandleDelivery(channel, publishChannel, args);
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("RabbitMQ command settlement failed: " + ex.Message);
                                try
                                {
                                    channel.BasicNack(args.DeliveryTag, false, true);
                                }
                                catch (Exception nackException)
                                {
                                    Console.WriteLine("RabbitMQ command requeue failed: " + nackException.Message);
                                }
                                // Recreate both channels after a settlement failure.
                                // This also rate-limits a persistently failing message
                                // via the outer loop's reconnect delay.
                                throw;
                            }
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

        void HandleDelivery(IModel consumerChannel, IModel publishChannel, BasicDeliverEventArgs args)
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
                DeadLetterMessage(consumerChannel, publishChannel, args, result);
                LogResult("RabbitMQ command dead-lettered:", result);
                return;
            }

            string resultQueue;
            try
            {
                resultQueue = ResolveResultQueue(args.BasicProperties);
            }
            catch (Exception ex)
            {
                string result = "{\"ok\":false,\"error\":\"invalid_reply_to\",\"message\":" + JsonString(ex.Message) + "}";
                DeadLetterMessage(consumerChannel, publishChannel, args, result);
                LogResult("RabbitMQ command with invalid ReplyTo dead-lettered:", result);
                return;
            }

            string commandResult;
            try
            {
                commandResult = commands.Execute(command);
            }
            catch (Exception ex)
            {
                if (command != null && string.Equals(command.Command, "get_device_snapshot", StringComparison.OrdinalIgnoreCase))
                {
                    commandResult = "{\"ok\":false,\"command\":\"get_device_snapshot\"" +
                                    ",\"requestId\":" + JsonString(command.RequestId) +
                                    ",\"deviceKey\":" + JsonString(command.DeviceKey) +
                                    ",\"error\":\"snapshot_exception\"" +
                                    ",\"sdk_code\":-1" +
                                    ",\"sdk_message\":" + JsonString(ex.Message) + "}";
                }
                else
                {
                    commandResult = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}";
                }
            }

            if (string.Equals(command.Command, "get_device_snapshot", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    PublishSnapshotResult(publishChannel, command, args.BasicProperties, resultQueue, commandResult);
                    LogResult("RabbitMQ snapshot result published:", commandResult);
                }
                catch (Exception publishException)
                {
                    // A dashboard refresh is deliberately read once. Requeuing
                    // after the SDK calls would hit the physical terminal a
                    // second time; the backend will time the request out instead.
                    Console.WriteLine("RabbitMQ snapshot result could not be published: " + publishException.Message);
                }
                consumerChannel.BasicAck(args.DeliveryTag, false);
                return;
            }

            if (CommandSucceeded(commandResult))
            {
                PublishEnrollmentResult(publishChannel, command, args.BasicProperties, resultQueue, commandResult);
                consumerChannel.BasicAck(args.DeliveryTag, false);
                LogResult("RabbitMQ command acked:", commandResult);
            }
            else
            {
                RetryOrDeadLetter(consumerChannel, publishChannel, args, commandResult);
            }
        }

        string ResolveResultQueue(IBasicProperties properties)
        {
            string replyTo = properties == null ? null : properties.ReplyTo;
            if (string.IsNullOrWhiteSpace(replyTo))
            {
                return rabbit.CommandResultQueue;
            }

            string normalized = replyTo.Trim();
            if (!allowedResultQueues.Contains(normalized))
            {
                throw new InvalidOperationException("ReplyTo queue is not allowed: " + normalized);
            }
            return normalized;
        }

        void PublishSnapshotResult(
            IModel channel,
            DeviceCommand command,
            IBasicProperties requestProperties,
            string resultQueue,
            string result)
        {
            IBasicProperties properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = "application/json";
            properties.MessageId = "device_snapshot:" + command.RequestId;
            properties.CorrelationId = CorrelationIdOrDefault(requestProperties, command.RequestId);
            PublishConfirmed(channel, resultQueue, properties, Encoding.UTF8.GetBytes(result));
        }

        void RetryOrDeadLetter(IModel consumerChannel, IModel publishChannel, BasicDeliverEventArgs args, string result)
        {
            int retryCount = GetRetryCount(args.BasicProperties) + 1;
            if (retryCount <= maxRetries)
            {
                IBasicProperties properties = CreateRetryProperties(publishChannel, args.BasicProperties, retryCount);
                PublishConfirmed(publishChannel, rabbit.CommandQueue, properties, args.Body);
                consumerChannel.BasicAck(args.DeliveryTag, false);
                LogResult("RabbitMQ command requeued (" + retryCount + "/" + maxRetries + "):", result);
                return;
            }

            DeadLetterMessage(consumerChannel, publishChannel, args, result);
            LogResult("RabbitMQ command dead-lettered after " + maxRetries + " retries:", result);
        }

        void DeadLetterMessage(IModel consumerChannel, IModel publishChannel, BasicDeliverEventArgs args, string error)
        {
            IBasicProperties properties = CreateRetryProperties(publishChannel, args.BasicProperties, GetRetryCount(args.BasicProperties));
            properties.Headers["x-dead-letter-reason"] = error;
            properties.Headers["x-original-queue"] = rabbit.CommandQueue;
            PublishConfirmed(publishChannel, DeadLetterQueue, properties, args.Body);
            consumerChannel.BasicAck(args.DeliveryTag, false);
        }

        static void PublishConfirmed(IModel channel, string queue, IBasicProperties properties, byte[] body)
        {
            channel.BasicPublish("", queue, true, properties, body);
            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
        }

        void PublishEnrollmentResult(
            IModel channel,
            DeviceCommand command,
            IBasicProperties requestProperties,
            string resultQueue,
            string result)
        {
            if (command == null ||
                !string.Equals(command.Command, "create_user", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(command.ApplicationUserId))
            {
                return;
            }

            IBasicProperties properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = "application/json";
            properties.MessageId = "create_user:" + command.ApplicationUserId;
            string correlationId = CorrelationIdOrDefault(requestProperties, null);
            if (!string.IsNullOrEmpty(correlationId))
            {
                properties.CorrelationId = correlationId;
            }
            PublishConfirmed(channel, resultQueue, properties, Encoding.UTF8.GetBytes(result));
        }

        static string CorrelationIdOrDefault(IBasicProperties properties, string defaultValue)
        {
            if (properties != null && !string.IsNullOrWhiteSpace(properties.CorrelationId))
            {
                return properties.CorrelationId.Trim();
            }
            return defaultValue;
        }

        static IBasicProperties CreateRetryProperties(IModel channel, IBasicProperties source, int retryCount)
        {
            IBasicProperties properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            // RabbitMQ.Client 5.2 marks a property as present even when null is
            // assigned. Serializing that property then throws, so only copy
            // values that are actually present.
            if (source != null)
            {
                if (!string.IsNullOrEmpty(source.ContentType)) properties.ContentType = source.ContentType;
                if (!string.IsNullOrEmpty(source.CorrelationId)) properties.CorrelationId = source.CorrelationId;
                if (!string.IsNullOrEmpty(source.ReplyTo)) properties.ReplyTo = source.ReplyTo;
            }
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
        public string ResultQueue;
    }

    [DataContract]
    class CommandExecutionResult
    {
        [DataMember(Name = "ok")]
        public bool Ok;
    }

}
