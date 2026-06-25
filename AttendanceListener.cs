using MantraBioTimeDLL;
using System;

namespace BioFacePoc
{
    class AttendanceListener
    {
        readonly int deviceType;
        readonly string ipAddress;
        readonly string port;
        bool started;
        bool handlersRegistered;

        public AttendanceListener(int deviceType, string ipAddress, string port)
        {
            this.deviceType = deviceType;
            this.ipAddress = ipAddress;
            this.port = port;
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

        static bool OnAttendanceLog(string machineNo, int deviceType, string userId, string verifyType, string verifyMode, string attendanceTime, string serialNo)
        {
            Console.WriteLine("Attendance received: UserId=" + userId + ", Time=" + attendanceTime + ", SerialNo=" + serialNo);
            return true;
        }

        static void OnDeviceHello(string deviceId)
        {
            Console.WriteLine("Device hello received. DeviceId: " + deviceId);
        }
    }
}
