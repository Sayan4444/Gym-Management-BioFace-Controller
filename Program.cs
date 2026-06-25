using MantraBioTimeDLL;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace BioFacePoc
{
    class Program
    {
        static readonly int DeviceType = AppConfig.DeviceType;
        static readonly string AttendanceIP = AppConfig.AttendanceIP;
        static readonly string AttendancePort = AppConfig.AttendancePort;
        static readonly int CommandWorkerPort = AppConfig.CommandWorkerPort;

        static readonly RabbitSettings Rabbit = ParseRabbitConnectionString(AppConfig.RabbitConnectionString);

        static readonly ManualResetEvent StopSignal = new ManualResetEvent(false);

        static bool AttendanceListenerStarted;
        static bool PushHandlersRegistered;

        static int Main()
        {
            Console.CancelKeyPress += OnCancelKeyPress;

            StartAttendanceListener();
            StartRabbitConsumer();

            Console.WriteLine("BioFace service is ready.");
            Console.WriteLine("Attendance listener: " + AttendanceIP + ":" + AttendancePort);
            Console.WriteLine("RabbitMQ queue: " + Rabbit.Queue + " on " + FormatRabbitEndpoint(Rabbit.ConnectionUri));
            Console.WriteLine("Press Ctrl+C to stop.");

            StopSignal.WaitOne();
            StopAttendanceListener();
            return 0;
        }

        static void StartAttendanceListener()
        {
            if (!PushHandlersRegistered)
            {
                MantraBioTimePush.sayHello += OnDeviceHello;
                MantraBioTimePush.OnLogData += OnAttendanceLog;
                PushHandlersRegistered = true;
            }

            bool started = MantraBioTimePush.ListenerToDevice(DeviceType, AttendanceIP, AttendancePort);
            AttendanceListenerStarted = started;
            Console.WriteLine(started
                ? "Attendance listener started on " + AttendanceIP + ":" + AttendancePort
                : "Attendance listener failed to start on " + AttendanceIP + ":" + AttendancePort);
        }

        static void StopAttendanceListener()
        {
            if (!AttendanceListenerStarted) return;
            AttendanceListenerStarted = MantraBioTimePush.ListenerToDevice(DeviceType, AttendanceIP, AttendancePort);
        }

        static void StartRabbitConsumer()
        {
            Thread thread = new Thread(RabbitConsumerLoop);
            thread.IsBackground = true;
            thread.Start();
        }

        static void RabbitConsumerLoop()
        {
            while (!StopSignal.WaitOne(0))
            {
                try
                {
                    ConnectionFactory factory = new ConnectionFactory();
                    factory.Uri = Rabbit.ConnectionUri;
                    factory.AutomaticRecoveryEnabled = true;

                    using (IConnection connection = factory.CreateConnection())
                    using (IModel channel = connection.CreateModel())
                    {
                        channel.QueueDeclare(Rabbit.Queue, true, false, false, null);
                        channel.BasicQos(0, 1, false);

                        EventingBasicConsumer consumer = new EventingBasicConsumer(channel);
                        consumer.Received += delegate(object sender, BasicDeliverEventArgs args)
                        {
                            string result;
                            try
                            {
                                string body = Encoding.UTF8.GetString(args.Body);
                                DeviceCommand command = ParseJson<DeviceCommand>(body);
                                result = ExecuteDeviceCommand(command);
                                channel.BasicAck(args.DeliveryTag, false);
                            }
                            catch (Exception ex)
                            {
                                result = "{\"ok\":false,\"error\":" + JsonString(ex.Message) + "}";
                                channel.BasicNack(args.DeliveryTag, false, false);
                            }

                            Console.WriteLine("RabbitMQ command result: " + result);
                        };

                        channel.BasicConsume(Rabbit.Queue, false, consumer);
                        Console.WriteLine("RabbitMQ consumer connected.");

                        while (connection.IsOpen && !StopSignal.WaitOne(1000))
                        {
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("RabbitMQ consumer waiting: " + ex.Message);
                    StopSignal.WaitOne(5000);
                }
            }
        }

        static string ExecuteDeviceCommand(DeviceCommand command)
        {
            if (command == null || string.IsNullOrEmpty(command.Command))
            {
                return "{\"ok\":false,\"error\":\"missing_command\"}";
            }

            try
            {
                string commandJson = CommandJson(command);
                string encodedCommand = Convert.ToBase64String(Encoding.UTF8.GetBytes(commandJson));

                using (TcpClient client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, CommandWorkerPort);
                    NetworkStream stream = client.GetStream();
                    byte[] request = Encoding.ASCII.GetBytes(encodedCommand + "\n");
                    stream.Write(request, 0, request.Length);

                    StreamReader reader = new StreamReader(stream, Encoding.UTF8);
                    string response = reader.ReadLine();
                    return string.IsNullOrEmpty(response)
                        ? "{\"ok\":false,\"command\":" + JsonString(command.Command) + ",\"error\":\"empty_worker_response\"}"
                        : response;
                }
            }
            catch (Exception ex)
            {
                return "{\"ok\":false,\"command\":" + JsonString(command.Command) +
                       ",\"error\":\"command_worker_unavailable\"" +
                       ",\"message\":" + JsonString(ex.Message) + "}";
            }
        }

        static string CommandJson(DeviceCommand command)
        {
            return "{\"command\":" + JsonString(command.Command) +
                   ",\"userId\":" + JsonString(command.UserId) +
                   ",\"name\":" + JsonString(command.Name) +
                   ",\"password\":" + JsonString(command.Password) +
                   ",\"card\":" + JsonString(command.Card) +
                   ",\"privilege\":" + command.Privilege +
                   ",\"enabled\":" + Bool(command.Enabled) + "}";
        }

        static bool OnAttendanceLog(string machineNo, int deviceType, string userId, string verifyType, string verifyMode, string attendanceTime, string serialNo)
        {
            Console.WriteLine("Attendance received: UserId=" + userId + ", Time=" + attendanceTime + ", SerialNo=" + serialNo);
            return true;
        }

        static void OnDeviceHello(string deviceId)
        {
            Console.WriteLine("Device hello received. DeviceId: " + deviceId);
        }

        static void OnCancelKeyPress(object sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            StopSignal.Set();
        }

        static RabbitSettings ParseRabbitConnectionString(string connectionString)
        {
            Uri uri = new Uri(connectionString);
            string queue = GetQueryValue(uri.Query, "queue");
            if (string.IsNullOrEmpty(queue))
            {
                throw new InvalidOperationException("RabbitMQ connection string must include queue=<queue-name>.");
            }

            RabbitSettings settings = new RabbitSettings();
            settings.ConnectionUri = new Uri(uri.GetLeftPart(UriPartial.Path));
            settings.Queue = queue;
            return settings;
        }

        static string GetQueryValue(string query, string name)
        {
            if (string.IsNullOrEmpty(query)) return null;
            if (query[0] == '?') query = query.Substring(1);

            string[] pairs = query.Split('&');
            foreach (string pair in pairs)
            {
                int equals = pair.IndexOf('=');
                string key = equals >= 0 ? pair.Substring(0, equals) : pair;
                if (!Uri.UnescapeDataString(key.Replace("+", " ")).Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string value = equals >= 0 ? pair.Substring(equals + 1) : "";
                return Uri.UnescapeDataString(value.Replace("+", " "));
            }

            return null;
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

        static string Bool(bool value)
        {
            return value ? "true" : "false";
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

    [DataContract]
    class DeviceCommand
    {
        [DataMember(Name = "command")]
        public string Command;

        [DataMember(Name = "userId")]
        public string UserId;

        [DataMember(Name = "name")]
        public string Name;

        [DataMember(Name = "password")]
        public string Password;

        [DataMember(Name = "card")]
        public string Card;

        [DataMember(Name = "privilege")]
        public int Privilege;

        [DataMember(Name = "enabled")]
        public bool Enabled = true;
    }
}
