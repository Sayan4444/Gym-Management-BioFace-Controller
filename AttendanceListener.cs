using MantraBioTimeDLL;
using System;
using System.Security.Cryptography;
using System.Text;

namespace BioFacePoc
{
    class AttendanceListener
    {
        readonly int deviceType;
        readonly string ipAddress;
        readonly string port;
        readonly AttendancePublisher publisher;
        bool started;
        bool handlersRegistered;

        public AttendanceListener(int deviceType, string ipAddress, string port, AttendancePublisher publisher)
        {
            this.deviceType = deviceType;
            this.ipAddress = ipAddress;
            this.port = port;
            this.publisher = publisher;
        }

        public string Endpoint
        {
            get { return ipAddress + ":" + port; }
        }

        public void Start()
        {
            if (!handlersRegistered)
            {
                MantraBioTimePush.sayHello += OnDeviceHello;
                MantraBioTimePush.OnLogData += OnAttendanceLog;
                handlersRegistered = true;
            }

            started = MantraBioTimePush.ListenerToDevice(deviceType, ipAddress, port);
            Console.WriteLine(started
                ? "Attendance listener started on " + Endpoint
                : "Attendance listener failed to start on " + Endpoint);
        }

        public void Stop()
        {
            if (!started) return;
            started = MantraBioTimePush.ListenerToDevice(deviceType, ipAddress, port);
        }

        bool OnAttendanceLog(string machineNo, int deviceType, string userId, string verifyType, string verifyMode, string attendanceTime, string serialNo)
        {
            Console.WriteLine("Attendance received: UserId=" + userId + ", Time=" + attendanceTime + ", SerialNo=" + serialNo);
            AttendanceEvent attendanceEvent = new AttendanceEvent();
            attendanceEvent.MachineNo = machineNo;
            attendanceEvent.DeviceType = deviceType;
            attendanceEvent.UserId = userId;
            attendanceEvent.VerifyType = verifyType;
            attendanceEvent.VerifyMode = verifyMode;
            attendanceEvent.AttendanceTime = attendanceTime;
            attendanceEvent.SerialNo = serialNo;
            attendanceEvent.EventId = BuildEventId(attendanceEvent);

            try
            {
                publisher.Publish(attendanceEvent);
                Console.WriteLine("Attendance published to RabbitMQ. EventId=" + attendanceEvent.EventId);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Attendance RabbitMQ publish failed: " + ex.Message);
                // Tell the SDK the event was not accepted so a supporting device
                // can retry its push instead of silently losing attendance.
                return false;
            }
        }

        static string BuildEventId(AttendanceEvent attendanceEvent)
        {
            string value = (attendanceEvent.MachineNo ?? "") + "|" +
                           attendanceEvent.DeviceType + "|" +
                           (attendanceEvent.UserId ?? "") + "|" +
                           (attendanceEvent.AttendanceTime ?? "") + "|" +
                           (attendanceEvent.VerifyType ?? "") + "|" +
                           (attendanceEvent.VerifyMode ?? "") + "|" +
                           (attendanceEvent.SerialNo ?? "");
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                StringBuilder result = new StringBuilder(hash.Length * 2);
                foreach (byte item in hash) result.Append(item.ToString("x2"));
                return result.ToString();
            }
        }

        static void OnDeviceHello(string deviceId)
        {
            Console.WriteLine("Device hello received. DeviceId: " + deviceId);
        }
    }
}
