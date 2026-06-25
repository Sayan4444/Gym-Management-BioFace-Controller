using MantraBioTimeDLL;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System;
using System.Collections.Generic;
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
        static readonly int WebPort = AppConfig.WebPort;
        static readonly int CommandWorkerPort = AppConfig.CommandWorkerPort;

        static readonly RabbitSettings Rabbit = ParseRabbitConnectionString(AppConfig.RabbitConnectionString);

        static readonly ManualResetEvent StopSignal = new ManualResetEvent(false);
        static readonly object StateLock = new object();
        static readonly List<AttendanceEvent> AttendanceEvents = new List<AttendanceEvent>();
        static readonly List<string> CommandResults = new List<string>();

        static TcpListener WebListener;
        static bool AttendanceListenerStarted;
        static bool PushHandlersRegistered;

        static int Main()
        {
            Console.CancelKeyPress += OnCancelKeyPress;

            StartAttendanceListener();
            StartWebServer();
            StartRabbitConsumer();

            Console.WriteLine("BioFace service is ready.");
            Console.WriteLine("HTTP server: http://0.0.0.0:" + WebPort + "/");
            Console.WriteLine("Attendance listener: " + AttendanceIP + ":" + AttendancePort);
            Console.WriteLine("RabbitMQ queue: " + Rabbit.Queue + " on " + FormatRabbitEndpoint(Rabbit.ConnectionUri));
            Console.WriteLine("Press Ctrl+C to stop.");

            StopSignal.WaitOne();
            StopAttendanceListener();
            StopWebServer();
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
            MantraBioTimePush.ListenerToDevice(DeviceType, AttendanceIP, AttendancePort);
            AttendanceListenerStarted = false;
        }

        static void StartWebServer()
        {
            WebListener = new TcpListener(IPAddress.Any, WebPort);
            WebListener.Start();

            Thread thread = new Thread(WebServerLoop);
            thread.IsBackground = true;
            thread.Start();
        }

        static void StopWebServer()
        {
            if (WebListener != null)
            {
                WebListener.Stop();
            }
        }

        static void WebServerLoop()
        {
            while (!StopSignal.WaitOne(0))
            {
                try
                {
                    TcpClient client = WebListener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate { HandleHttpClient(client); });
                }
                catch
                {
                    if (!StopSignal.WaitOne(0))
                    {
                        Thread.Sleep(500);
                    }
                }
            }
        }

        static void HandleHttpClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    HttpRequest request = ReadHttpRequest(stream);
                    HttpResponse response = HandleHttpRequest(request);
                    WriteHttpResponse(stream, response);
                }
                catch (Exception ex)
                {
                    try
                    {
                        NetworkStream stream = client.GetStream();
                        WriteHttpResponse(stream, JsonResponse(500, "{\"ok\":false,\"error\":\"" + JsonEscape(ex.Message) + "\"}"));
                    }
                    catch
                    {
                    }
                }
            }
        }

        static HttpResponse HandleHttpRequest(HttpRequest request)
        {
            if (request.Method == "GET" && request.Path == "/health")
            {
                return JsonResponse(200,
                    "{\"ok\":true" +
                    ",\"web_port\":" + WebPort +
                    ",\"attendance_listener\":" + JsonString(AttendanceIP + ":" + AttendancePort) +
                    ",\"attendance_started\":" + Bool(AttendanceListenerStarted) +
                    ",\"rabbit_queue\":" + JsonString(Rabbit.Queue) +
                    ",\"command_worker\":\"127.0.0.1:" + CommandWorkerPort + "\"}");
            }

            if (request.Method == "GET" && request.Path == "/attendance")
            {
                return JsonResponse(200, "{\"ok\":true,\"events\":" + AttendanceEventsJson() + "}");
            }

            if (request.Method == "GET" && request.Path == "/commands")
            {
                return JsonResponse(200, "{\"ok\":true,\"results\":" + CommandResultsJson() + "}");
            }

            if (request.Method == "POST" && request.Path == "/commands")
            {
                DeviceCommand command = ParseJson<DeviceCommand>(request.Body);
                string result = ExecuteDeviceCommand(command);
                AddCommandResult(result);
                return JsonResponse(200, result);
            }

            return JsonResponse(404, "{\"ok\":false,\"error\":\"not_found\"}");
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

                            AddCommandResult(result);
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
            AttendanceEvent attendanceEvent = new AttendanceEvent();
            attendanceEvent.MachineNo = machineNo;
            attendanceEvent.DeviceType = deviceType;
            attendanceEvent.UserId = userId;
            attendanceEvent.VerifyType = verifyType;
            attendanceEvent.VerifyMode = verifyMode;
            attendanceEvent.AttendanceTime = attendanceTime;
            attendanceEvent.SerialNo = serialNo;

            lock (StateLock)
            {
                AttendanceEvents.Add(attendanceEvent);
                TrimList(AttendanceEvents, 100);
            }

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

        static HttpRequest ReadHttpRequest(NetworkStream stream)
        {
            StreamReader reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            string requestLine = reader.ReadLine();
            if (string.IsNullOrEmpty(requestLine))
            {
                throw new InvalidOperationException("Empty request.");
            }

            string[] parts = requestLine.Split(' ');
            HttpRequest request = new HttpRequest();
            request.Method = parts.Length > 0 ? parts[0].ToUpperInvariant() : "";
            request.Path = parts.Length > 1 ? parts[1].Split('?')[0] : "/";

            int contentLength = 0;
            string line;
            while (!string.IsNullOrEmpty(line = reader.ReadLine()))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                string value = line.Substring(colon + 1).Trim();
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(value, out contentLength);
                }
            }

            if (contentLength > 0)
            {
                char[] buffer = new char[contentLength];
                int read = reader.Read(buffer, 0, contentLength);
                request.Body = new string(buffer, 0, read);
            }
            else
            {
                request.Body = "";
            }

            return request;
        }

        static void WriteHttpResponse(NetworkStream stream, HttpResponse response)
        {
            byte[] body = Encoding.UTF8.GetBytes(response.Body);
            string header = "HTTP/1.1 " + response.StatusCode + " " + response.StatusText + "\r\n" +
                            "Content-Type: application/json; charset=utf-8\r\n" +
                            "Content-Length: " + body.Length + "\r\n" +
                            "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(body, 0, body.Length);
        }

        static HttpResponse JsonResponse(int statusCode, string body)
        {
            HttpResponse response = new HttpResponse();
            response.StatusCode = statusCode;
            response.StatusText = statusCode == 200 ? "OK" : statusCode == 404 ? "Not Found" : "Error";
            response.Body = body;
            return response;
        }

        static T ParseJson<T>(string json)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T));
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
            {
                return (T)serializer.ReadObject(stream);
            }
        }

        static string AttendanceEventsJson()
        {
            lock (StateLock)
            {
                List<string> items = new List<string>();
                foreach (AttendanceEvent item in AttendanceEvents)
                {
                    items.Add("{\"machine_no\":" + JsonString(item.MachineNo) +
                              ",\"device_type\":" + item.DeviceType +
                              ",\"user_id\":" + JsonString(item.UserId) +
                              ",\"verify_type\":" + JsonString(item.VerifyType) +
                              ",\"verify_mode\":" + JsonString(item.VerifyMode) +
                              ",\"attendance_time\":" + JsonString(item.AttendanceTime) +
                              ",\"serial_no\":" + JsonString(item.SerialNo) + "}");
                }
                return "[" + string.Join(",", items.ToArray()) + "]";
            }
        }

        static string CommandResultsJson()
        {
            lock (StateLock)
            {
                return "[" + string.Join(",", CommandResults.ToArray()) + "]";
            }
        }

        static void AddCommandResult(string result)
        {
            lock (StateLock)
            {
                CommandResults.Add(result);
                TrimList(CommandResults, 100);
            }
        }

        static void TrimList<T>(List<T> list, int max)
        {
            while (list.Count > max)
            {
                list.RemoveAt(0);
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

    class HttpRequest
    {
        public string Method;
        public string Path;
        public string Body;
    }

    class HttpResponse
    {
        public int StatusCode;
        public string StatusText;
        public string Body;
    }

    class RabbitSettings
    {
        public Uri ConnectionUri;
        public string Queue;
    }

    class AttendanceEvent
    {
        public string MachineNo;
        public int DeviceType;
        public string UserId;
        public string VerifyType;
        public string VerifyMode;
        public string AttendanceTime;
        public string SerialNo;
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
