using System;
using MantraBioTimeDLL;

class TestDevice
{
    static void Main()
    {
        int deviceId = 1;
        string deviceIp = "172.26.125.68";
        int devicePort = 5005;
        int devicePassword = 0;
        int deviceType = 1;

        Console.WriteLine("Connecting...");

        int result = MantraBioTime.ConnectTCP(
            deviceId,
            deviceIp,
            devicePort,
            devicePassword,
            deviceType
        );

        Console.WriteLine("ConnectTCP result: " + result);

        if (result == 0)
        {
            Console.WriteLine("Connected successfully.");
        }
        else
        {
            Console.WriteLine("Connection failed.");
        }
    }
}