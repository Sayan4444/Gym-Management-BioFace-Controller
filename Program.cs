using System;
using System.Threading;

namespace BioFacePoc
{
    class Program
    {
        static readonly ManualResetEvent StopSignal = new ManualResetEvent(false);

        static int Main()
        {
            Console.CancelKeyPress += OnCancelKeyPress;

            AttendanceListener attendanceListener = null;
            RabbitSettings rabbit = ParseRabbitConnectionString(AppConfig.RabbitConnectionString);
            try
            {
                attendanceListener = new AttendanceListener(
                    AppConfig.DeviceType,
                    AppConfig.AttendanceIP,
                    AppConfig.AttendancePort
                );
                Commands commands = new Commands(
                    AppConfig.DeviceID,
                    AppConfig.DeviceIP,
                    AppConfig.DevicePort,
                    AppConfig.DevicePassword,
                    AppConfig.DeviceType
                );
                RabbitMqCommandConsumer rabbitConsumer = new RabbitMqCommandConsumer(
                    commands,
                    rabbit,
                    AppConfig.RabbitMaxRetries,
                    StopSignal
                );

                attendanceListener.Start();
                rabbitConsumer.Start();

                Console.WriteLine("BioFace service is ready.");
                Console.WriteLine("Attendance listener: " + attendanceListener.Endpoint);
                Console.WriteLine("RabbitMQ queue: " + rabbitConsumer.Queue + " on " + rabbitConsumer.Endpoint);
                Console.WriteLine("Press Ctrl+C to stop.");

                StopSignal.WaitOne();
                return 0;
            }
            finally
            {
                if (attendanceListener != null)
                {
                    attendanceListener.Stop();
                }
            }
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
    }
}
