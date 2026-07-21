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
            AttendancePublisher attendancePublisher = null;
            RabbitMqConnection rabbitConnection = null;
            RabbitSettings rabbit = new RabbitSettings();
            rabbit.ConnectionUri = new Uri(AppConfig.RabbitConnectionString);
            rabbit.Queue = AppConfig.RabbitCommandQueue;
            rabbit.ResultQueue = AppConfig.RabbitCommandResultQueue;
            try
            {
                rabbitConnection = new RabbitMqConnection(rabbit);
                // Establish the broker connection before reporting that the
                // service is ready. Runtime recovery is still handled by the
                // shared connection and the consumer loop.
                rabbitConnection.Open();
                attendancePublisher = new AttendancePublisher(rabbitConnection, AppConfig.RabbitAttendanceQueue);
                attendanceListener = new AttendanceListener(
                    AppConfig.DeviceType,
                    AppConfig.AttendanceIP,
                    AppConfig.AttendancePort,
                    attendancePublisher
                );
                Commands commands = new Commands(
                    AppConfig.DeviceID,
                    AppConfig.DeviceIP,
                    AppConfig.DevicePort,
                    AppConfig.DevicePassword,
                    AppConfig.DeviceType,
                    AppConfig.DeviceKey
                );
                RabbitMqCommandConsumer rabbitConsumer = new RabbitMqCommandConsumer(
                    commands,
                    rabbitConnection,
                    AppConfig.RabbitMaxRetries,
                    StopSignal
                );

                attendanceListener.Start();
                rabbitConsumer.Start();

                Console.WriteLine("BioFace service is ready.");
                Console.WriteLine("Attendance listener: " + attendanceListener.Endpoint);
                Console.WriteLine("RabbitMQ queue: " + rabbitConsumer.Queue + " on " + rabbitConsumer.Endpoint);
                Console.WriteLine("RabbitMQ command result queue: " + rabbitConsumer.ResultQueue);
                Console.WriteLine("Biometric device key: " + (string.IsNullOrEmpty(AppConfig.DeviceKey) ? "unscoped (development)" : AppConfig.DeviceKey));
                Console.WriteLine("RabbitMQ attendance queue: " + attendancePublisher.Queue + " (shared connection)");
                Console.WriteLine("Press Ctrl+C to stop.");

                StopSignal.WaitOne();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("BioFace service failed to start: " + ex.Message);
                return 1;
            }
            finally
            {
                if (attendanceListener != null)
                {
                    attendanceListener.Stop();
                }
                if (attendancePublisher != null)
                {
                    attendancePublisher.Dispose();
                }
                if (rabbitConnection != null)
                {
                    rabbitConnection.Dispose();
                }
            }
        }

        static void OnCancelKeyPress(object sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            StopSignal.Set();
        }

    }
}
